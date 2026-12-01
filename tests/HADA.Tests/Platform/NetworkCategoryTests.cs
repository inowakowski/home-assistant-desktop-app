using System.Runtime.Versioning;
using HADA.Core;
using HADA.Platform.Windows.Network;

namespace HADA.Tests.Platform;

public sealed class NetworkCategoryTests
{
    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void Windows_can_be_asked_about_every_network()
    {
        foreach (var network in LocalNetworks.List())
        {
            _ = WindowsNetworkLocation.IsPublic(network.Name);
        }

        Assert.False(WindowsNetworkLocation.IsPublic("no such network"));
    }

    [Theory]
    [InlineData("ZeroTier Virtual Port", true)]
    [InlineData("Hyper-V Virtual Ethernet Adapter", true)]
    [InlineData("TAP-Windows Adapter V9", true)]
    [InlineData("Realtek USB GbE Family Controller #2", false)]
    [InlineData("Intel(R) Wi-Fi 7 BE200 320MHz", false)]
    [InlineData("eth0", false)]
    public void Tunnels_and_virtual_machines_are_told_by_their_adapters(string description, bool expected) =>
        Assert.Equal(expected, LocalNetworks.IsVirtual(description));

    [Fact]
    public void A_network_that_was_named_is_used_and_no_other_in_its_place()
    {
        var networks = LocalNetworks.List();

        Assert.Equal(networks.Count > 0 ? networks[0] : null, LocalNetworks.Choose(null));
        Assert.Equal(networks.Count > 0 ? networks[0] : null, LocalNetworks.Choose(networks.Count > 0 ? networks[0].Name : "none"));
        Assert.Null(LocalNetworks.Choose("no such network"));
    }
}
