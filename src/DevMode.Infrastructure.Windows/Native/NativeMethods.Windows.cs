using System.Runtime.InteropServices;

namespace DevMode.Infrastructure.Windows.Native;

/// <summary>Перечисление окон (для профилей под проект) и состояние питания (для режима от батареи).</summary>
internal static partial class NativeMethods
{
    // --- Окна верхнего уровня ---

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool EnumWindows(delegate* unmanaged<IntPtr, IntPtr, int> callback, IntPtr parameter);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsWindowVisible(IntPtr window);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")]
    internal static unsafe partial int GetWindowText(IntPtr window, char* buffer, int maxCount);

    // --- Питание ---

    /// <summary>SYSTEM_POWER_STATUS.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SystemPowerStatus
    {
        /// <summary>0 — от батареи, 1 — от сети, 255 — неизвестно.</summary>
        public byte AcLineStatus;

        /// <summary>Флаги батареи: 128 — батареи нет, 255 — неизвестно.</summary>
        public byte BatteryFlag;

        /// <summary>Заряд 0–100 или 255, если неизвестно.</summary>
        public byte BatteryLifePercent;

        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetSystemPowerStatus(out SystemPowerStatus status);
}
