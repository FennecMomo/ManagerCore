using System.Net;

namespace ManagerCore.Server.Platform;

public sealed record ServerOptions(string DataDirectory, string ListenAddress, int Port, int IpRequestsPerMinute, int SoftwareRequestsPerMinute, int? HttpPort = null)
{
    public static ServerOptions Load(IConfiguration configuration)
    {
        var section = configuration.GetSection("ManagerCore");
        var directory = section["DataDirectory"] ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ManagerCore");
        var address = section["ListenAddress"] ?? "0.0.0.0";
        var port = section.GetValue("Port", 5088);
        var httpPort = section.GetValue<int?>("HttpPort");
        if (httpPort == 0) httpPort = null;
        var ipLimit = section.GetValue("IpRequestsPerMinute", 60);
        var softwareLimit = section.GetValue("SoftwareRequestsPerMinute", 12);
        if (!IPAddress.TryParse(address, out _) || port is < 1 or > 65535 || (httpPort.HasValue && (httpPort.Value is < 1 or > 65535 || httpPort.Value == port)) || ipLimit < 1 || softwareLimit < 1)
            throw new InvalidOperationException("ManagerCore 配置中的地址、端口或请求限制无效。");
        return new(Path.GetFullPath(directory), address, port, ipLimit, softwareLimit, httpPort);
    }
}
