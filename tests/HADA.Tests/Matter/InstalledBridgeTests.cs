using System.Runtime.Versioning;
using HADA.Engine.Matter;
using HADA.Service.Matter;
using HADA.Tests.Platform;

namespace HADA.Tests.Matter;

/// <summary>
/// The packed bridge, run as the installed service runs it: by SYSTEM, as Local Service. CI does that with the bridge
/// of the packages it just built, in the folder HADA_MATTER_FOLDER names.
/// </summary>
public sealed class InstalledBridgeTests
{
    [SystemFact]
    [SupportedOSPlatform("windows")]
    public async Task The_packed_bridge_comes_up_and_ends_with_its_input()
    {
        var folder = Environment.GetEnvironmentVariable("HADA_MATTER_FOLDER");
        Assert.False(string.IsNullOrEmpty(folder), "HADA_MATTER_FOLDER is not set.");
        var launcher = new LocalServiceBridgeLauncher(new MatterBridgeFiles(Path.Combine(folder, "HADA.Matter.exe"), Path.Combine(folder, "bridge.mjs")));
        Assert.True(launcher.IsAvailable);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var bridge = launcher.Start();
        using (timeout.Token.Register(bridge.Kill))
        {
            const string Start = """
                {"type":"start","name":"test","serialNumber":"0123456789abcdef","uniqueId":"fedcba9876543210","port":5588,"passcode":34567890,"discriminator":2345,"softwareVersion":1,"softwareVersionString":"1","entities":[{"id":"audio_mute","kind":"outlet","name":"Mute","uniqueId":"u1","state":{"on":true},"reachable":true}]}
                """;
            await bridge.WriteLineAsync(Start.Trim(), timeout.Token);
            string? line;
            do
            {
                line = await bridge.ReadLineAsync();
                Assert.True(line is not null, bridge.Errors);
                Assert.DoesNotContain("\"failed\"", line, StringComparison.Ordinal);
            }
            while (!line.Contains("\"ready\"", StringComparison.Ordinal));

            bridge.EndInput();
            while (await bridge.ReadLineAsync() is not null)
            {
            }

            Assert.False(timeout.IsCancellationRequested, "The bridge did not end by itself.");
        }

        await Task.Delay(500);
        Assert.Empty(System.Diagnostics.Process.GetProcessesByName("HADA.Matter"));
    }
}
