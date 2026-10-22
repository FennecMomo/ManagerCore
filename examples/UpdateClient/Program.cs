using ManagerCore.Updates;

if (args.Length == 0 || args.Contains("--help"))
{
    Console.WriteLine("dotnet run --project examples/UpdateClient -- --server http://localhost:5097 --software-id GUID --current-version 1.0.0 --base-file C:\\App\\app.zip [--cache-dir C:\\App\\update-cache]");
    Console.WriteLine("Checks and prepares a verified package. The host application remains responsible for shutdown and installation.");
    return 0;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
try
{
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var i = 0; i < args.Length; i += 2)
    {
        if (i + 1 >= args.Length || !args[i].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException("Each option requires a value; use --help for an example.");
        if (args[i] is not ("--server" or "--software-id" or "--current-version" or "--base-file" or "--cache-dir"))
            throw new ArgumentException("Unknown option: " + args[i]);
        if (!options.TryAdd(args[i], args[i + 1])) throw new ArgumentException("Duplicate option: " + args[i]);
    }
    string Required(string name) => options.TryGetValue(name, out var value) ? value : throw new ArgumentException("Missing option: " + name);
    var server = new Uri(Required("--server"), UriKind.Absolute);
    var softwareId = Guid.Parse(Required("--software-id"));
    var version = Required("--current-version");
    var baseline = Path.GetFullPath(Required("--base-file"));
    var cache = options.TryGetValue("--cache-dir", out var selectedCache) ? selectedCache : Path.Combine(Path.GetTempPath(), "ManagerCore-update-cache");
    using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
    var updater = new ManagerCore.Updates.UpdateClient(http);
    var plan = await updater.CheckAsync(server, softwareId, version, baseline, cancellation.Token);
    Console.WriteLine($"Current: {plan.CurrentVersion}; latest: {plan.Latest?.Version ?? "none"}; update available: {plan.UpdateAvailable}");
    if (!plan.UpdateAvailable) return 0;
    if (plan.Latest?.Kind == "link")
    {
        Console.WriteLine("The latest release is an application URL: " + plan.Latest.Url);
        Console.WriteLine("This example prepares file updates only.");
        return 2;
    }
    var prepared = await updater.DownloadPreferredAsync(plan, baseline, cache, cancellation.Token);
    Console.WriteLine("Method: " + prepared.Method);
    if (prepared.FallbackReason is not null) Console.WriteLine(prepared.FallbackReason);
    Console.WriteLine("Verified package ready for the host installer: " + prepared.Path);
    Console.WriteLine("The baseline was not replaced. Arrange application exit, backup, installation and restart in the host.");
    return 0;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    Console.Error.WriteLine("Cancelled; the baseline has not been replaced.");
    return 130;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
