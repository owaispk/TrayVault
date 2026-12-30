namespace TrayVault;

static class Program
{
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
            MessageBox.Show("TrayVault is already running. Look for the shield icon in the system tray, or press Ctrl+Alt+P.",
                "TrayVault", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string? vaultPath = null;
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "--vault") vaultPath = args[i + 1];
        vaultPath ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TrayVault", "vault.dat");

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayContext(vaultPath));
    }
}
