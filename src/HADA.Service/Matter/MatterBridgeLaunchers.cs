using HADA.Core;
using HADA.Engine.Matter;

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
}
