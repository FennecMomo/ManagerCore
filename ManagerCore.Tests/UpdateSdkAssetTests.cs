using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace ManagerCore.Tests;

public sealed class UpdateSdkAssetTests
{
    [Fact]
    public async Task AnonymousSdkIncludesBuildableSourcesPinnedToolAndMatchingManifest()
    {
        using var app = new TestApp();
        using var client = app.CreateClient();
        using var metadata = await client.GetAsync("/api/v1/browser/sdks/managercore-updates");
        await Api.Expect(metadata, HttpStatusCode.OK);
        var manifest = await Api.Json(metadata);
        Assert.Equal("win-x64", manifest.GetProperty("platform").GetString());
        Assert.Equal("xdelta3-3.2.1-lzma", manifest.GetProperty("algorithm").GetString());
        using var download = await client.GetAsync(manifest.GetProperty("downloadPath").GetString());
        await Api.Expect(download, HttpStatusCode.OK);
        var bytes = await download.Content.ReadAsByteArrayAsync();
        Assert.Equal(manifest.GetProperty("sha256").GetString(), Hash(bytes));
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var hashes = manifest.GetProperty("fileHashes");
        Assert.Equal(hashes.EnumerateObject().Count(), zip.Entries.Count);
        Assert.Contains(zip.Entries, item => item.FullName == "ManagerCore.Updates/ManagerCore.Updates.csproj");
        Assert.Contains(zip.Entries, item => item.FullName == "examples/UpdateClient/UpdateClient.csproj");
        Assert.Contains(zip.Entries, item => item.FullName == "examples/UpdateClient/Program.cs");
        Assert.Contains(zip.Entries, item => item.FullName == "examples/UpdateClient/README.md");
        Assert.Contains(zip.Entries, item => item.FullName.EndsWith("/BinaryDelta.cs"));
        foreach (var entry in zip.Entries)
        {
            Assert.False(Path.IsPathRooted(entry.FullName));
            Assert.DoesNotContain("..", entry.FullName.Split('/'));
            Assert.DoesNotContain("/obj/", entry.FullName); Assert.DoesNotContain("/bin/", entry.FullName);
            Assert.DoesNotContain("connection.json", entry.FullName);
            using var input = entry.Open(); using var output = new MemoryStream(); await input.CopyToAsync(output);
            Assert.Equal(hashes.GetProperty(entry.FullName).GetString(), Hash(output.ToArray()));
        }
        var tool = Assert.Single(zip.Entries, item => item.Name.Equals("xdelta3.exe", StringComparison.OrdinalIgnoreCase));
        using (var input = tool.Open())
            Assert.Equal("2081fb24a7b8a89d068b58e7d9353647d5fc1512a68bb6a37f71fc60ca84d943", Convert.ToHexString(await SHA256.HashDataAsync(input)).ToLowerInvariant());
        Assert.Contains(zip.Entries, item => item.Name.Contains("LICENSE", StringComparison.OrdinalIgnoreCase));
        using var capabilityResponse = await client.GetAsync("/api/v1/capabilities");
        var capabilities = await Api.Json(capabilityResponse);
        Assert.True(capabilities.GetProperty("updates").GetProperty("enabled").GetBoolean());
        Assert.Equal(0.6, capabilities.GetProperty("updates").GetProperty("maxPatchRatio").GetDouble());
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
