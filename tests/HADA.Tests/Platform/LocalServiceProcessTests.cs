using System.Runtime.Versioning;
using HADA.Core;
using HADA.Platform.Windows.Network;

namespace HADA.Tests.Platform;

/// <summary>A test that only SYSTEM can run, as the installed service is. CI runs these in a task of their own.</summary>
public sealed class SystemFactAttribute : FactAttribute
{
    public SystemFactAttribute()
    {
        if (!AppInstance.RunsAsSystem())
        {
            Skip = "Needs to run as SYSTEM.";
        }
    }
}

public sealed class LocalServiceProcessTests
{
    private static readonly Dictionary<string, string> Environment = new()
    {
        ["SystemRoot"] = System.Environment.GetFolderPath(System.Environment.SpecialFolder.Windows),
        ["HADA_TEST"] = "passed on",
    };

    private static string System32 => System.Environment.GetFolderPath(System.Environment.SpecialFolder.System);

    [WindowsTheory]
    [InlineData(@"C:\a b\node.exe", new[] { "--x" }, "\"C:\\a b\\node.exe\" \"--x\"")]
    [InlineData("n", new[] { "" }, "\"n\" \"\"")]
    [InlineData("n", new[] { "say \"hi\"" }, "\"n\" \"say \\\"hi\\\"\"")]
    [InlineData("n", new[] { @"C:\folder\" }, "\"n\" \"C:\\folder\\\\\"")]
    [InlineData("n", new[] { "a\\\"b" }, "\"n\" \"a\\\\\\\"b\"")]
    [SupportedOSPlatform("windows")]
    public void Arguments_arrive_as_they_were_given(string executable, string[] arguments, string expected) =>
        Assert.Equal(expected, LocalServiceProcess.CommandLine(executable, arguments));

    [SystemFact]
    [SupportedOSPlatform("windows")]
    public async Task Runs_as_local_service_without_privileges()
    {
        using var process = LocalServiceProcess.Start(Path.Combine(System32, "whoami.exe"), ["/all"], System32, Environment);
        var output = await ReadAllAsync(process);

        Assert.True(await process.WaitForExitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("S-1-5-19", output, StringComparison.Ordinal);
        Assert.DoesNotContain("SeImpersonatePrivilege", output, StringComparison.Ordinal);
        Assert.DoesNotContain("SeDebugPrivilege", output, StringComparison.Ordinal);
    }

    [SystemFact]
    [SupportedOSPlatform("windows")]
    public async Task Gets_its_input_and_the_environment_it_is_given()
    {
        using var process = LocalServiceProcess.Start(Path.Combine(System32, "more.com"), [], System32, Environment);
        await process.Input.WriteAsync("from the service\r\n"u8.ToArray());
        process.Input.Dispose();

        Assert.Contains("from the service", await ReadAllAsync(process), StringComparison.Ordinal);

        using var shell = LocalServiceProcess.Start(Path.Combine(System32, "cmd.exe"), ["/d", "/c", "set"], System32, Environment);
        var variables = await ReadAllAsync(shell);
        Assert.True(variables.Contains("HADA_TEST=passed on", StringComparison.Ordinal), $"cmd /c set wrote: {variables}");
        Assert.False(variables.Contains("ProgramData=", StringComparison.OrdinalIgnoreCase), $"cmd /c set wrote: {variables}");
    }

    [SystemFact]
    [SupportedOSPlatform("windows")]
    public async Task Can_start_no_programs_of_its_own()
    {
        using var process = LocalServiceProcess.Start(
            Path.Combine(System32, "cmd.exe"), ["/d", "/c", $"echo started& {Path.Combine(System32, "whoami.exe")}"], System32, Environment);
        var output = await ReadAllAsync(process);

        // It ran, and what it tried to start did not.
        Assert.True(output.Contains("started", StringComparison.Ordinal), $"cmd wrote: {output}");
        Assert.False(output.Contains("local service", StringComparison.OrdinalIgnoreCase), $"cmd wrote: {output}");
    }

    [SystemFact]
    [SupportedOSPlatform("windows")]
    public async Task Is_ended_whatever_it_is_doing()
    {
        // It waits for input that never comes.
        using var process = LocalServiceProcess.Start(Path.Combine(System32, "more.com"), [], System32, Environment);
        Assert.False(await process.WaitForExitAsync(TimeSpan.FromMilliseconds(300)));

        process.Kill();

        Assert.True(await process.WaitForExitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>What the program wrote, once it has ended; a program that does not end in time fails the test, and is ended.</summary>
    [SupportedOSPlatform("windows")]
    private static async Task<string> ReadAllAsync(LocalServiceProcess process)
    {
        try
        {
            return await new StreamReader(process.Output).ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
            process.Kill();
            throw;
        }
    }
}
