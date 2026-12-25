using System.Runtime.InteropServices;

namespace RecursiveAI.OneEcma.Profile;

/// <summary>
/// The instructions one thread has executed in user code, from the processor's counter through Linux <c>perf_event_open</c>. Where that
/// is not to be had (another system, or <c>kernel.perf_event_paranoid</c> above 2), the profiler reports time alone.
/// </summary>
internal sealed partial class InstructionCounter : IDisposable
{
    private readonly int _fd;

    private InstructionCounter(int fd) => _fd = fd;

    [DllImport("libc", EntryPoint = "syscall")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern long Syscall(long number);

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern long Open(long number, byte[] attributes, int thread, int cpu, int group, long flags);

    [DllImport("libc", EntryPoint = "read")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern long ReadFile(int fd, ref long value, long count);

    [DllImport("libc", EntryPoint = "close")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int Close(int fd);

    internal static InstructionCounter? ForCurrentThread()
    {
        (long threadId, long open) = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => (186L, 298L),
            Architecture.Arm64 => (178L, 241L),
            _ => (0L, 0L),
        };
        if (!OperatingSystem.IsLinux() || open == 0)
        {
            return null;
        }

        // struct perf_event_attr: type (hardware) at 0, size at 4, config (instructions) at 8, and the bits that leave out
        // kernel and hypervisor at 40.
        var attributes = new byte[128];
        BitConverter.TryWriteBytes(attributes.AsSpan(4), attributes.Length);
        BitConverter.TryWriteBytes(attributes.AsSpan(8), 1L);
        BitConverter.TryWriteBytes(attributes.AsSpan(40), (1L << 5) | (1L << 6));
        long fd = Open(open, attributes, (int)Syscall(threadId), -1, -1, 0);
        return fd < 0 ? null : new InstructionCounter((int)fd);
    }

    internal long Read()
    {
        long value = 0;
        return ReadFile(_fd, ref value, sizeof(long)) == sizeof(long) ? value : 0;
    }

    public void Dispose() => _ = Close(_fd);
}
