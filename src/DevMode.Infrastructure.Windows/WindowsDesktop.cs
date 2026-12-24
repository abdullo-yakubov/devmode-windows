using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DevMode.Application;
using DevMode.Infrastructure.Windows.Native;

namespace DevMode.Infrastructure.Windows;

/// <summary>
/// Заголовки видимых окон редакторов. EnumWindows обходит все окна верхнего уровня:
/// у VS Code все окна принадлежат одному процессу, поэтому Process.MainWindowTitle
/// показал бы только одно из них.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsEditorWindows : IWindowTitles
{
    /// <summary>Процессы редакторов, чьи окна смотрим.</summary>
    public static readonly IReadOnlySet<string> Editors = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Code", "Code - Insiders", "Cursor", "devenv", "rider64",
    };

    public IReadOnlyList<string> GetEditorTitles()
    {
        var windows = new List<(IntPtr Window, string Title)>();
        var handle = GCHandle.Alloc(windows);
        try
        {
            unsafe
            {
                NativeMethods.EnumWindows(&Collect, GCHandle.ToIntPtr(handle));
            }
        }
        finally
        {
            handle.Free();
        }

        var names = new Dictionary<uint, string?>();
        var result = new List<string>();
        foreach (var (window, title) in windows)
        {
            _ = NativeMethods.GetWindowThreadProcessId(window, out var pid);
            if (!names.TryGetValue(pid, out var name))
            {
                name = ProcessName(pid);
                names[pid] = name;
            }

            if (name is not null && Editors.Contains(name))
            {
                result.Add(title);
            }
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static unsafe int Collect(IntPtr window, IntPtr parameter)
    {
        if (!NativeMethods.IsWindowVisible(window))
        {
            return 1; // продолжить обход
        }

        const int Max = 512;
        var buffer = stackalloc char[Max];
        var length = NativeMethods.GetWindowText(window, buffer, Max);
        if (length > 0 && GCHandle.FromIntPtr(parameter).Target is List<(IntPtr, string)> list)
        {
            list.Add((window, new string(buffer, 0, length)));
        }

        return 1;
    }

    private static string? ProcessName(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (ArgumentException)
        {
            return null; // процесс уже завершился
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>Питание ноутбука через GetSystemPowerStatus.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPowerSource : IPowerSource
{
    private const byte NoBattery = 128;
    private const byte Unknown = 255;

    public PowerStatus GetStatus()
    {
        if (!NativeMethods.GetSystemPowerStatus(out var status) || status.BatteryFlag == NoBattery)
        {
            return new PowerStatus(PowerLine.Unknown, null); // настольный компьютер или ошибка
        }

        var line = status.AcLineStatus switch
        {
            0 => PowerLine.Battery,
            1 => PowerLine.Charger,
            _ => PowerLine.Unknown,
        };
        int? percent = status.BatteryLifePercent == Unknown ? null : status.BatteryLifePercent;
        return new PowerStatus(line, percent);
    }
}
