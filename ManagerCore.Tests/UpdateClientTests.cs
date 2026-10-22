using System.Diagnostics;
using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using ManagerCore.Updates;
using Xunit;

namespace ManagerCore.Tests;

[Collection("SDK native operations")]
public sealed class UpdateClientTests
{
    [Fact]
    public async Task CheckUsesActualBaselineHashAndDeploymentPrefixWithNumericVersionNormalization()
    {
        using var files = new Files();
        var plan = files.Plan();
        using var handler = new Handler((request, _) =>
        {
            Assert.Equal("/managercore/api/v1/distribution/software/" + files.SoftwareId + "/updates", request.RequestUri!.AbsolutePath);
            Assert.Equal("?currentVersion=1.0.0&baseSha256=" + Hash(files.BaseBytes), request.RequestUri.Query);
            return Task.FromResult(Json(plan));
        });
        using var http = new HttpClient(handler);
        var result = await new UpdateClient(http).CheckAsync(new Uri("http://server/managercore"), files.SoftwareId,
            "01.0.0.0", files.Baseline);
        Assert.True(result.UpdateAvailable);
        Assert.Equal("http://server/managercore/", result.ServerBase!.AbsoluteUri);
    }

    [Fact]
    public async Task MissingBaselineStillChecksAndPreparesTheCompletePackage()
    {
        using var files = new Files();
        var plan = files.Plan() with { Delta = files.Delta(Encoding.UTF8.GetBytes("patch")) };
        var patches = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/updates"))
            {
                Assert.DoesNotContain("baseSha256", request.RequestUri.Query);
                return Task.FromResult(Json(plan));
            }
            if (request.RequestUri.AbsolutePath == "/patch") patches++;
            return Task.FromResult(Bytes(files.TargetBytes));
        }));
        var updater = new UpdateClient(http);
        var checkedPlan = await updater.CheckAsync(new Uri("http://server/"), files.SoftwareId, "1.0.0", files.Baseline + ".missing");
        var prepared = await updater.DownloadPreferredAsync(checkedPlan, null, files.Cache);
        Assert.Equal("full", prepared.Method);
        Assert.Contains("baseline", prepared.FallbackReason!);
        Assert.Equal(0, patches);
        Assert.Equal(files.TargetBytes, await File.ReadAllBytesAsync(prepared.Path));
    }

    [Fact]
    public async Task CompletePackageIsGenericVerifiedAndReusedWithoutChangingTheBaseline()
    {
        using var files = new Files();
        var calls = 0;
        using var http = new HttpClient(new Handler((_, _) => { calls++; return Task.FromResult(Bytes(files.TargetBytes)); }));
        var updater = new UpdateClient(http);
        var plan = files.Plan();
        var prepared = await updater.DownloadPreferredAsync(plan, files.Baseline, files.Cache);
        Assert.Equal("full", prepared.Method);
        Assert.Equal(files.TargetBytes, await File.ReadAllBytesAsync(prepared.Path));
        Assert.Equal(files.BaseBytes, await File.ReadAllBytesAsync(files.Baseline));
        Assert.Equal(Path.GetFullPath(files.Cache), Path.GetDirectoryName(prepared.Path));
        Assert.DoesNotContain("..", Path.GetFileName(prepared.Path));
        var cached = await updater.DownloadPreferredAsync(plan, files.Baseline, files.Cache);
        Assert.Equal("cache", cached.Method);
        Assert.Equal(prepared.Path, cached.Path);
        Assert.Equal(1, calls);
        Assert.Single(Directory.GetFiles(files.Cache));
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("2.0.0")]
    [InlineData("2.0.0.4")]
    public async Task SameOrHigherCurrentVersionNeverDownloadsOrDowngrades(string current)
    {
        using var files = new Files();
        var release = files.Release() with { Version = "1.0.0" };
        var plan = files.Plan() with { CurrentVersion = current, UpdateAvailable = false, Latest = release, FullPackage = null };
        var downloads = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/updates")) downloads++;
            return Task.FromResult(Json(plan));
        }));
        var updater = new UpdateClient(http);
        var result = await updater.CheckAsync(new Uri("http://server"), files.SoftwareId, current, files.Baseline);
        Assert.False(result.UpdateAvailable);
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.DownloadPreferredAsync(result, files.Baseline, files.Cache));
        Assert.Equal(0, downloads);
    }

    [Fact]
    public async Task ResponseCannotForceAnEqualOrOlderReleaseAndLinkReleasesAreExplicitlyUnsupported()
    {
        using var files = new Files();
        using var http = new HttpClient(new Handler((_, _) => throw new Xunit.Sdk.XunitException("No file should be requested.")));
        var updater = new UpdateClient(http);
        var old = files.Release() with { Version = "0.9.0" };
        await Assert.ThrowsAsync<InvalidDataException>(() => updater.DownloadPreferredAsync(files.Plan() with { Latest = old, FullPackage = old }, files.Baseline, files.Cache));
        var link = files.Release() with { Kind = "link", Url = "http://intranet/application", DownloadUrl = "http://intranet/application", Size = 0, Sha256 = "" };
        await Assert.ThrowsAsync<NotSupportedException>(() => updater.DownloadPreferredAsync(files.Plan() with { Latest = link, FullPackage = null }, files.Baseline, files.Cache));
    }

    [Theory]
    [InlineData("version")]
    [InlineData("hash")]
    [InlineData("software")]
    public async Task InconsistentCompletePackageMetadataIsRejectedBeforeAnyDownload(string mismatch)
    {
        using var files = new Files();
        var release = files.Release();
        var incorrect = mismatch switch
        {
            "version" => release with { Version = "3.0.0" },
            "hash" => release with { Sha256 = new string('a', 64) },
            "software" => release with { SoftwareId = Guid.NewGuid() },
            _ => throw new ArgumentOutOfRangeException(nameof(mismatch))
        };
        using var http = new HttpClient(new Handler((_, _) => throw new Xunit.Sdk.XunitException("Inconsistent metadata must not download anything.")));
        await Assert.ThrowsAsync<InvalidDataException>(() => new UpdateClient(http).DownloadPreferredAsync(
            files.Plan() with { FullPackage = incorrect, Delta = files.Delta(Encoding.UTF8.GetBytes("patch")) }, files.Baseline, files.Cache));
    }

    [Theory]
    [InlineData("schema")]
    [InlineData("software")]
    [InlineData("current-version")]
    public async Task CheckRejectsResponseForADifferentRequest(string mismatch)
    {
        using var files = new Files();
        var plan = files.Plan();
        plan = mismatch switch
        {
            "schema" => plan with { Schema = 2 },
            "software" => plan with { SoftwareId = Guid.NewGuid() },
            "current-version" => plan with { CurrentVersion = "0.9.0" },
            _ => throw new ArgumentOutOfRangeException(nameof(mismatch))
        };
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Json(plan))));
        await Assert.ThrowsAsync<InvalidDataException>(() => new UpdateClient(http).CheckAsync(
            new Uri("http://server"), files.SoftwareId, "1.0.0", files.Baseline));
    }

    [Fact]
    public async Task WrongBaseHashFallsBackWithoutRequestingThePatch()
    {
        using var files = new Files();
        await File.WriteAllTextAsync(files.Baseline, "modified local baseline");
        var plan = files.Plan() with { Delta = files.Delta(Encoding.UTF8.GetBytes("patch")) };
        var patches = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/patch") patches++;
            return Task.FromResult(Bytes(files.TargetBytes));
        }));
        var prepared = await new UpdateClient(http).DownloadPreferredAsync(plan, files.Baseline, files.Cache);
        Assert.Equal("full", prepared.Method);
        Assert.Contains("baseline SHA-256", prepared.FallbackReason!);
        Assert.Equal(0, patches);
        Assert.Equal("modified local baseline", await File.ReadAllTextAsync(files.Baseline));
    }

    [Theory]
    [InlineData("from-version")]
    [InlineData("to-version")]
    [InlineData("target-hash")]
    [InlineData("target-size")]
    [InlineData("target-id")]
    [InlineData("software-id")]
    [InlineData("algorithm")]
    [InlineData("status")]
    [InlineData("ratio")]
    public async Task InconsistentDeltaMetadataFallsBackBeforePatchDownload(string mismatch)
    {
        using var files = new Files();
        var delta = files.Delta(Encoding.UTF8.GetBytes("patch"));
        delta = mismatch switch
        {
            "from-version" => delta with { FromVersion = "0.9.0" },
            "to-version" => delta with { ToVersion = "3.0.0" },
            "target-hash" => delta with { ToSha256 = new string('0', 64) },
            "target-size" => delta with { ToSize = delta.ToSize + 1 },
            "target-id" => delta with { ToReleaseId = Guid.NewGuid() },
            "software-id" => delta with { SoftwareId = Guid.NewGuid() },
            "algorithm" => delta with { Algorithm = "other" },
            "status" => delta with { Status = "pending" },
            "ratio" => delta with { PatchSize = files.TargetBytes.Length },
            _ => throw new ArgumentOutOfRangeException(nameof(mismatch))
        };
        var patches = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/patch") patches++;
            return Task.FromResult(Bytes(files.TargetBytes));
        }));
        var prepared = await new UpdateClient(http).DownloadPreferredAsync(files.Plan() with { Delta = delta }, files.Baseline, files.Cache);
        Assert.Equal("full", prepared.Method);
        Assert.Contains("metadata", prepared.FallbackReason!);
        Assert.Equal(0, patches);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CorruptOrInvalidPatchFallsBackAndCleansPatchAndReconstruction(bool corruptTransfer)
    {
        using var files = new Files();
        var patch = Encoding.UTF8.GetBytes("This is not a VCDIFF patch.");
        var advertised = corruptTransfer ? Encoding.UTF8.GetBytes("same length invalid patch.") : patch;
        // The corrupt transfer remains exactly the advertised length so this exercises SHA-256 rather than Content-Length.
        var transmitted = corruptTransfer ? Enumerable.Repeat((byte)'x', advertised.Length).ToArray() : patch;
        var patches = 0;
        var full = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/patch") { patches++; return Task.FromResult(Bytes(transmitted)); }
            full++;
            return Task.FromResult(Bytes(files.TargetBytes));
        }));
        var prepared = await new UpdateClient(http).DownloadPreferredAsync(files.Plan() with { Delta = files.Delta(advertised) }, files.Baseline, files.Cache);
        Assert.Equal("full", prepared.Method);
        Assert.NotNull(prepared.FallbackReason);
        Assert.Equal(1, patches);
        Assert.Equal(1, full);
        Assert.Equal(files.TargetBytes, await File.ReadAllBytesAsync(prepared.Path));
        Assert.Single(Directory.GetFiles(files.Cache));
        Assert.Equal(files.BaseBytes, await File.ReadAllBytesAsync(files.Baseline));
    }

    [Fact]
    public async Task NativeRoundTripPreparesDeltaAndDetectsAValidPatchForTheWrongTarget()
    {
        if (!OperatingSystem.IsWindows()) return; // The bundled native engine is Windows-only; full downloads are tested on all platforms.
        using var files = new Files();
        var patchPath = Path.Combine(files.Root, "created.xdelta");
        var targetPath = Path.Combine(files.Root, "target.zip");
        await File.WriteAllBytesAsync(targetPath, files.TargetBytes);
        await BinaryDelta.CreateAsync(files.Baseline, targetPath, patchPath);
        var patch = await File.ReadAllBytesAsync(patchPath);
        Assert.True(patch.Length < files.TargetBytes.Length * BinaryDelta.MaxPatchRatio);
        var full = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/patch") return Task.FromResult(Bytes(patch));
            full++;
            return Task.FromResult(Bytes(files.TargetBytes));
        }));
        var updater = new UpdateClient(http);
        var plan = files.Plan() with { Delta = files.Delta(patch) };
        var prepared = await updater.DownloadPreferredAsync(plan, files.Baseline, files.Cache);
        Assert.Equal("delta", prepared.Method);
        Assert.Null(prepared.FallbackReason);
        Assert.Equal(0, full);
        Assert.Equal(files.TargetBytes, await File.ReadAllBytesAsync(prepared.Path));
        File.Delete(prepared.Path);

        var wrongTarget = (byte[])files.TargetBytes.Clone();
        wrongTarget[^1] ^= 1;
        await File.WriteAllBytesAsync(targetPath, wrongTarget);
        await BinaryDelta.CreateAsync(files.Baseline, targetPath, patchPath);
        patch = await File.ReadAllBytesAsync(patchPath);
        prepared = await updater.DownloadPreferredAsync(files.Plan() with { Delta = files.Delta(patch) }, files.Baseline, files.Cache);
        Assert.Equal("full", prepared.Method);
        Assert.Contains("reconstructed", prepared.FallbackReason!);
        Assert.Equal(1, full);
        Assert.Equal(files.TargetBytes, await File.ReadAllBytesAsync(prepared.Path));
        Assert.Single(Directory.GetFiles(files.Cache));
        Assert.Equal(files.BaseBytes, await File.ReadAllBytesAsync(files.Baseline));
    }

    [Fact]
    public async Task CancellationDuringPatchDownloadDoesNotFallBackOrLeaveFiles()
    {
        using var files = new Files();
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var full = 0;
        using var http = new HttpClient(new Handler(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath == "/patch")
            {
                entered.SetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            full++;
            return Bytes(files.TargetBytes);
        }));
        var task = new UpdateClient(http).DownloadPreferredAsync(files.Plan() with { Delta = files.Delta(Encoding.UTF8.GetBytes("patch")) },
            files.Baseline, files.Cache, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(0, full);
        Assert.Empty(Directory.GetFiles(files.Cache));
        Assert.Equal(files.BaseBytes, await File.ReadAllBytesAsync(files.Baseline));
    }

    [Theory]
    [InlineData("resume")]
    [InlineData("ignored")]
    [InlineData("unsatisfiable")]
    public async Task RangeResumeHandles206OrRestartsWhenIgnoredOrRejected(string mode)
    {
        using var files = new Files();
        var plan = files.Plan();
        var destination = CachePath(files, plan.FullPackage!);
        Directory.CreateDirectory(files.Cache);
        await File.WriteAllBytesAsync(destination + ".download", files.TargetBytes[..16]);
        var calls = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            calls++;
            if (calls == 1)
            {
                Assert.Equal(16, request.Headers.Range!.Ranges.Single().From);
                if (mode == "unsatisfiable") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));
                if (mode == "resume")
                {
                    var partial = Bytes(files.TargetBytes[16..], HttpStatusCode.PartialContent);
                    partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(16, files.TargetBytes.Length - 1, files.TargetBytes.Length);
                    return Task.FromResult(partial);
                }
            }
            else Assert.Null(request.Headers.Range);
            return Task.FromResult(Bytes(files.TargetBytes));
        }));
        var prepared = await new UpdateClient(http).DownloadPreferredAsync(plan, files.Baseline, files.Cache);
        Assert.Equal(mode == "unsatisfiable" ? 2 : 1, calls);
        Assert.Equal(files.TargetBytes, await File.ReadAllBytesAsync(prepared.Path));
        Assert.False(File.Exists(destination + ".download"));
    }

    [Theory]
    [InlineData("range")]
    [InlineData("hash")]
    [InlineData("short")]
    [InlineData("long")]
    public async Task IncorrectCompleteDownloadsNeverBecomeReadyAndRemovePartials(string fault)
    {
        using var files = new Files();
        var plan = files.Plan();
        var destination = CachePath(files, plan.FullPackage!);
        Directory.CreateDirectory(files.Cache);
        if (fault == "range") await File.WriteAllBytesAsync(destination + ".download", files.TargetBytes[..16]);
        using var http = new HttpClient(new Handler((_, _) =>
        {
            var bytes = fault switch
            {
                "hash" => Enumerable.Repeat((byte)0, files.TargetBytes.Length).ToArray(),
                "short" => files.TargetBytes[..^1],
                "long" => files.TargetBytes.Concat(new byte[] { 0 }).ToArray(),
                _ => files.TargetBytes[16..]
            };
            var response = Bytes(bytes, fault == "range" ? HttpStatusCode.PartialContent : HttpStatusCode.OK);
            if (fault == "range") response.Content.Headers.ContentRange = new ContentRangeHeaderValue(15, files.TargetBytes.Length - 2, files.TargetBytes.Length);
            return Task.FromResult(response);
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => new UpdateClient(http).DownloadPreferredAsync(plan, files.Baseline, files.Cache));
        Assert.Empty(Directory.GetFiles(files.Cache));
        Assert.Equal(files.BaseBytes, await File.ReadAllBytesAsync(files.Baseline));
    }

    [Fact]
    public async Task CachePathCannotOverwriteBaselineAndEngineFailurePreservesExistingOutput()
    {
        using var files = new Files();
        var plan = files.Plan();
        var collision = CachePath(files, plan.FullPackage!);
        Directory.CreateDirectory(files.Cache);
        await File.WriteAllBytesAsync(collision, files.BaseBytes);
        using var http = new HttpClient(new Handler((_, _) => throw new Xunit.Sdk.XunitException("No download expected.")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new UpdateClient(http).DownloadPreferredAsync(plan, collision, files.Cache));
        Assert.Equal(files.BaseBytes, await File.ReadAllBytesAsync(collision));

        var output = Path.Combine(files.Root, "existing-output.bin");
        await File.WriteAllTextAsync(output, "existing good output");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BinaryDelta.ApplyAsync(files.Baseline, output, output, cancelled.Token));
        Assert.Equal("existing good output", await File.ReadAllTextAsync(output));
        if (!OperatingSystem.IsWindows()) return;
        var invalidPatch = Path.Combine(files.Root, "invalid.xdelta");
        await File.WriteAllTextAsync(invalidPatch, "not a patch");
        await Assert.ThrowsAsync<InvalidDataException>(() => BinaryDelta.ApplyAsync(files.Baseline, invalidPatch, output));
        Assert.Equal("existing good output", await File.ReadAllTextAsync(output));
        Assert.Empty(Directory.GetFiles(files.Root, "*.tmp"));
        await Assert.ThrowsAsync<ArgumentException>(() => BinaryDelta.CreateAsync(files.Baseline, output, files.Baseline));
    }

    [Fact]
    public async Task NativeEngineSupportsLongInputPatchAndOutputPathsWithoutReplacingInputs()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var files = new Files();
        var directory = Path.Combine(files.Root, new string('a', 100), new string('b', 100));
        Directory.CreateDirectory(directory);
        var baseline = Path.Combine(directory, "baseline.zip");
        var target = Path.Combine(directory, "target.zip");
        var patch = Path.Combine(directory, "patch.xdelta");
        var reconstructed = Path.Combine(directory, "reconstructed.zip");
        Assert.True(baseline.Length > 260);
        await File.WriteAllBytesAsync(baseline, files.BaseBytes);
        await File.WriteAllBytesAsync(target, files.TargetBytes);
        await BinaryDelta.CreateAsync(baseline, target, patch);
        await BinaryDelta.ApplyAsync(baseline, patch, reconstructed);
        Assert.Equal(files.TargetBytes, await File.ReadAllBytesAsync(reconstructed));
        Assert.Equal(files.BaseBytes, await File.ReadAllBytesAsync(baseline));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public async Task CancellationAfterNativeProcessStartsWaitsForItsExitAndCleansItsWorkspace()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var files = new Files();
        var source = Path.Combine(files.Root, "cancel-source.bin");
        var target = Path.Combine(files.Root, "cancel-target.bin");
        var output = Path.Combine(files.Root, "cancel.xdelta");
        var data = new byte[32 * 1024 * 1024];
        new Random(53).NextBytes(data);
        await File.WriteAllBytesAsync(source, data);
        new Random(71).NextBytes(data);
        await File.WriteAllBytesAsync(target, data);
        await File.WriteAllTextAsync(output, "existing output");
        var priorWorkspaces = Directory.GetDirectories(Path.GetTempPath(), "ManagerCore-delta-*").ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var cancellation = new CancellationTokenSource();
        var running = BinaryDelta.CreateAsync(source, target, output, cancellation.Token);
        Process? native = null;
        string? workspace = null;
        try
        {
            var stopwatch = Stopwatch.StartNew();
            while (!running.IsCompleted && native is null && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                foreach (var candidate in Process.GetProcessesByName("xdelta3"))
                {
                    var selected = false;
                    try
                    {
                        var directory = Path.GetDirectoryName(candidate.MainModule?.FileName ?? "");
                        if (directory is not null && Path.GetFileName(directory).StartsWith("ManagerCore-delta-", StringComparison.Ordinal)
                            && BinaryDeltaWorkspaceIsNew(directory, priorWorkspaces) && !candidate.HasExited)
                        {
                            workspace = directory;
                            native = candidate;
                            selected = true;
                            break;
                        }
                    }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                    finally { if (!selected) candidate.Dispose(); }
                }
                if (native is null) await Task.Delay(10);
            }
            Assert.NotNull(native); // The collection is isolated from other xdelta tests; do not accept cancellation before launch.
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.True(native.HasExited);
            Assert.False(Directory.Exists(workspace));
            Assert.Equal("existing output", await File.ReadAllTextAsync(output));
            Assert.Empty(Directory.GetFiles(files.Root, "*.tmp"));
        }
        finally
        {
            cancellation.Cancel();
            try { await running.WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (OperationCanceledException) { }
            native?.Dispose();
        }
    }

    private static bool BinaryDeltaWorkspaceIsNew(string directory, HashSet<string> previous) =>
        string.Equals(Path.GetDirectoryName(directory), Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)
        && !previous.Contains(directory);

    private static string CachePath(Files files, UpdateRelease release) => Path.Combine(files.Cache,
        $"{release.SoftwareId:N}-{release.Id:N}-{release.Sha256![..16]}-package.zip");
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static HttpResponseMessage Json(UpdateCheckResponse response) => new(HttpStatusCode.OK) { Content = JsonContent.Create(response) };
    private static HttpResponseMessage Bytes(byte[] bytes, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new ByteArrayContent(bytes) };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handler(request, cancellationToken);
    }

    private sealed class Files : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "ManagerCore-sdk-tests-" + Guid.NewGuid().ToString("N"));
        public string Baseline => Path.Combine(Root, "baseline.zip");
        public string Cache => Path.Combine(Root, "cache");
        public Guid SoftwareId { get; } = Guid.NewGuid();
        public Guid ReleaseId { get; } = Guid.NewGuid();
        public byte[] BaseBytes { get; } = new byte[1024 * 1024];
        public byte[] TargetBytes { get; }

        public Files()
        {
            new Random(42).NextBytes(BaseBytes);
            TargetBytes = BaseBytes.Concat(Encoding.UTF8.GetBytes("new generic package footer")).ToArray();
            TargetBytes[512] ^= 1;
            Directory.CreateDirectory(Root);
            File.WriteAllBytes(Baseline, BaseBytes);
        }

        public UpdateRelease Release() => new()
        {
            Id = ReleaseId, SoftwareId = SoftwareId, Version = "2.0.0", FileName = "package.zip", Size = TargetBytes.Length,
            Sha256 = Hash(TargetBytes), Kind = "package", DownloadUrl = "/full", Url = "/full"
        };
        public UpdateCheckResponse Plan() => new()
        {
            Schema = 1, SoftwareId = SoftwareId, CurrentVersion = "1.0.0", UpdateAvailable = true,
            Latest = Release(), FullPackage = Release(), ServerBase = new Uri("http://server/")
        };
        public UpdateDelta Delta(byte[] patch) => new()
        {
            Id = Guid.NewGuid(), SoftwareId = SoftwareId, FromReleaseId = Guid.NewGuid(), ToReleaseId = ReleaseId,
            FromVersion = "1.0.0", ToVersion = "2.0.0", Algorithm = BinaryDelta.Algorithm,
            FromSha256 = Hash(BaseBytes), ToSha256 = Hash(TargetBytes), ToSize = TargetBytes.Length,
            PatchSize = patch.Length, PatchSha256 = Hash(patch), PatchUrl = "/patch", Status = "ready"
        };

        public void Dispose()
        {
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }
    }
}

[CollectionDefinition("SDK native operations", DisableParallelization = true)]
public sealed class SdkNativeOperationsCollection;
