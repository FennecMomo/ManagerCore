using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace ManagerCore.Updates;

/// <summary>Checks ManagerCore releases and prepares verified files without installing or replacing the running application.</summary>
public sealed class UpdateClient(HttpClient httpClient)
{
    public const long MaximumPackageSize = 1024L * 1024 * 1024;
    private const int MaximumMetadataSize = 256 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim[] CacheGates = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly HttpClient http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

    /// <summary>Uses the actual baseline SHA-256, rather than trusting a stored hash. A missing baseline permits a full update.</summary>
    public async Task<UpdateCheckResponse> CheckAsync(Uri server, Guid softwareId, string currentVersion,
        string? baseFilePath, CancellationToken token = default)
    {
        var serverBase = NormalizeServer(server);
        if (softwareId == Guid.Empty) throw new ArgumentException("A software ID is required.", nameof(softwareId));
        var version = ParseVersion(currentVersion);
        var normalizedVersion = FormatVersion(version);
        var baselineHash = !string.IsNullOrWhiteSpace(baseFilePath) && File.Exists(baseFilePath)
            ? await HashFileAsync(baseFilePath, token).ConfigureAwait(false) : null;
        var relative = $"api/v1/distribution/software/{softwareId:D}/updates?currentVersion={Uri.EscapeDataString(normalizedVersion)}";
        if (baselineHash is not null) relative += "&baseSha256=" + baselineHash;
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(serverBase, relative));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaximumMetadataSize)
            throw new InvalidDataException("Update metadata exceeds the supported size.");
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var data = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var count = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (count == 0) break;
            if (data.Length + count > MaximumMetadataSize)
                throw new InvalidDataException("Update metadata exceeds the supported size.");
            data.Write(buffer, 0, count);
        }
        UpdateCheckResponse plan;
        try
        {
            plan = JsonSerializer.Deserialize<UpdateCheckResponse>(data.ToArray(), JsonOptions)
                ?? throw new InvalidDataException("The update response is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The update response is not valid schema 1 JSON.", exception);
        }
        ValidateCheck(plan, softwareId, version);
        return plan with { ServerBase = serverBase };
    }

    /// <summary>Returns a verified cache file. Delta errors fall back to the full package; caller cancellation is always propagated.</summary>
    public async Task<PreparedUpdate> DownloadPreferredAsync(UpdateCheckResponse response, string? baseFilePath,
        string cacheDirectory, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(response);
        token.ThrowIfCancellationRequested();
        var current = ParseVersion(response.CurrentVersion);
        ValidateCheck(response, response.SoftwareId, current);
        if (!response.UpdateAvailable) throw new InvalidOperationException("There is no newer release to prepare.");
        if (response.Latest is { Kind: "link" })
            throw new NotSupportedException("The latest release is an application URL and cannot be prepared as a file update.");
        var release = response.FullPackage ?? throw new InvalidDataException("The update response does not contain a complete package.");
        ValidatePackage(release, response);
        var packageUri = ResolveUrl(response, release.DownloadUrl);
        var cache = Path.GetFullPath(cacheDirectory);
        Directory.CreateDirectory(cache);
        var destination = Path.Combine(cache, CacheName(release));
        EnsureNotBaseline(destination, baseFilePath);
        EnsureNotBaseline(destination + ".download", baseFilePath);
        var gate = CacheGates[(StringComparer.OrdinalIgnoreCase.GetHashCode(destination) & int.MaxValue) % CacheGates.Length];
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (await IsVerifiedAsync(destination, release.Size, release.Sha256!, token).ConfigureAwait(false))
                return new PreparedUpdate(destination, "cache");
            BinaryDelta.TryDelete(destination);
            string? fallbackReason;
            if (response.Delta is null)
                fallbackReason = "No ready delta is available; downloading the complete package.";
            else
            {
                try
                {
                    await PrepareDeltaAsync(response, release, baseFilePath, destination, token).ConfigureAwait(false);
                    return new PreparedUpdate(destination, "delta");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception exception) when (IsDeltaFailure(exception))
                {
                    fallbackReason = "Delta preparation failed; downloading the complete package: " + exception.Message;
                }
            }
            token.ThrowIfCancellationRequested();
            await DownloadVerifiedAsync(packageUri, destination, release.Size, release.Sha256!, token).ConfigureAwait(false);
            return new PreparedUpdate(destination, "full", fallbackReason);
        }
        finally { gate.Release(); }
    }

    private async Task PrepareDeltaAsync(UpdateCheckResponse plan, UpdateRelease release, string? baseline,
        string destination, CancellationToken token)
    {
        var delta = plan.Delta!;
        ValidateDelta(delta, plan, release);
        if (string.IsNullOrWhiteSpace(baseline) || !File.Exists(baseline))
            throw new InvalidDataException("The original baseline file is unavailable.");
        if (!HashEquals(await HashFileAsync(baseline, token).ConfigureAwait(false), delta.FromSha256))
            throw new InvalidDataException("The actual baseline SHA-256 does not match the patch baseline.");
        // Keep native work names short: the pinned Windows xdelta does not understand extended-length paths.
        var directory = Path.GetDirectoryName(destination)!;
        var patchPath = Path.Combine(directory, $"d-{delta.Id:N}-{delta.PatchSha256[..12].ToLowerInvariant()}.xdelta");
        var reconstructed = Path.Combine(directory, "r-" + Guid.NewGuid().ToString("N") + ".reconstructed");
        EnsureNotBaseline(patchPath, baseline);
        EnsureNotBaseline(patchPath + ".download", baseline);
        EnsureNotBaseline(reconstructed, baseline);
        try
        {
            await DownloadVerifiedAsync(ResolveUrl(plan, delta.PatchUrl), patchPath, delta.PatchSize, delta.PatchSha256, token).ConfigureAwait(false);
            await BinaryDelta.ApplyAsync(baseline, patchPath, reconstructed, token).ConfigureAwait(false);
            if (!await IsVerifiedAsync(reconstructed, release.Size, release.Sha256!, token).ConfigureAwait(false))
                throw new InvalidDataException("The reconstructed package does not match the complete package's size and SHA-256.");
            token.ThrowIfCancellationRequested();
            File.Move(reconstructed, destination, overwrite: true);
        }
        finally
        {
            BinaryDelta.TryDelete(reconstructed);
            BinaryDelta.TryDelete(patchPath);
            BinaryDelta.TryDelete(patchPath + ".download");
        }
    }

    private async Task DownloadVerifiedAsync(Uri uri, string destination, long expectedSize, string expectedHash, CancellationToken token)
    {
        if (await IsVerifiedAsync(destination, expectedSize, expectedHash, token).ConfigureAwait(false)) return;
        BinaryDelta.TryDelete(destination);
        var partial = destination + ".download";
        try
        {
            long offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            if (offset > expectedSize)
            {
                File.Delete(partial);
                offset = 0;
            }
            if (offset == expectedSize)
            {
                if (await IsVerifiedAsync(partial, expectedSize, expectedHash, token).ConfigureAwait(false))
                {
                    File.Move(partial, destination, overwrite: true);
                    return;
                }
                File.Delete(partial);
                offset = 0;
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && offset > 0)
            {
                response.Dispose();
                File.Delete(partial);
                await DownloadVerifiedAsync(uri, destination, expectedSize, expectedHash, token).ConfigureAwait(false);
                return;
            }
            if (response.StatusCode == HttpStatusCode.OK) offset = 0; // The server may ignore Range and send the entire file.
            else if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = response.Content.Headers.ContentRange;
                if (range is null || range.Unit != "bytes" || range.From != offset || range.To != expectedSize - 1 || range.Length != expectedSize)
                    throw new InvalidDataException("The download returned an inconsistent Content-Range.");
            }
            else
            {
                response.EnsureSuccessStatusCode();
                throw new InvalidDataException("The download must return HTTP 200 or 206.");
            }
            var remaining = expectedSize - offset;
            if (response.Content.Headers.ContentLength is { } contentLength && contentLength != remaining)
                throw new InvalidDataException("The download Content-Length does not match the expected package size.");
            await using (var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            await using (var output = new FileStream(partial, offset == 0 ? FileMode.Create : FileMode.Open,
                FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                output.Position = offset;
                var buffer = new byte[81920];
                long received = offset;
                while (true)
                {
                    var count = await input.ReadAsync(buffer, token).ConfigureAwait(false);
                    if (count == 0) break;
                    if (count > expectedSize - received) throw new InvalidDataException("The download exceeds the expected size.");
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    received += count;
                }
                if (received != expectedSize) throw new InvalidDataException("The download ended before the expected package size.");
                await output.FlushAsync(token).ConfigureAwait(false);
            }
            if (!await IsVerifiedAsync(partial, expectedSize, expectedHash, token).ConfigureAwait(false))
                throw new InvalidDataException("The download SHA-256 does not match the release metadata.");
            token.ThrowIfCancellationRequested();
            File.Move(partial, destination, overwrite: true);
        }
        catch
        {
            // An abrupt process exit can leave a resumable partial; handled failures and cancellation do not leave bad files.
            BinaryDelta.TryDelete(partial);
            throw;
        }
    }

    private static void ValidateCheck(UpdateCheckResponse plan, Guid softwareId, Version current)
    {
        if (plan.Schema != 1 || softwareId == Guid.Empty || plan.SoftwareId != softwareId || ParseVersion(plan.CurrentVersion) != current)
            throw new InvalidDataException("The update response does not match the requested software, version, or schema.");
        if (plan.Latest is { } latest)
        {
            if (latest.Id == Guid.Empty || latest.SoftwareId != softwareId || latest.Kind is not ("package" or "link"))
                throw new InvalidDataException("The latest release metadata is inconsistent.");
            var newer = ParseVersion(latest.Version) > current;
            if (plan.UpdateAvailable != newer) throw new InvalidDataException("The update response would select an equal or older release.");
        }
        else if (plan.UpdateAvailable)
            throw new InvalidDataException("The update response is missing its latest release.");
        if (!plan.UpdateAvailable && (plan.FullPackage is not null || plan.Delta is not null))
            throw new InvalidDataException("The update response contains downloads without a newer release.");
    }

    private static void ValidatePackage(UpdateRelease release, UpdateCheckResponse plan)
    {
        var latest = plan.Latest!;
        if (release.Kind != "package" || release.Id != latest.Id || release.SoftwareId != plan.SoftwareId
            || ParseVersion(release.Version) != ParseVersion(latest.Version) || release.Size != latest.Size
            || !IsHash(release.Sha256) || !HashEquals(release.Sha256!, latest.Sha256)
            || release.Size <= 0 || release.Size > MaximumPackageSize)
            throw new InvalidDataException("The complete package metadata is inconsistent or unsupported.");
    }

    private static void ValidateDelta(UpdateDelta delta, UpdateCheckResponse plan, UpdateRelease release)
    {
        if (!string.Equals(delta.Status, "ready", StringComparison.OrdinalIgnoreCase) || delta.Algorithm != BinaryDelta.Algorithm
            || delta.Id == Guid.Empty || delta.FromReleaseId == Guid.Empty || delta.SoftwareId != plan.SoftwareId
            || delta.ToReleaseId != release.Id || ParseVersion(delta.FromVersion) != ParseVersion(plan.CurrentVersion)
            || ParseVersion(delta.ToVersion) != ParseVersion(release.Version) || delta.ToSize != release.Size
            || !IsHash(delta.FromSha256) || !IsHash(delta.ToSha256) || !HashEquals(delta.ToSha256, release.Sha256)
            || !IsHash(delta.PatchSha256) || delta.PatchSize <= 0 || delta.PatchSize >= release.Size * BinaryDelta.MaxPatchRatio)
            throw new InvalidDataException("The delta metadata does not match this update or is not ready.");
    }

    private static Uri NormalizeServer(Uri server)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (!server.IsAbsoluteUri || server.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(server.Query) || !string.IsNullOrEmpty(server.Fragment))
            throw new ArgumentException("The server must be an absolute HTTP(S) URL without query or fragment.", nameof(server));
        return new Uri(server.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
    }

    private static Uri ResolveUrl(UpdateCheckResponse plan, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("The download URL is missing.");
        Uri? result;
        if (!Uri.TryCreate(path, UriKind.Absolute, out result) || result.Scheme is not ("http" or "https"))
        {
            if (plan.ServerBase is null || !Uri.TryCreate(NormalizeServer(plan.ServerBase), path, out result))
                throw new InvalidDataException("A server URL is required to resolve this relative download URL.");
        }
        if (result.Scheme is not ("http" or "https")) throw new InvalidDataException("The download must use HTTP or HTTPS.");
        return result;
    }

    private static Version ParseVersion(string? text)
    {
        var parts = text?.Trim().Split('.');
        if (parts is null || parts.Length is not (3 or 4) || parts.Any(part => part.Length is < 1 or > 9 || part.Any(character => character is < '0' or > '9'))
            || !Version.TryParse(text!.Trim(), out var parsed))
            throw new InvalidDataException("Versions must have three or four numeric components.");
        return new Version(parsed.Major, parsed.Minor, parsed.Build, Math.Max(0, parsed.Revision));
    }

    private static string FormatVersion(Version version) => version.Revision == 0 ? version.ToString(3) : version.ToString(4);
    private static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);
    private static bool HashEquals(string left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static async Task<string> HashFileAsync(string path, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)).ToLowerInvariant();
    }

    private static async Task<bool> IsVerifiedAsync(string path, long size, string hash, CancellationToken token) =>
        File.Exists(path) && new FileInfo(path).Length == size && HashEquals(await HashFileAsync(path, token).ConfigureAwait(false), hash);

    private static string CacheName(UpdateRelease release)
    {
        var name = Path.GetFileName(release.FileName ?? "package.bin");
        name = new string(name.Take(100).Select(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_' ? character : '_').ToArray());
        if (string.IsNullOrWhiteSpace(name) || name.All(character => character == '.')) name = "package.bin";
        return $"{release.SoftwareId:N}-{release.Id:N}-{release.Sha256![..16].ToLowerInvariant()}-{name}";
    }

    private static void EnsureNotBaseline(string path, string? baseline)
    {
        if (!string.IsNullOrWhiteSpace(baseline) && BinaryDelta.SamePath(path, baseline))
            throw new InvalidOperationException("The cache output would overwrite the baseline file; use a separate cache directory.");
    }

    private static bool IsDeltaFailure(Exception exception) => exception is InvalidDataException or IOException or HttpRequestException or UnauthorizedAccessException
        or InvalidOperationException or ArgumentException or NotSupportedException or Win32Exception or OperationCanceledException or FormatException;
}
