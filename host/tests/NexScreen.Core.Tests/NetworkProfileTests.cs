using NexScreen.Core.Net;
using Xunit;

namespace NexScreen.Core.Tests;

public class NetworkProfileTests
{
    [Fact]
    public void ParsesOneNetworkPerLine()
    {
        var networks = NetworkProfile.Parse("Private|Fenita_5G|Wi-Fi\r\nPublic|Red 2|Ethernet\r\n\r\n");

        Assert.Equal(2, networks.Count);
        Assert.Equal(new NetworkInfo("Private", "Fenita_5G", "Wi-Fi"), networks[0]);
        Assert.Equal("Ethernet", networks[1].Interface);
    }

    [Fact]
    public void IgnoresMalformedLines()
    {
        Assert.Empty(NetworkProfile.Parse("error raro\n|sin|categoria\n"));
    }

    [Fact]
    public void VirtualAdaptersNeverTriggerTheWarning()
    {
        var networks = NetworkProfile.Parse("Private|Fenita_5G|Wi-Fi|False\nPublic|Red|Ethernet 4|True");

        Assert.Empty(NetworkProfile.PublicOnes(networks));
    }

    [Fact]
    public void KeepsOnlyPublicNetworks()
    {
        var networks = NetworkProfile.Parse("Private|A|Wi-Fi\nPublic|B|Wi-Fi 2\nDomainAuthenticated|C|Ethernet");

        Assert.Equal(["B"], NetworkProfile.PublicOnes(networks).Select(n => n.Name));
    }
}
