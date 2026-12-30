namespace TrayVault;

static class Program
{
    const string ShowSignalName = @"Local\TrayVault_ShowPanel";

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--selftest")
        {
            Environment.ExitCode = SelfTest.Run(args[1]);
            return;
        }
        if (args.Length >= 2 && args[0] == "--screens")
        {
            ApplicationConfiguration.Initialize();
            SelfTest.Screens(args[1]);
            return;
        }

        using var mutex = new Mutex(true, @"Local\TrayVault_SingleInstance", out bool firstInstance);
        if (!firstInstance)
        {
            // Already running: ask the running copy to open its panel (no message box).
            try { using var signal = EventWaitHandle.OpenExisting(ShowSignalName); signal.Set(); } catch { }
            return;
        }
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);

        string? vaultPath = null;
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "--vault") vaultPath = args[i + 1];
        vaultPath ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TrayVault", "vault.dat");

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayContext(vaultPath, show));
    }
}
