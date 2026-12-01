using System.ComponentModel;
using System.Runtime.Versioning;
using System.Text;
using HADA.Engine.Matter;
using HADA.Platform.Windows.Network;

namespace HADA.Service.Matter;

/// <summary>
/// Runs the bridge for the installed Windows service, which is SYSTEM and must not listen on the network itself: as
/// Local Service, with no privileges. See <see cref="LocalServiceProcess"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class LocalServiceBridgeLauncher(MatterBridgeFiles files) : IMatterBridgeLauncher
{
    public bool IsAvailable => files.Exist;

    public IMatterBridge Start()
    {
        try
        {
            return new RunningBridge(LocalServiceProcess.Start(
                files.Executable, files.Arguments, Path.GetDirectoryName(files.Script)!, MatterBridgeFiles.Environment));
        }
        catch (Win32Exception ex)
        {
            throw new IOException($"The Matter bridge could not be started: {ex.Message}", ex);
        }
    }

    private sealed class RunningBridge : IMatterBridge
    {
        private readonly LocalServiceProcess _process;
        private readonly MatterLineReader _output;
        private readonly MatterBridgeErrors _errors = new();

        public RunningBridge(LocalServiceProcess process)
        {
            _process = process;
            _output = new MatterLineReader(new StreamReader(process.Output, Encoding.UTF8));
            _ = ReadErrorsAsync();
        }

        public string Errors => _errors.ToString();

        // The pipes are not overlapped ones: what waits on them waits on a thread.
        public Task WriteLineAsync(string line, CancellationToken cancellationToken)
        {
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            return Task.Run(() => _process.Input.Write(bytes), cancellationToken);
        }

        // A pipe whose other end is gone, as after Kill, is at its end.
        public Task<string?> ReadLineAsync() => Task.Run(_output.ReadLineAsync);

        public void EndInput() => _process.Input.Dispose();

        public void Kill() => _process.Kill();

        public void Dispose() => _process.Dispose();

        private async Task ReadErrorsAsync()
        {
            try
            {
                using var reader = new StreamReader(_process.Errors, Encoding.UTF8);
                while (await Task.Run(reader.ReadLine).ConfigureAwait(false) is { } line)
                {
                    _errors.Add(line);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The bridge has ended.
            }
        }
    }
}
