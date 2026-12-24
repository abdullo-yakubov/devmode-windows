namespace DevMode.Tray;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Один экземпляр трея на пользователя.
        using var mutex = new Mutex(initiallyOwned: true, @"Local\DevMode.Tray", out var created);
        if (!created)
        {
            return;
        }

        ApplicationConfiguration.Initialize();
        using var context = new TrayContext();
        System.Windows.Forms.Application.Run(context);
    }
}
