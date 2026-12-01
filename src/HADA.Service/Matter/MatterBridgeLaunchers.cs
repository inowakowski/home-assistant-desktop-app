using HADA.Core;
using HADA.Engine.Matter;
using HADA.Platform.Windows.Network;

namespace HADA.Service.Matter;

public static class MatterBridgeLaunchers
{
    /// <summary>The launcher for the account this process runs as, for the bridge this copy of HADA came with.</summary>
    public static IMatterBridgeLauncher ForThisProcess()
    {
        var files = MatterBridgeFiles.Beside(AppContext.BaseDirectory);
        return OperatingSystem.IsWindows() && AppInstance.RunsAsSystem()
            ? new LocalServiceBridgeLauncher(files)
            : new MatterBridgeLauncher(files);
    }

    /// <summary>
    /// Tells whether the firewall keeps a network out. Known for the installed Windows app, whose installer's rule
    /// opens it to private networks and domains. A portable copy has no rule of its own: Windows asks the user.
    /// </summary>
    public static Func<LocalNetwork, bool>? IsClosedTo() =>
        OperatingSystem.IsWindows() && AppInstance.RunsAsSystem()
            ? static network => OperatingSystem.IsWindows() && WindowsNetworkLocation.IsPublic(network.Name)
            : null;
}
