using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TrayVault;

/// <summary>Invisible window that receives a global hotkey.</summary>
sealed class HotkeyWindow : NativeWindow, IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_NOREPEAT = 0x4000;
    const int WM_HOTKEY = 0x0312;
    bool _registered;

    public event Action? Pressed;

    public HotkeyWindow() => CreateHandle(new CreateParams());

    public bool Register(uint modifiers, Keys key)
    {
        _registered = RegisterHotKey(Handle, 1, modifiers | MOD_NOREPEAT, (uint)key);
        return _registered;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY) { Pressed?.Invoke(); return; }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_registered) UnregisterHotKey(Handle, 1);
        DestroyHandle();
    }
}

/// <summary>
/// Copies text so that Windows clipboard history (Win+V) and cloud clipboard sync skip it,
/// and wipes it again after a timeout if it's still on the clipboard.
/// </summary>
static class SecureClipboard
{
    static System.Windows.Forms.Timer? _timer;
    static string? _copied;

    public static void Copy(string text, int clearAfterSeconds)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, text);
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
        data.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]));   // DWORD 0
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]));      // DWORD 0
        Clipboard.SetDataObject(data, false, 10, 100);

        _copied = text;
        _timer ??= CreateTimer();
        _timer.Stop();
        _timer.Interval = clearAfterSeconds * 1000;
        _timer.Start();
    }

    public static void ClearNow()
    {
        _timer?.Stop();
        if (_copied == null) return;
        try
        {
            if (Clipboard.ContainsText() && Clipboard.GetText() == _copied) Clipboard.Clear();
        }
        catch { /* clipboard busy - nothing more we can do */ }
        _copied = null;
    }

    static System.Windows.Forms.Timer CreateTimer()
    {
        var t = new System.Windows.Forms.Timer();
        t.Tick += (_, _) => ClearNow();
        return t;
    }
}

static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "TrayVault";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(ValueName, false);
    }
}

/// <summary>Small non-secret preferences (backup folder, last backup time) in HKCU\Software\TrayVault.</summary>
static class AppSettings
{
    const string Key = @"Software\TrayVault";

    public static string? Get(string name)
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue(name) as string; }
        catch { return null; }
    }

    public static void Set(string name, string value)
    {
        try { using var k = Registry.CurrentUser.CreateSubKey(Key); k.SetValue(name, value); }
        catch { /* not important enough to fail a backup */ }
    }
}

/// <summary>Where backups can go: USB drives and other local disks, never cloud-synced folders.</summary>
static class BackupPlaces
{
    public const string FolderName = "TrayVault Backups";

    /// <summary>Suggested folders, labelled for chips. USB drives first.</summary>
    public static List<(string Label, string Folder)> Suggestions()
    {
        var list = new List<(string, string)>();
        string system = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); } catch { drives = []; }
        foreach (var d in drives.OrderBy(d => d.DriveType == DriveType.Removable ? 0 : 1))
        {
            try
            {
                if (!d.IsReady || string.Equals(d.Name, system, StringComparison.OrdinalIgnoreCase)) continue;
                string letter = d.Name.TrimEnd('\\');
                string label = d.DriveType switch
                {
                    DriveType.Removable => $"USB drive ({letter})",
                    DriveType.Fixed => $"{(string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Disk" : d.VolumeLabel)} ({letter})",
                    _ => "",
                };
                if (label.Length > 0) list.Add((label, Path.Combine(d.Name, FolderName)));
            }
            catch { /* drive vanished */ }
        }
        string docs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), FolderName);
        if (CloudName(docs) == null) list.Add(("Documents (this disk)", docs));
        else list.Add(($"This PC ({system.TrimEnd('\\')})", Path.Combine(system, FolderName)));   // Documents syncs to the cloud
        return list;
    }

    /// <summary>Name of the cloud service that syncs this folder, or null if it looks local.</summary>
    public static string? CloudName(string path)
    {
        string full;
        try { full = Path.GetFullPath(path).TrimEnd('\\') + "\\"; } catch { return null; }
        foreach (var env in new[] { "OneDrive", "OneDriveCommercial", "OneDriveConsumer" })
        {
            string? root = Environment.GetEnvironmentVariable(env);
            if (!string.IsNullOrEmpty(root) && full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return "OneDrive";
        }
        foreach (var (marker, name) in new[] { (@"\OneDrive", "OneDrive"), (@"\Dropbox\", "Dropbox"), (@"\Google Drive\", "Google Drive"),
                                                (@"\My Drive\", "Google Drive"), (@"\iCloudDrive\", "iCloud"), (@"\iCloud Drive\", "iCloud"), (@"\Box\", "Box") })
            if (full.Contains(marker, StringComparison.OrdinalIgnoreCase)) return name;
        return null;
    }

    public static bool SameDisk(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>Backups found in the given folders, newest first.</summary>
    public static List<FileInfo> Find(IEnumerable<string> folders)
    {
        var found = new List<FileInfo>();
        foreach (var f in folders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (Directory.Exists(f))
                    found.AddRange(new DirectoryInfo(f).GetFiles("*" + Vault.BackupExtension));
            }
            catch { /* unreadable folder */ }
        }
        return found.OrderByDescending(f => f.LastWriteTime).Take(8).ToList();
    }
}
