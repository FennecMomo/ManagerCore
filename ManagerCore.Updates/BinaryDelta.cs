// Adapted from ResourceManager.Core/BinaryDelta.cs, Copyright (c) 2026 慕沐.
// The original MIT license is included in LICENSE.ResourceManager.txt.
using System.Diagnostics;
using System.Security.Cryptography;

namespace ManagerCore.Updates;

/// <summary>Creates and applies ManagerCore's pinned xdelta3 patches on Windows.</summary>
public static class BinaryDelta
{
    public const string Algorithm = "xdelta3-3.2.1-lzma";
    public const double MaxPatchRatio = 0.6;
    public const string ToolSha256 = "2081fb24a7b8a89d068b58e7d9353647d5fc1512a68bb6a37f71fc60ca84d943";
    private const string ResourceName = "ManagerCore.Updates.Xdelta3.exe";

    public static Task CreateAsync(string source, string target, string patch, CancellationToken token = default) =>
        RunAsync(source, target, patch, create: true, token);

    public static Task ApplyAsync(string source, string patch, string target, CancellationToken token = default) =>
        RunAsync(source, patch, target, create: false, token);

    private static async Task RunAsync(string source, string input, string output, bool create, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The bundled xdelta3 executable requires Windows. Full package downloads remain available on other platforms.");
        source = Path.GetFullPath(source);
        input = Path.GetFullPath(input);
        output = Path.GetFullPath(output);
        if (SamePath(source, output) || SamePath(input, output))
            throw new ArgumentException("Delta output must be different from both input files.", nameof(output));
        if (!File.Exists(source)) throw new FileNotFoundException("The delta baseline does not exist.", source);
        if (!File.Exists(input)) throw new FileNotFoundException("The delta input does not exist.", input);

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var toolDirectory = Path.Combine(Path.GetTempPath(), "ManagerCore-delta-" + Guid.NewGuid().ToString("N"));
        var temporaryOutput = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(toolDirectory);
        try
        {
            var tool = Path.Combine(toolDirectory, "xdelta3.exe");
            await using (var embedded = typeof(BinaryDelta).Assembly.GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException("The embedded xdelta3 executable is missing."))
            await using (var destination = new FileStream(tool, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                await embedded.CopyToAsync(destination, token).ConfigureAwait(false);
            await using (var extracted = File.OpenRead(tool))
            {
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(extracted, token).ConfigureAwait(false));
                if (!hash.Equals(ToolSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The embedded xdelta3 executable failed its SHA-256 check.");
            }

            // Most jobs use the original paths without copying. Long paths need short aliases because
            // this pinned native Windows tool does not support .NET's extended-length path handling.
            var nativeSource = source;
            if (NeedsShortPath(source))
            {
                nativeSource = Path.Combine(toolDirectory, "source.bin");
                await CopyFileAsync(source, nativeSource, token).ConfigureAwait(false);
            }
            var nativeInput = input;
            if (NeedsShortPath(input))
            {
                nativeInput = Path.Combine(toolDirectory, "input.bin");
                await CopyFileAsync(input, nativeInput, token).ConfigureAwait(false);
            }
            var nativeOutput = NeedsShortPath(temporaryOutput) ? Path.Combine(toolDirectory, "output.bin") : temporaryOutput;

            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(tool)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                }
            };
            string[] arguments = create
                ? ["-9", "-S", "lzma", "-e", "-f", "-s", nativeSource, nativeInput, nativeOutput]
                : ["-d", "-f", "-s", nativeSource, nativeInput, nativeOutput];
            foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
            token.ThrowIfCancellationRequested();
            if (!process.Start()) throw new IOException("Unable to start xdelta3.");
            // Drain both streams even during cancellation so a full pipe cannot block shutdown.
            var error = process.StandardError.ReadToEndAsync();
            var standardOutput = process.StandardOutput.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync(token).ConfigureAwait(false);
            }
            catch
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                await Task.WhenAll(error, standardOutput).ConfigureAwait(false);
                throw;
            }
            var details = ((await error.ConfigureAwait(false)) + (await standardOutput.ConfigureAwait(false))).Trim();
            if (process.ExitCode != 0)
                throw new InvalidDataException("xdelta3 failed: " + (details.Length > 500 ? details[..500] : details));
            token.ThrowIfCancellationRequested();
            if (!SamePath(nativeOutput, temporaryOutput))
                await CopyFileAsync(nativeOutput, temporaryOutput, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporaryOutput, output, overwrite: true);
        }
        finally
        {
            TryDelete(temporaryOutput);
            try { Directory.Delete(toolDirectory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static bool NeedsShortPath(string path) => path.Length >= 240;

    private static async Task CopyFileAsync(string source, string destination, CancellationToken token)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await input.CopyToAsync(output, token).ConfigureAwait(false);
    }

    internal static bool SamePath(string left, string right) => string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
