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
    [InlineData("ZeroTier Virtual Port", true, true)]
    [InlineData("TAP-Windows Adapter V9", true, false)]
    [InlineData("Hyper-V Virtual Ethernet Adapter", false, true)]
    [InlineData("Realtek USB GbE Family Controller #2", false, false)]
    [InlineData("Intel(R) Wi-Fi 7 BE200 320MHz", false, false)]
    [InlineData("eth0", false, false)]
    public void Tunnels_and_virtual_machines_are_told_by_their_adapters(string description, bool tunnel, bool virtualMachine) =>
        Assert.Equal((tunnel, virtualMachine), (LocalNetworks.IsTunnel(description), LocalNetworks.IsVirtual(description)));

    [Fact]
    public void A_network_that_was_named_is_used_and_no_other_in_its_place()
    {
        Assert.All(LocalNetworks.List(), network => Assert.Equal(network.Name, LocalNetworks.Choose(network.Name)?.Name));
        Assert.True(LocalNetworks.Choose(null) is not { } chosen || !LocalNetworks.IsTunnel(chosen.Description));
        Assert.Null(LocalNetworks.Choose("no such network"));
    }
}
