using DevMode.Domain;

namespace DevMode.Application;

/// <summary>
/// Узнаёт проект по заголовкам окон редактора. VS Code пишет в заголовке
/// «файл - папка - Visual Studio Code», Visual Studio — «FAIZA - Microsoft Visual Studio».
/// </summary>
public static class ProjectDetector
{
    /// <summary>Первый проект из профиля, слово которого есть в заголовке, или null.</summary>
    public static ProjectRule? Detect(IReadOnlyList<ProjectRule> projects, IReadOnlyList<string> editorTitles)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(editorTitles);

        return projects.FirstOrDefault(project => project.Match
            .Where(word => !string.IsNullOrWhiteSpace(word))
            .Any(word => editorTitles.Any(title => title.Contains(word, StringComparison.OrdinalIgnoreCase))));
    }
}
