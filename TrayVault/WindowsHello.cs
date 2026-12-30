using System.Runtime.InteropServices;
using Windows.Security.Credentials;
using Windows.Security.Cryptography;

namespace TrayVault;

/// <summary>Why Windows Hello didn't unlock (or turn on).</summary>
public enum HelloProblem { Canceled, NotAvailable, Reset, Locked, Failed }

public sealed class HelloException(HelloProblem problem, string message) : Exception(message)
{
    public HelloProblem Problem { get; } = problem;
}

/// <summary>
/// Windows Hello (fingerprint, face or Windows Hello PIN) via KeyCredentialManager.
///
/// Windows Hello keeps an RSA key for TrayVault inside the TPM / Hello container. It never leaves the PC,
/// and Windows only lets it sign after you verify with your fingerprint, face or Hello PIN.
/// RSA PKCS#1 v1.5 signatures are deterministic, so signing the same random challenge always gives the
/// same bytes. That signature is turned into the AES key that wraps the vault key (see Vault).
/// </summary>
static class WindowsHello
{
    const string KeyName = "TrayVault";

    public static async Task<bool> IsAvailableAsync()
    {
        try { return await KeyCredentialManager.IsSupportedAsync(); }
        catch { return false; }
    }

    /// <summary>Creates (or replaces) TrayVault's Hello key and signs the challenge with it.</summary>
    public static async Task<byte[]> CreateAndSignAsync(byte[] challenge)
    {
        if (!await IsAvailableAsync())
            throw new HelloException(HelloProblem.NotAvailable,
                "Windows Hello isn't set up on this PC. Set up a fingerprint, face or PIN in Windows Settings → Accounts → Sign-in options first.");
        using var focus = FocusPrompt();
        var created = await KeyCredentialManager.RequestCreateAsync(KeyName, KeyCredentialCreationOption.ReplaceExisting);
        Check(created.Status);
        return await SignAsync(created.Credential, challenge);
    }

    /// <summary>Signs the challenge with the existing Hello key (Windows asks for your fingerprint, face or PIN).</summary>
    public static async Task<byte[]> SignAsync(byte[] challenge)
    {
        using var focus = FocusPrompt();
        var opened = await KeyCredentialManager.OpenAsync(KeyName);
        Check(opened.Status);
        return await SignAsync(opened.Credential, challenge);
    }

    public static void Delete()
    {
        try { _ = KeyCredentialManager.DeleteAsync(KeyName); } catch { /* already gone */ }
    }

    static async Task<byte[]> SignAsync(KeyCredential credential, byte[] challenge)
    {
        var signed = await credential.RequestSignAsync(CryptographicBuffer.CreateFromByteArray(challenge));
        Check(signed.Status);
        CryptographicBuffer.CopyToByteArray(signed.Result, out byte[] signature);
        return signature;
    }

    static void Check(KeyCredentialStatus status)
    {
        switch (status)
        {
            case KeyCredentialStatus.Success: return;
            case KeyCredentialStatus.UserCanceled:
            case KeyCredentialStatus.UserPrefersPassword:
                throw new HelloException(HelloProblem.Canceled, "Windows Hello was cancelled.");
            case KeyCredentialStatus.NotFound:
                throw new HelloException(HelloProblem.Reset, "TrayVault's Windows Hello key is gone (Windows Hello was reset).");
            case KeyCredentialStatus.SecurityDeviceLocked:
                throw new HelloException(HelloProblem.Locked, "Windows Hello is locked after too many tries.");
            default:
                throw new HelloException(HelloProblem.Failed, $"Windows Hello didn't work ({status}).");
        }
    }

    // ---------------------------------------------------------------------
    // The Hello prompt of a desktop app can open behind other windows.
    // While a request is pending, bring the "Windows Security" prompt to the front.
    // ---------------------------------------------------------------------

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    sealed class StopOnDispose(CancellationTokenSource cts) : IDisposable
    {
        public void Dispose() { cts.Cancel(); cts.Dispose(); }
    }

    static IDisposable FocusPrompt()
    {
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 100 && !token.IsCancellationRequested; i++)   // up to ~10 seconds
            {
                IntPtr prompt = FindWindow("Credential Dialog Xaml Host", null);
                if (prompt != IntPtr.Zero)
                {
                    if (GetForegroundWindow() == prompt) return;
                    SetForegroundWindow(prompt);
                }
                try { await Task.Delay(100, token); } catch (OperationCanceledException) { return; }
            }
        });
        return new StopOnDispose(cts);
    }
}
