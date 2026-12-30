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
