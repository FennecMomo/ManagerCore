using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ManagerCore.Tests;

internal sealed class TestApp : IDisposable
{
    private static readonly string TemporaryRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ManagerCore.Tests"));
    private readonly bool ownsDirectory;
    public string DataDirectory { get; }
    public ApplicationFactory Factory { get; }

    public TestApp(string? existingDirectory = null, bool useDefaultRateLimits = false, TimeProvider? timeProvider = null)
    {
        ownsDirectory = existingDirectory is null;
        DataDirectory = existingDirectory ?? Path.Combine(TemporaryRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataDirectory);
        Factory = new ApplicationFactory(DataDirectory, useDefaultRateLimits, timeProvider);
    }

    public HttpClient CreateClient() => Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        HandleCookies = true,
        BaseAddress = new Uri("http://localhost")
    });

    public HttpClient CreateClient(CookieContainer cookies) => Factory.CreateDefaultClient(
        new Uri("http://localhost"), new CookieContainerHandler(cookies));

    public void Dispose()
    {
        Factory.Dispose();
        var target = Path.GetFullPath(DataDirectory);
        if (ownsDirectory && target.StartsWith(TemporaryRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            try { Directory.Delete(target, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

internal sealed class ApplicationFactory(string dataDirectory, bool useDefaultRateLimits, TimeProvider? timeProvider) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var serverRoot = FindServerRoot();
        builder.UseContentRoot(serverRoot);
        builder.UseEnvironment("Testing");
        if (timeProvider is not null)
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(timeProvider);
            });
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ManagerCore:DataDirectory"] = dataDirectory,
                ["ManagerCore:ListenAddress"] = "127.0.0.1",
                ["ManagerCore:Port"] = "5088",
                ["ManagerCore:HttpPort"] = "0"
            };
            if (!useDefaultRateLimits)
            {
                settings["ManagerCore:IpRequestsPerMinute"] = "10000";
                settings["ManagerCore:SoftwareRequestsPerMinute"] = "10000";
            }
            configuration.AddInMemoryCollection(settings);
        });
    }

    private static string FindServerRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "ManagerCore.Server");
            if (File.Exists(Path.Combine(candidate, "ManagerCore.Server.csproj"))) return candidate;
        }
        throw new DirectoryNotFoundException("无法定位 ManagerCore.Server 测试内容目录。");
    }
}

internal static class Api
{
    public const string Password = "ManagerCore-Test!12345";

    public static async Task<HttpClient> Register(TestApp app, string username)
    {
        var client = app.CreateClient();
        using var response = await Mutate(client, HttpMethod.Post, "/api/v1/account/register", new { username, password = Password });
        await Expect(response, HttpStatusCode.OK, HttpStatusCode.Created);
        using var me = await client.GetAsync("/api/v1/account/me");
        await Expect(me, HttpStatusCode.OK);
        var user = await Json(me);
        Assert.Equal(username, user.GetProperty("username").GetString());
        return client;
    }

    public static async Task<HttpResponseMessage> Mutate(HttpClient client, HttpMethod method, string path, object? payload = null)
    {
        using var csrfResponse = await client.GetAsync("/api/v1/account/csrf");
        await Expect(csrfResponse, HttpStatusCode.OK);
        var csrf = (await Json(csrfResponse)).GetProperty("token").GetString();
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-CSRF-Token", csrf);
        if (payload is not null) request.Content = JsonContent.Create(payload);
        return await client.SendAsync(request);
    }

    public static async Task<JsonElement> CreateSoftware(HttpClient owner, string name, bool acceptsFeedback = true)
    {
        using var response = await Mutate(owner, HttpMethod.Post, "/api/v1/software", new { name, description = "自动化验收软件", acceptsFeedback });
        await Expect(response, HttpStatusCode.OK, HttpStatusCode.Created);
        return await Json(response);
    }

    public static FeedbackDraft Draft(string softwareId, string? submissionId = null, string title = "提交问题") => new(
        softwareId, submissionId ?? Guid.NewGuid().ToString(), "Problem", title,
        "复现步骤：打开软件后执行操作。", "测试用户", "1.0.0", "Windows", "X64", "X64");

    public static string Token() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static async Task<HttpResponseMessage> Submit(HttpClient client, FeedbackDraft draft, string token, params Upload[] files)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/feedback");
        request.Headers.Add("X-Feedback-Token", token);
        if (files.Length == 0) request.Content = JsonContent.Create(draft);
        else
        {
            var form = new MultipartFormDataContent();
            form.Add(new StringContent(JsonSerializer.Serialize(draft, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json"), "metadata");
            foreach (var file in files)
            {
                var content = new ByteArrayContent(file.Bytes);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(file.ContentType);
                form.Add(content, "files", file.FileName);
            }
            request.Content = form;
        }
        return await client.SendAsync(request);
    }

    public static async Task<JsonElement> SubmitReceipt(HttpClient client, FeedbackDraft draft, string token, params Upload[] files)
    {
        using var response = await Submit(client, draft, token, files);
        await Expect(response, HttpStatusCode.OK, HttpStatusCode.Created);
        return await Json(response);
    }

    public static async Task<HttpResponseMessage> Receipt(HttpClient client, string id, string token, bool close = false)
    {
        using var request = new HttpRequestMessage(close ? HttpMethod.Post : HttpMethod.Get,
            $"/api/v1/feedback/{id}" + (close ? "/close" : ""));
        request.Headers.Add("X-Feedback-Token", token);
        return await client.SendAsync(request);
    }

    public static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    public static async Task Expect(HttpResponseMessage response, params HttpStatusCode[] statuses)
    {
        Assert.True(statuses.Contains(response.StatusCode),
            $"预期 HTTP {string.Join("/", statuses.Select(status => (int)status))}，实际 {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }
}

internal sealed record FeedbackDraft(string SoftwareId, string SubmissionId, string Category, string Title, string Body,
    string? ReporterName = null, string? AppVersion = null, string? OsDescription = null,
    string? OsArchitecture = null, string? ProcessArchitecture = null);
internal sealed record Upload(string FileName, byte[] Bytes, string ContentType = "application/octet-stream");
