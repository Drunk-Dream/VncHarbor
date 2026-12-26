using VncHarbor.Core;
using Xunit;

namespace VncHarbor.Core.Tests;

public class TigerVncArgumentsTests
{
    private static readonly ConnectionProfile Profile = new(Guid.NewGuid(), "Test", "desk.example");

    [Theory]
    [InlineData("desk.example", 5900, "desk.example::5900")]
    [InlineData("bücher.example", 65535, "xn--bcher-kva.example::65535")]
    [InlineData("192.0.2.1", 1, "192.0.2.1::1")]
    [InlineData("::1", 99, "[::1]::99")]
    public void DefaultsOnlySupplyExplicitTcpEndpoint(string host, int port, string expected)
    {
        var args = TigerVncArguments.Build(Profile with { Host = host, Port = port, Username = "operator" });
        Assert.Equal(expected, Assert.Single(args));
    }

    [Fact]
    public void ExplicitLevelsAndBooleansRemainIndependent()
    {
        var a = Profile with { Quality = 0, Compression = 9, ViewOnly = true };
        Assert.Equal(["-AutoSelect=0", "-QualityLevel=0", "-CustomCompressLevel=1",
            "-CompressLevel=9", "-ViewOnly=1", "desk.example::5900"], TigerVncArguments.Build(a));
        Assert.Equal(["-ViewOnly=0", "desk.example::5900"],
            TigerVncArguments.Build(Profile with { ViewOnly = false }));
        Assert.Equal(["-CustomCompressLevel=1", "-CompressLevel=0", "desk.example::5900"],
            TigerVncArguments.Build(Profile with { Compression = 0 }));
    }

    [Fact]
    public void RejectMalformedOrTruncatedTargetsAndInvalidOptions()
    {
        var longHost = string.Join(".", Enumerable.Repeat(new string('a', 62), 4));
        Assert.True(ConnectionProfile.ValidHost(longHost));
        foreach (var bad in new[]
        {
            Profile with { Host = longHost }, Profile with { Host = "-listen" },
            Profile with { Host = "::1\0" }, Profile with { Host = "host::5900" },
            Profile with { Port = 65536 }, Profile with { Port = 0 },
            Profile with { Quality = 10 }, Profile with { Compression = -1 }
        }) Assert.Throws<ArgumentException>(() => TigerVncArguments.Build(bad));
    }
}
