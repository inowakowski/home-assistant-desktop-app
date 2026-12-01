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
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

        private readonly LocalServiceProcess _process;
        private readonly StreamReader _output;
        private readonly MatterBridgeErrors _errors = new();

        public RunningBridge(LocalServiceProcess process)
        {
            _process = process;
            _output = new StreamReader(process.Output, Encoding.UTF8);
            _ = ReadErrorsAsync();
        }

        public string Errors => _errors.ToString();

        public async Task WriteLineAsync(string line, CancellationToken cancellationToken)
        {
            // The pipe is not an overlapped one: a write or read that waits cannot be cancelled, only given up on.
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            await Task.Run(() => _process.Input.Write(bytes), CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            try
            {
                return await Task.Run(_output.ReadLine, CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // The other end is gone, which a pipe tells in this way.
                return null;
            }
        }

        public async ValueTask DisposeAsync()
        {
            // Its input ending asks the bridge to end; closing the job ends it when it does not.
            await _process.Input.DisposeAsync().ConfigureAwait(false);
            await _process.WaitForExitAsync(StopTimeout).ConfigureAwait(false);
            _process.Dispose();
        }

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
