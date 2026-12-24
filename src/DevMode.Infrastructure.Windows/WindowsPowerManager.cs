using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using DevMode.Application;
using DevMode.Infrastructure.Windows.Native;

namespace DevMode.Infrastructure.Windows;

/// <summary>
/// Схема питания «DevMode» создаётся копией текущей, поэтому все твои настройки
/// (яркость, сон) сохраняются, меняется только максимальное состояние процессора.
/// Требует проверки на ноутбуке: на части систем изменение схем требует прав администратора.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPowerManager(string stateDirectory) : IPowerManager
{
    private const string FriendlyName = "DevMode";
    private readonly string _schemeIdFile = Path.Combine(stateDirectory, "power-scheme.txt");

    public Guid GetActiveScheme()
    {
        Check(NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out var pointer));
        try
        {
            return Marshal.PtrToStructure<Guid>(pointer);
        }
        finally
        {
            NativeMethods.LocalFree(pointer);
        }
    }

    public void SetActiveScheme(Guid scheme) =>
        Check(NativeMethods.PowerSetActiveScheme(IntPtr.Zero, in scheme));

    public Guid EnsureDevModeScheme(Guid baseScheme, int maxProcessorStatePercent)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxProcessorStatePercent, 5);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxProcessorStatePercent, 100);

        var scheme = LoadSavedScheme() ?? CreateScheme(baseScheme);
        var value = (uint)maxProcessorStatePercent;
        Check(NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, in scheme,
            in NativeMethods.ProcessorSettingsSubgroup, in NativeMethods.ProcessorThrottleMaximum, value));
        Check(NativeMethods.PowerWriteDCValueIndex(IntPtr.Zero, in scheme,
            in NativeMethods.ProcessorSettingsSubgroup, in NativeMethods.ProcessorThrottleMaximum, value));
        return scheme;
    }

    private Guid CreateScheme(Guid baseScheme)
    {
        var destination = IntPtr.Zero;
        Check(NativeMethods.PowerDuplicateScheme(IntPtr.Zero, in baseScheme, ref destination));
        Guid scheme;
        try
        {
            scheme = Marshal.PtrToStructure<Guid>(destination);
        }
        finally
        {
            NativeMethods.LocalFree(destination);
        }

        var name = Encoding.Unicode.GetBytes(FriendlyName + "\0");
        Check(NativeMethods.PowerWriteFriendlyName(IntPtr.Zero, in scheme, IntPtr.Zero, IntPtr.Zero, name, (uint)name.Length));

        Directory.CreateDirectory(stateDirectory);
        File.WriteAllText(_schemeIdFile, scheme.ToString());
        return scheme;
    }

    private Guid? LoadSavedScheme() =>
        File.Exists(_schemeIdFile) && Guid.TryParse(File.ReadAllText(_schemeIdFile), out var id) ? id : null;

    private static void Check(uint error)
    {
        if (error != 0)
        {
            throw new Win32Exception((int)error);
        }
    }
}
