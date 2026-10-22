using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
try
{
    if (args.Length == 0 || args[0] is "help" or "--help")
    {
        Console.WriteLine("submit --server URL --software GUID --title TEXT --body TEXT --state PATH [--registration-file PATH] [--category Problem|Suggestion|Experience|Other] [--file PATH ...]\nsend|query|close --state PATH\nThe state file contains the private feedback token. Do not share or commit it.");
        return 0;
    }
    var command = args[0];
    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    var attachmentPaths = new List<string>();
    for (var i = 1; i < args.Length; i += 2)
    {
        if (i + 1 >= args.Length || !args[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException("Options must have --name value pairs.");
        if (args[i] == "--file") attachmentPaths.Add(Path.GetFullPath(args[i + 1]));
        else if (!values.TryAdd(args[i], args[i + 1])) throw new ArgumentException("Duplicate option: " + args[i]);
    }
    string Required(string name) => values.GetValueOrDefault(name) is { Length: > 0 } value ? value : throw new ArgumentException("Missing option: " + name);
    var statePath = Path.GetFullPath(Required("--state"));
    ClientState state;
    if (command == "submit")
    {
        if (File.Exists(statePath)) throw new ArgumentException("State already exists. Use send --state to retry the original request; use another state file for new feedback.");
        RegistrationConfig? registration = null;
        if (values.TryGetValue("--registration-file", out var registrationPath))
        {
            registration = JsonSerializer.Deserialize<RegistrationConfig>(await File.ReadAllTextAsync(registrationPath), json) ?? throw new ArgumentException("Invalid registration file.");
            if (string.IsNullOrWhiteSpace(registration.RegistrationToken)) throw new ArgumentException("Missing registrationToken.");
            values.TryAdd("--server", registration.Server);
            values.TryAdd("--software", registration.SoftwareId.ToString());
            if (Guid.Parse(Required("--software")) != registration.SoftwareId || new Uri(Required("--server")).GetLeftPart(UriPartial.Authority) != new Uri(registration.Server).GetLeftPart(UriPartial.Authority)) throw new ArgumentException("Registration must match the server and software.");
        }
        var server = new Uri(Required("--server").TrimEnd('/') + "/", UriKind.Absolute);
        if (server.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(server.UserInfo) || server.AbsolutePath != "/" || !string.IsNullOrEmpty(server.Query)) throw new ArgumentException("Server must be an HTTP(S) origin without credentials or a path.");
        var software = Guid.Parse(Required("--software"));
        var category = values.GetValueOrDefault("--category", "Problem");
        if (category is not ("Problem" or "Suggestion" or "Experience" or "Other")) throw new ArgumentException("Unknown feedback category.");
        var files = new List<StoredFile>();
        foreach (var path in attachmentPaths)
        {
            await using var stream = File.OpenRead(path);
            files.Add(new(path, Path.GetFileName(path), stream.Length, Convert.ToHexString(await SHA256.HashDataAsync(stream))));
        }
        var metadata = new Metadata(software, Guid.NewGuid(), category, Required("--title"), Required("--body"),
            values.GetValueOrDefault("--reporter"), values.GetValueOrDefault("--app-version"), RuntimeInformation.OSDescription,
            RuntimeInformation.OSArchitecture.ToString(), RuntimeInformation.ProcessArchitecture.ToString());
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        state = new(server.ToString(), token, metadata, files, null, registration?.RegistrationToken);
        await SaveState(statePath, state, replace: false);
        Console.WriteLine("Saved submission ID and token before sending. Reuse this state file if the connection fails.");
    }
    else if (command is "send" or "query" or "close")
    {
        state = JsonSerializer.Deserialize<ClientState>(await File.ReadAllTextAsync(statePath), json) ?? throw new InvalidDataException("Invalid state file.");
    }
    else throw new ArgumentException("Unknown command. Use help.");

    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(state.Server), Timeout = TimeSpan.FromMinutes(3) };
    async Task<HttpRequestMessage> MakeRequest()
    {
        if (command is "query" or "close")
        {
            if (state.ReceiptId is null) throw new InvalidOperationException("No receipt ID was saved. Use send with this state first to recover the original receipt.");
            var route = "api/v1/feedback/" + state.ReceiptId + (command == "close" ? "/close" : "");
            var lookup = new HttpRequestMessage(command == "close" ? HttpMethod.Post : HttpMethod.Get, route);
            lookup.Headers.Add("X-Feedback-Token", state.Token);
            return lookup;
        }
        var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/feedback");
        request.Headers.Add("X-Feedback-Token", state.Token);
        if (command is "submit" or "send" && state.RegistrationToken is { Length: > 0 }) request.Headers.Add("X-Software-Registration", state.RegistrationToken);
        try
        {
            if (state.Files.Count == 0) request.Content = new StringContent(JsonSerializer.Serialize(state.Metadata, json), Encoding.UTF8, "application/json");
            else
            {
                var form = new MultipartFormDataContent();
                request.Content = form;
                // The protocol requires metadata to be the first multipart section.
                form.Add(new StringContent(JsonSerializer.Serialize(state.Metadata, json), Encoding.UTF8, "application/json"), "metadata");
                foreach (var file in state.Files)
                {
                    // Verify and upload through the same handle on every attempt.
                    // FileShare.Read prevents a writer from changing bytes mid-upload.
                    var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    try
                    {
                        if (stream.Length != file.Size || Convert.ToHexString(await SHA256.HashDataAsync(stream)) != file.Sha256)
                            throw new InvalidDataException("An attachment changed. Restore its original bytes to retry, or create a new submission with another state file.");
                        stream.Position = 0;
                        var content = new StreamContent(stream);
                        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                        form.Add(content, "files", file.Name);
                    }
                    catch { await stream.DisposeAsync(); throw; }
                }
            }
            return request;
        }
        catch { request.Dispose(); throw; }
    }
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            using var request = await MakeRequest();
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            var body = await response.Content.ReadAsStringAsync();
            if (attempt < 3 && (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500))
            {
                var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(attempt * 2);
                if (delay > TimeSpan.FromSeconds(60)) delay = TimeSpan.FromSeconds(60);
                if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
                Console.WriteLine($"HTTP {(int)response.StatusCode}; retrying the same persisted submission after {delay.TotalSeconds:0} seconds.");
                await Task.Delay(delay); continue;
            }
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)response.StatusCode}: {body}");
            using var receipt = JsonDocument.Parse(body);
            state = state with { ReceiptId = receipt.RootElement.GetProperty("id").GetGuid() };
            await SaveState(statePath, state, replace: true);
            Console.WriteLine(body);
            return 0;
        }
        catch (Exception error) when (attempt < 3 && error is HttpRequestException or TaskCanceledException)
        {
            Console.WriteLine("Connection interrupted; retrying the same persisted submission.");
            await Task.Delay(TimeSpan.FromSeconds(attempt * 2));
        }
    }

    async Task SaveState(string path, ClientState value, bool replace)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (OperatingSystem.IsWindows())
                {
                    var acl = new FileSecurity();
                    acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                    acl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, AccessControlType.Allow));
                    acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
                    new FileInfo(temporary).SetAccessControl(acl);
                }
                else File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                await JsonSerializer.SerializeAsync(stream, value, json);
                await stream.FlushAsync();
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: replace);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

record Metadata(Guid SoftwareId, Guid SubmissionId, string Category, string Title, string Body, string? ReporterName,
    string? AppVersion, string? OsDescription, string? OsArchitecture, string? ProcessArchitecture);
record StoredFile(string Path, string Name, long Size, string Sha256);
record ClientState(string Server, string Token, Metadata Metadata, List<StoredFile> Files, Guid? ReceiptId, string? RegistrationToken = null);
record RegistrationConfig(string Server, Guid SoftwareId, string RegistrationToken);
