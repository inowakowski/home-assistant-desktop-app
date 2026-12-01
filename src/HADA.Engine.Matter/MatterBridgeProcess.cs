using System.Diagnostics;
using System.Text;

namespace HADA.Engine.Matter;

/// <summary>The running bridge: JSON lines to it, JSON lines from it.</summary>
public interface IMatterBridge : IAsyncDisposable
{
    Task WriteLineAsync(string line, CancellationToken cancellationToken);

    /// <summary>The next line; <see langword="null"/> when the bridge has ended.</summary>
    Task<string?> ReadLineAsync(CancellationToken cancellationToken);

    /// <summary>The end of what it complained about outside its messages, such as why it crashed; usually empty.</summary>
    string Errors { get; }
}

public interface IMatterBridgeLauncher
{
    /// <summary>Whether this copy of HADA came with the bridge.</summary>
    bool IsAvailable { get; }

    /// <exception cref="IOException">The bridge could not be started.</exception>
    IMatterBridge Start();
}

/// <summary>
/// The bridge as it is packed with HADA: a folder named <c>matter</c> beside the service's, holding Node.js and the
/// bridge's program.
/// </summary>
/// <param name="Executable">Node.js, under a name of HADA's own, by which its process and its firewall rule are told.</param>
/// <param name="Script">The bridge's program.</param>
public sealed record MatterBridgeFiles(string Executable, string Script)
{
    public const string FolderName = "matter";

    public bool Exist => File.Exists(Executable) && File.Exists(Script);

    /// <summary>
    /// Node's permission model lets the bridge read its own folder, and nothing else: it writes no files, starts no
    /// programs and loads no native code.
    /// </summary>
    public IReadOnlyList<string> Arguments =>
    [
        "--permission",
        $"--allow-fs-read={Path.Combine(Path.GetDirectoryName(Script)!, "*")}",
        "--disable-warning=ExperimentalWarning",
        Script,
    ];

    /// <summary>The files of the copy of HADA whose service runs from <paramref name="serviceFolder"/>.</summary>
    public static MatterBridgeFiles Beside(string serviceFolder)
    {
        ArgumentNullException.ThrowIfNull(serviceFolder);
        var folder = Path.GetFullPath(Path.Combine(serviceFolder, "..", FolderName));
        return new MatterBridgeFiles(
            Path.Combine(folder, OperatingSystem.IsWindows() ? "HADA.Matter.exe" : "HADA.Matter"),
            Path.Combine(folder, "bridge.mjs"));
    }

    /// <summary>
    /// What the bridge finds in its environment: what Windows' networking needs, and nothing of the service's own.
    /// In particular none of the variables Node takes options from, such as <c>NODE_OPTIONS</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Environment { get; } = CreateEnvironment();

    private static Dictionary<string, string> CreateEnvironment()
    {
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "SystemRoot", "windir", "SystemDrive", "TEMP", "TMP", "LANG" })
        {
            if (System.Environment.GetEnvironmentVariable(name) is { Length: > 0 } value)
            {
                environment[name] = value;
            }
        }

        return environment;
    }
}

/// <summary>Runs the bridge as the account the service runs as: a portable copy's user, or the user on Linux and macOS.</summary>
public sealed class MatterBridgeLauncher(MatterBridgeFiles files) : IMatterBridgeLauncher
{
    public bool IsAvailable => files.Exist;

    public IMatterBridge Start()
    {
        var start = new ProcessStartInfo(files.Executable, files.Arguments)
        {
            WorkingDirectory = Path.GetDirectoryName(files.Script)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment.Clear();
        foreach (var (name, value) in MatterBridgeFiles.Environment)
        {
            start.Environment[name] = value;
        }

        try
        {
            return new RunningBridge(Process.Start(start) ?? throw new IOException("The Matter bridge did not start."));
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new IOException($"The Matter bridge could not be started: {ex.Message}", ex);
        }
    }

    private sealed class RunningBridge : IMatterBridge
    {
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

        private readonly Process _process;
        private readonly MatterBridgeErrors _errors = new();

        public RunningBridge(Process process)
        {
            _process = process;
            _process.ErrorDataReceived += (_, e) => _errors.Add(e.Data);
            _process.BeginErrorReadLine();
        }

        public string Errors => _errors.ToString();

        public async Task WriteLineAsync(string line, CancellationToken cancellationToken)
        {
            await _process.StandardInput.WriteAsync((line + "\n").AsMemory(), cancellationToken).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task<string?> ReadLineAsync(CancellationToken cancellationToken) =>
            await _process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);

        /// <summary>Asks the bridge to end by closing its input, and ends it when it does not.</summary>
        public async ValueTask DisposeAsync()
        {
            try
            {
                _process.StandardInput.Close();
                using var timeout = new CancellationTokenSource(StopTimeout);
                await _process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException)
            {
                try
                {
                    _process.Kill(entireProcessTree: true);
                }
                catch (Exception killed) when (killed is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // Already gone.
                }
            }

            _process.Dispose();
        }
    }
}

/// <summary>The last of what a process wrote to its error output: enough to tell why it ended, and no more.</summary>
public sealed class MatterBridgeErrors
{
    private const int MaxLength = 2000;

    private readonly StringBuilder _text = new();

    public void Add(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        lock (_text)
        {
            _text.AppendLine(line);
            if (_text.Length > MaxLength)
            {
                _text.Remove(0, _text.Length - MaxLength);
            }
        }
    }

    public override string ToString()
    {
        lock (_text)
        {
            return _text.ToString().Trim();
        }
    }
}
