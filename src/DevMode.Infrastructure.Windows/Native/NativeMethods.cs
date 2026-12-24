using System.Runtime.InteropServices;

namespace DevMode.Infrastructure.Windows.Native;

/// <summary>
/// Вызовы Win32 API через LibraryImport (генерируется при компиляции, совместимо с Native AOT).
/// Каждый вызов документирован на learn.microsoft.com — ссылки в docs/WINAPI.md.
/// </summary>
internal static partial class NativeMethods
{
    // --- Процессы и потоки (kernel32) ---

    internal const uint ProcessSetInformation = 0x0200;
    internal const uint ProcessQueryLimitedInformation = 0x1000;
    internal const uint ProcessSetQuota = 0x0100;
    internal const uint ThreadSuspendResume = 0x0002;
    internal const uint Th32csSnapProcess = 0x00000002;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial IntPtr OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial IntPtr OpenThread(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint threadId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(IntPtr handle);

    /// <summary>Возвращает прежний счётчик приостановок или 0xFFFFFFFF при ошибке.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial uint SuspendThread(IntPtr thread);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial uint ResumeThread(IntPtr thread);

    /// <summary>Сбрасывает рабочий набор: страницы уходят в сжатие или файл подкачки.</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EmptyWorkingSet(IntPtr process);

    // --- EcoQoS (режим эффективности) ---

    internal const int ProcessPowerThrottling = 4; // PROCESS_INFORMATION_CLASS
    internal const uint ProcessPowerThrottlingCurrentVersion = 1;
    internal const uint ProcessPowerThrottlingExecutionSpeed = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetProcessInformation(IntPtr process, int informationClass, ref ProcessPowerThrottlingState information, uint size);

    // --- Дерево процессов (Toolhelp) ---

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal unsafe struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriClassBase;
        public uint Flags;
        public fixed char ExeFile[260];
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

    // --- Окно в фокусе (user32) ---

    [LibraryImport("user32.dll")]
    internal static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    // --- Память ---

    [StructLayout(LayoutKind.Sequential)]
    internal struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    // --- Электропитание (powrprof) ---

    /// <summary>Подгруппа «Управление питанием процессора».</summary>
    internal static readonly Guid ProcessorSettingsSubgroup = new("54533251-82be-4824-96c1-47b60b740d00");

    /// <summary>Параметр «Максимальное состояние процессора».</summary>
    internal static readonly Guid ProcessorThrottleMaximum = new("bc5038f7-23e0-4960-96da-33abaf5935ec");

    [LibraryImport("powrprof.dll")]
    internal static partial uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [LibraryImport("powrprof.dll")]
    internal static partial uint PowerSetActiveScheme(IntPtr userRootPowerKey, in Guid schemeGuid);

    [LibraryImport("powrprof.dll")]
    internal static partial uint PowerDuplicateScheme(IntPtr rootPowerKey, in Guid sourceSchemeGuid, ref IntPtr destinationSchemeGuid);

    [LibraryImport("powrprof.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint PowerWriteFriendlyName(IntPtr rootPowerKey, in Guid schemeGuid, IntPtr subGroup, IntPtr setting, byte[] buffer, uint bufferSize);

    [LibraryImport("powrprof.dll")]
    internal static partial uint PowerWriteACValueIndex(IntPtr rootPowerKey, in Guid schemeGuid, in Guid subGroup, in Guid setting, uint value);

    [LibraryImport("powrprof.dll")]
    internal static partial uint PowerWriteDCValueIndex(IntPtr rootPowerKey, in Guid schemeGuid, in Guid subGroup, in Guid setting, uint value);

    [LibraryImport("kernel32.dll")]
    internal static partial IntPtr LocalFree(IntPtr memory);
}
