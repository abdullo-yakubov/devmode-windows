using System.Runtime.Versioning;
using DevMode.Application;

namespace DevMode.Infrastructure.Windows;

/// <summary>Сборка зависимостей в одном месте (Composition Root) — без DI-контейнера, его здесь не нужно.</summary>
[SupportedOSPlatform("windows")]
public sealed class DevModeHost
{
    public DevModeHost(string? profilesDirectory = null)
    {
        StateDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DevMode");
        ProfilesDirectory = profilesDirectory ?? Path.Combine(AppContext.BaseDirectory, "profiles");

        Processes = new WindowsProcessSource();
        Metrics = new WindowsSystemMetrics();
        Profiles = new JsonProfileStore(ProfilesDirectory);
        Journal = new FileJournalStore(Path.Combine(StateDirectory, "journal.json"));
        Modes = new ModeService(
            Processes,
            new WindowsProcessController(),
            new WindowsPowerManager(StateDirectory),
            Journal,
            TimeProvider.System);
    }

    public string StateDirectory { get; }

    public string ProfilesDirectory { get; }

    public IProcessSource Processes { get; }

    public ISystemMetrics Metrics { get; }

    public IProfileStore Profiles { get; }

    public IJournalStore Journal { get; }

    public ModeService Modes { get; }
}
