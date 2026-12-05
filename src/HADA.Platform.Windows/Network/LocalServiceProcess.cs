using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace HADA.Platform.Windows.Network;

/// <summary>
/// A program the installed service starts with fewer rights than its own. The service is SYSTEM, which may do
/// anything; what listens on the network should not be. It runs as Local Service, Windows' account for just this,
/// without any of that account's privileges, in a job that ends it together with the service and lets it start no
/// programs of its own.
/// </summary>
public sealed partial class LocalServiceProcess : IDisposable
{
    private readonly SafeProcessHandle _process;
    private readonly SafeFileHandle _job;

    private LocalServiceProcess(SafeProcessHandle process, SafeFileHandle job, Stream input, Stream output, Stream errors)
    {
        _process = process;
        _job = job;
        Input = input;
        Output = output;
        Errors = errors;
    }

    /// <summary>What is written here the program reads from its standard input.</summary>
    public Stream Input { get; }

    public Stream Output { get; }

    public Stream Errors { get; }

    /// <summary>Starts the program. Only SYSTEM can.</summary>
    /// <exception cref="Win32Exception">Windows refused a step of it.</exception>
    public static LocalServiceProcess Start(
        string executable, IReadOnlyList<string> arguments, string workingFolder, IReadOnlyDictionary<string, string> environment)
    {
        ArgumentNullException.ThrowIfNull(executable);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(environment);

        using var token = LogOnWithoutPrivileges();
        var job = CreateJob();
        SafeFileHandle? input = null, output = null, errors = null;
        try
        {
            CreatePipe(out var childInput, out input, readEndIsInherited: true);
            using (childInput)
            {
                CreatePipe(out output, out var childOutput, readEndIsInherited: false);
                using (childOutput)
                {
                    CreatePipe(out errors, out var childErrors, readEndIsInherited: false);
                    using (childErrors)
                    {
                        var process = Create(token, job, executable, arguments, workingFolder, environment, childInput, childOutput, childErrors);
                        return new LocalServiceProcess(
                            process,
                            job,
                            new FileStream(input, FileAccess.Write, bufferSize: 1),
                            new FileStream(output, FileAccess.Read, bufferSize: 1),
                            new FileStream(errors, FileAccess.Read, bufferSize: 1));
                    }
                }
            }
        }
        catch
        {
            input?.Dispose();
            output?.Dispose();
            errors?.Dispose();
            job.Dispose();
            throw;
        }
    }

    /// <summary>Waits for the program to end by itself. False when it did not in time.</summary>
    public async Task<bool> WaitForExitAsync(TimeSpan timeout)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
        while (WaitForSingleObject(_process, 0) == WaitTimeout)
        {
            if (Stopwatch.GetTimestamp() > deadline)
            {
                return false;
            }

            await Task.Delay(50).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>Ends the program, whatever it is doing.</summary>
    public void Kill() => _job.Dispose();

    /// <summary>Closes the pipes and the job, which ends the program if it still runs.</summary>
    public void Dispose()
    {
        Input.Dispose();
        _job.Dispose();
        _process.Dispose();
        Output.Dispose();
        Errors.Dispose();
    }

    /// <summary>The command line as Windows programs take it apart again: quoted, and quotes and what precedes them escaped.</summary>
    internal static string CommandLine(string executable, IEnumerable<string> arguments)
    {
        var line = new StringBuilder();
        foreach (var argument in arguments.Prepend(executable))
        {
            if (line.Length > 0)
            {
                line.Append(' ');
            }

            line.Append('"');
            var backslashes = 0;
            foreach (var character in argument)
            {
                if (character == '\\')
                {
                    backslashes++;
                    continue;
                }

                // Backslashes are only special before a quote, where each is doubled, and the quote gets one of its own.
                line.Append('\\', character == '"' ? (backslashes * 2) + 1 : backslashes);
                backslashes = 0;
                line.Append(character);
            }

            line.Append('\\', backslashes * 2).Append('"');
        }

        return line.ToString();
    }

    private static SafeAccessTokenHandle LogOnWithoutPrivileges()
    {
        if (!LogonUser("LocalService", "NT AUTHORITY", null, LogonService, ProviderDefault, out var account))
        {
            throw new Win32Exception();
        }

        using (account)
        {
            return CreateRestrictedToken(account, DisableMaxPrivilege, 0, 0, 0, 0, 0, 0, out var restricted)
                ? restricted
                : throw new Win32Exception();
        }
    }

    private static unsafe SafeFileHandle CreateJob()
    {
        var job = CreateJobObject(0, null);
        if (job.IsInvalid)
        {
            throw new Win32Exception();
        }

        var limits = new JobLimits
        {
            Basic = new JobBasicLimits { LimitFlags = LimitKillOnJobClose | LimitActiveProcess | LimitDieOnUnhandledException, ActiveProcessLimit = 1 },
        };
        if (!SetInformationJobObject(job, ExtendedLimitInformation, &limits, (uint)sizeof(JobLimits)))
        {
            var error = new Win32Exception();
            job.Dispose();
            throw error;
        }

        return job;
    }

    private static unsafe void CreatePipe(out SafeFileHandle read, out SafeFileHandle write, bool readEndIsInherited)
    {
        var inheritable = new SecurityAttributes { Length = (uint)sizeof(SecurityAttributes), InheritHandle = 1 };
        if (!CreatePipe(out read, out write, &inheritable, 0)
            || !SetHandleInformation(readEndIsInherited ? write : read, HandleFlagInherit, 0))
        {
            throw new Win32Exception();
        }
    }

    private static unsafe SafeProcessHandle Create(
        SafeAccessTokenHandle token,
        SafeFileHandle job,
        string executable,
        IReadOnlyList<string> arguments,
        string workingFolder,
        IReadOnlyDictionary<string, string> environment,
        SafeFileHandle input,
        SafeFileHandle output,
        SafeFileHandle errors)
    {
        // The program inherits its three pipes and nothing else the service may have open.
        nuint size = 0;
        InitializeProcThreadAttributeList(null, 1, 0, ref size);
        var attributes = new byte[size];
        var handles = stackalloc nint[3] { input.DangerousGetHandle(), output.DangerousGetHandle(), errors.DangerousGetHandle() };
        fixed (byte* list = attributes)
        {
            if (!InitializeProcThreadAttributeList(list, 1, 0, ref size))
            {
                throw new Win32Exception();
            }

            try
            {
                if (!UpdateProcThreadAttribute(list, 0, AttributeHandleList, handles, (nuint)(3 * sizeof(nint)), null, null))
                {
                    throw new Win32Exception();
                }
                var startup = new StartupInfoEx
                {
                    Info = new StartupInfo
                    {
                        Size = (uint)sizeof(StartupInfoEx),
                        Flags = UseStdHandles,
                        Input = handles[0],
                        Output = handles[1],
                        Error = handles[2],
                    },
                    Attributes = list,
                };

                // Both end with a null character, the environment with one more.
                var commandLine = (CommandLine(executable, arguments) + '\0').ToCharArray();
                var block = string.Concat(environment
                    .OrderBy(variable => variable.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(variable => $"{variable.Key}={variable.Value}\0")) + '\0';
                ProcessInformation created;
                fixed (char* line = commandLine)
                fixed (char* variables = block)
                {
                    // Suspended, so that it runs no instruction outside the job.
                    if (!CreateProcessAsUser(
                        token, executable, line, null, null, inheritHandles: true,
                        CreateNoWindow | CreateSuspended | CreateUnicodeEnvironment | ExtendedStartupInfoPresent,
                        variables, workingFolder, &startup, &created))
                    {
                        throw new Win32Exception();
                    }
                }

                var process = new SafeProcessHandle(created.Process, ownsHandle: true);
                using var thread = new SafeFileHandle(created.Thread, ownsHandle: true);
                if (!AssignProcessToJobObject(job, process) || ResumeThread(thread) == uint.MaxValue)
                {
                    var error = new Win32Exception();
                    TerminateProcess(process, 1);
                    process.Dispose();
                    throw error;
                }

                return process;
            }
            finally
            {
                DeleteProcThreadAttributeList(list);
            }
        }
    }

    private const uint LogonService = 5;
    private const uint ProviderDefault = 0;
    private const uint DisableMaxPrivilege = 1;
    private const uint HandleFlagInherit = 1;
    private const uint UseStdHandles = 0x100;
    private const uint CreateSuspended = 0x4;
    private const uint CreateUnicodeEnvironment = 0x400;
    private const uint ExtendedStartupInfoPresent = 0x80000;
    private const uint CreateNoWindow = 0x8000000;
    private const nuint AttributeHandleList = 0x20002;
    private const int ExtendedLimitInformation = 9;
    private const uint LimitActiveProcess = 0x8;
    private const uint LimitDieOnUnhandledException = 0x400;
    private const uint LimitKillOnJobClose = 0x2000;
    private const uint WaitTimeout = 0x102;

    [LibraryImport("advapi32.dll", EntryPoint = "LogonUserW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LogonUser(
        string user, string domain, string? password, uint logonType, uint provider, out SafeAccessTokenHandle token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateRestrictedToken(
        SafeAccessTokenHandle existing, uint flags, uint disableCount, nint disable, uint deleteCount, nint delete, uint restrictCount, nint restrict, out SafeAccessTokenHandle restricted);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateJobObject(nint security, string? name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetInformationJobObject(SafeFileHandle job, int informationClass, JobLimits* information, uint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, SecurityAttributes* security, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool InitializeProcThreadAttributeList(byte* list, uint count, uint flags, ref nuint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool UpdateProcThreadAttribute(
        byte* list, uint flags, nuint attribute, nint* value, nuint size, void* previous, nuint* returnSize);

    [LibraryImport("kernel32.dll")]
    private static unsafe partial void DeleteProcThreadAttributeList(byte* list);

    [LibraryImport("advapi32.dll", EntryPoint = "CreateProcessAsUserW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CreateProcessAsUser(
        SafeAccessTokenHandle token,
        string application,
        char* commandLine,
        void* processSecurity,
        void* threadSecurity,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint flags,
        char* environment,
        string workingFolder,
        StartupInfoEx* startup,
        ProcessInformation* created);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint ResumeThread(SafeFileHandle thread);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public uint Length;
        public nint Descriptor;
        public int InheritHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public uint Size;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public uint X;
        public uint Y;
        public uint Width;
        public uint Height;
        public uint CharacterWidth;
        public uint CharacterHeight;
        public uint Fill;
        public uint Flags;
        public ushort ShowWindow;
        public ushort ReservedSize;
        public nint ReservedBytes;
        public nint Input;
        public nint Output;
        public nint Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct StartupInfoEx
    {
        public StartupInfo Info;
        public byte* Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobBasicLimits
    {
        public long ProcessTime;
        public long JobTime;
        public uint LimitFlags;
        public nuint MinimumWorkingSet;
        public nuint MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public JobBasicLimits Basic;
        public ulong ReadOperations;
        public ulong WriteOperations;
        public ulong OtherOperations;
        public ulong ReadBytes;
        public ulong WriteBytes;
        public ulong OtherBytes;
        public nuint ProcessMemory;
        public nuint JobMemory;
        public nuint PeakProcessMemory;
        public nuint PeakJobMemory;
    }
}
