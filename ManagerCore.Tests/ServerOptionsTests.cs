using ManagerCore.Server.Platform;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ManagerCore.Tests;

public sealed class ServerOptionsTests
{
    [Fact]
    public void AdditionalHttpListenerDefaultsToDisabledInCode()
    {
        var options = ServerOptions.Load(Configuration());
        Assert.Null(options.HttpPort);
    }

    [Fact]
    public void Port80CanBeConfiguredAsAnAdditionalHttpListener()
    {
        var options = ServerOptions.Load(Configuration("80"));
        Assert.Equal(80, options.HttpPort);
        Assert.Equal(5088, options.Port);
    }

    [Fact]
    public void ZeroExplicitlyDisablesTheAdditionalHttpListener()
    {
        var options = ServerOptions.Load(Configuration("0"));
        Assert.True(options.HttpPort is null or 0);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("65536")]
    [InlineData("5088")]
    [InlineData("not-a-port")]
    public void InvalidOrDuplicateAdditionalPortsAreRejected(string httpPort)
    {
        Assert.Throws<InvalidOperationException>(() => ServerOptions.Load(Configuration(httpPort)));
    }

    private static IConfiguration Configuration(string? httpPort = null) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ManagerCore:DataDirectory"] = Path.Combine(Path.GetTempPath(), "ManagerCore.Configuration.Tests"),
            ["ManagerCore:ListenAddress"] = "127.0.0.1",
            ["ManagerCore:Port"] = "5088",
            ["ManagerCore:HttpPort"] = httpPort
        }).Build();
}
