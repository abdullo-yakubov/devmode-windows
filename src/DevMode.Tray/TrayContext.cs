using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using DevMode.Application;
using WinFormsApp = System.Windows.Forms.Application;

namespace DevMode.Tray;

/// <summary>
/// Значок в трее. Сам ничего не меняет в системе — только отправляет команды агенту
/// через именованный канал (как systemctl отправляет команды systemd).
///
/// Цвет значка — давление на память: зелёный (свободно больше 30%), жёлтый (15–30%), красный (меньше 15%).
/// </summary>
internal sealed partial class TrayContext : ApplicationContext
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PipeTimeout = TimeSpan.FromMilliseconds(800);

    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = (int)PollInterval.TotalMilliseconds };
    private readonly SettingsStore _settings;
    private readonly JsonStatsStore _stats;
    private readonly JsonMemoryHistoryStore _memoryHistory;
    private readonly string _reports;
    private readonly HotkeyWindow _hotkey;
    private AgentResponse? _last;
    private Icon? _currentIcon;

    public TrayContext()
    {
        var state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DevMode");
        _settings = new SettingsStore(Path.Combine(state, "settings.json"));
        _stats = new JsonStatsStore(Path.Combine(state, "stats.json"), TimeProvider.System);
        _memoryHistory = new JsonMemoryHistoryStore(Path.Combine(state, "memory-history.json"), TimeProvider.System);
        _reports = Path.Combine(state, "reports");

        _icon = new NotifyIcon { Visible = true, Text = "DevMode", ContextMenuStrip = _menu };
        _icon.DoubleClick += async (_, _) => await ToggleHotkeyProfileAsync().ConfigureAwait(true);
        SetIcon(Color.Gray);

        _hotkey = new HotkeyWindow(async () => await ToggleHotkeyProfileAsync().ConfigureAwait(true));
        RegisterHotkey();

        _timer.Tick += async (_, _) => await RefreshAsync().ConfigureAwait(true);
        _timer.Start();
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _last = await AgentPipe.SendAsync(new AgentRequest("status"), PipeTimeout).ConfigureAwait(true);
        BuildMenu();

        if (_last is null)
        {
            SetIcon(Color.Gray);
            _icon.Text = "DevMode: агент не запущен";
            return;
        }

        var free = 100 - _last.MemoryUsedPercent;
        SetIcon(free < 15 ? Color.Firebrick : free < 30 ? Color.Goldenrod : Color.SeaGreen);
        var mode = _last.ActiveProfile is null ? "обычный режим" : $"режим {_last.ActiveProfile}{(_last.ActiveIsAuto ? " (авто)" : string.Empty)}";
        var temp = _last.TemperatureCelsius is { } t ? $", {t:F0} °C" : string.Empty;
        _icon.Text = Truncate($"DevMode: {mode}\nПамять {_last.MemoryUsedPercent:F0}%{temp}\nСегодня освобождено до {_last.FreedTodayMegabytes:F0} МБ");

        foreach (var note in _last.Notifications)
        {
            _icon.ShowBalloonTip(8000, "DevMode", note, ToolTipIcon.Info);
        }
    }

    private void BuildMenu()
    {
        _menu.Items.Clear();
        if (_last is null)
        {
            _menu.Items.Add("Агент не запущен", null, (_, _) => StartAgent());
            _menu.Items.Add(new ToolStripSeparator());
        }
        else
        {
            foreach (var profile in _last.Profiles)
            {
                var item = new ToolStripMenuItem($"Режим «{profile}»") { Checked = string.Equals(profile, _last.ActiveProfile, StringComparison.Ordinal) };
                item.Click += async (_, _) => await SendAsync(new AgentRequest("on", profile)).ConfigureAwait(true);
                item.Enabled = _last.ActiveProfile is null;
                _menu.Items.Add(item);
            }

            var off = new ToolStripMenuItem("Выключить режим") { Enabled = _last.ActiveProfile is not null };
            off.Click += async (_, _) => await SendAsync(new AgentRequest("off")).ConfigureAwait(true);
            _menu.Items.Add(off);
            _menu.Items.Add(new ToolStripSeparator());
        }

        var settings = _settings.Load();
        var settingsError = _settings.LastLoadError;
        if (settingsError is not null)
        {
            _menu.Items.Add(new ToolStripMenuItem($"Ошибка настроек: {settingsError}") { Enabled = false });
            _menu.Items.Add(new ToolStripSeparator());
        }

        var reminders = new ToolStripMenuItem("Напоминания");
        reminders.DropDownItems.Add(Toggle("О нехватке памяти", settings.NotifyLowMemory, s => s.NotifyLowMemory = !s.NotifyLowMemory, settingsError is null));
        reminders.DropDownItems.Add(Toggle("О перегреве", settings.NotifyOverheat, s => s.NotifyOverheat = !s.NotifyOverheat, settingsError is null));
        reminders.DropDownItems.Add(Toggle($"О перерыве (каждые {settings.BreakAfterMinutes} мин)", settings.NotifyBreak, s => s.NotifyBreak = !s.NotifyBreak, settingsError is null));
        reminders.DropDownItems.Add(Toggle("Об авто-режиме", settings.NotifyAutoMode, s => s.NotifyAutoMode = !s.NotifyAutoMode, settingsError is null));
        reminders.DropDownItems.Add(Toggle("О режиме от батареи", settings.NotifyBattery, s => s.NotifyBattery = !s.NotifyBattery, settingsError is null));
        _menu.Items.Add(reminders);
        _menu.Items.Add(Toggle("Авто-режим (открыл VS Code — включился)", settings.AutoModeEnabled,
            s => s.AutoModeEnabled = !s.AutoModeEnabled, settingsError is null));
        _menu.Items.Add(Toggle("Режим от батареи (отключил зарядку — фон урезан)", settings.BatteryModeEnabled,
            s => s.BatteryModeEnabled = !s.BatteryModeEnabled, settingsError is null));
        _menu.Items.Add(Toggle("Профили под проект (FAIZA → база и Docker)", settings.ProjectProfilesEnabled,
            s => s.ProjectProfilesEnabled = !s.ProjectProfilesEnabled, settingsError is null));
        var telegramReady = TelegramTokenFormat.IsValid(settings.ResolveTelegramToken()) && settings.TelegramChatId is not null;
        _menu.Items.Add(Toggle(telegramReady ? "Telegram-бот: отчёт за день" : "Telegram-бот (сначала токен, см. README)", settings.TelegramEnabled,
            s => s.TelegramEnabled = !s.TelegramEnabled, settingsError is null && (telegramReady || settings.TelegramEnabled)));
        _menu.Items.Add($"Горячая клавиша: {settings.Hotkey}").Enabled = false;
        _menu.Items.Add("Отчёт за сегодня", null, (_, _) => ShowReport());
        _menu.Items.Add("График памяти за неделю", null, (_, _) => ShowWeek());
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Выход", null, (_, _) => ExitThread());
    }

    private ToolStripMenuItem Toggle(string text, bool value, Action<DevModeSettings> flip, bool enabled = true)
    {
        var item = new ToolStripMenuItem(text) { Checked = value, Enabled = enabled };
        item.Click += (_, _) =>
        {
            var s = _settings.Load();
            flip(s);
            _settings.Save(s);
            BuildMenu();
        };
        return item;
    }

    private async Task SendAsync(AgentRequest request)
    {
        var response = await AgentPipe.SendAsync(request, TimeSpan.FromSeconds(30)).ConfigureAwait(true);
        _icon.ShowBalloonTip(5000, "DevMode", response?.Message ?? "Агент не отвечает. Запусти его из меню.", response?.Ok == false ? ToolTipIcon.Warning : ToolTipIcon.Info);
        await RefreshAsync().ConfigureAwait(true);
    }

    private async Task ToggleHotkeyProfileAsync()
    {
        var profile = _settings.Load().HotkeyProfile;
        await SendAsync(_last?.ActiveProfile is null ? new AgentRequest("on", profile) : new AgentRequest("off")).ConfigureAwait(true);
    }

    private void RegisterHotkey()
    {
        var text = _settings.Load().Hotkey;
        if (!HotkeyParser.TryParse(text, out var hotkey) || !_hotkey.Register(hotkey))
        {
            _icon.ShowBalloonTip(5000, "DevMode", $"Горячая клавиша {text} занята другой программой. Поменяй: devmode settings hotkey Ctrl+Alt+M", ToolTipIcon.Warning);
        }
    }

    private void ShowReport()
    {
        var report = ReportBuilder.Daily(_stats.Load(), DateOnly.FromDateTime(DateTime.Now), TimeZoneInfo.Local);
        MessageBox.Show(report.Replace("# ", string.Empty, StringComparison.Ordinal).Replace("| ", " ", StringComparison.Ordinal),
            "DevMode: отчёт за сегодня", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>Сохраняет график за неделю в SVG и открывает его в браузере по умолчанию.</summary>
    private void ShowWeek()
    {
        var week = WeeklyMemoryReport.Build(_memoryHistory.Load(), DateOnly.FromDateTime(DateTime.Now), TimeZoneInfo.Local);
        Directory.CreateDirectory(_reports);
        var path = Path.Combine(_reports, $"memory-week-{DateTime.Now:yyyy-MM-dd}.svg");
        File.WriteAllText(path, WeeklyMemoryReport.Svg(week));
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
    }

    private static void StartAgent()
    {
        var agent = Path.Combine(AppContext.BaseDirectory, "DevMode.Agent.exe");
        if (File.Exists(agent))
        {
            Process.Start(new ProcessStartInfo(agent) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
        }
        else
        {
            MessageBox.Show($"Не найден {agent}. Установи DevMode скриптом scripts\\install.ps1.", "DevMode");
        }
    }

    /// <summary>Значок рисуется в коде: кружок нужного цвета, без файлов ресурсов.</summary>
    private void SetIcon(Color color)
    {
        using var bitmap = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(color);
            g.FillEllipse(brush, 1, 1, 14, 14);
        }

        var handle = bitmap.GetHicon();
        var icon = (Icon)Icon.FromHandle(handle).Clone();
        _ = DestroyIcon(handle);
        _icon.Icon = icon;
        _currentIcon?.Dispose();
        _currentIcon = icon;
    }

    private static string Truncate(string text) => text.Length <= 127 ? text : text[..127]; // предел подсказки NotifyIcon

    protected override void ExitThreadCore()
    {
        _timer.Stop();
        _icon.Visible = false;
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _icon.Dispose();
            _menu.Dispose();
            _hotkey.Dispose();
            _currentIcon?.Dispose();
        }

        base.Dispose(disposing);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr handle);
}

/// <summary>Невидимое окно для глобальной горячей клавиши (RegisterHotKey).</summary>
internal sealed partial class HotkeyWindow : NativeWindow, IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int Id = 0xDE70;
    private readonly Func<Task> _onPressed;
    private bool _registered;

    public HotkeyWindow(Func<Task> onPressed)
    {
        _onPressed = onPressed;
        CreateHandle(new CreateParams());
    }

    public bool Register(Hotkey hotkey)
    {
        const uint noRepeat = 0x4000;
        _registered = RegisterHotKey(Handle, Id, hotkey.Modifiers | noRepeat, hotkey.Key);
        return _registered;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey && m.WParam == Id)
        {
            _ = _onPressed();
        }

        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_registered)
        {
            _ = UnregisterHotKey(Handle, Id);
        }

        DestroyHandle();
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(IntPtr window, int id);
}
