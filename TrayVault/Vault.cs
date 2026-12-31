using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TrayVault;

public sealed class Entry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Category { get; set; } = Categories.Default;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public bool Favorite { get; set; }
    /// <summary>Optional PIN (kept hidden like the password).</summary>
    public string Pin { get; set; } = "";
    /// <summary>Optional free-text details.</summary>
    public string Notes { get; set; } = "";
    public DateTime Updated { get; set; } = DateTime.UtcNow;
}

public static class Categories
{
    public const string Default = "Other";

    public static readonly string[] Presets =
        ["Remote Desktop", "Email", "Files & Documents", "Websites", "Banking", "Work", "Personal", "Other"];

    /// <summary>Preset categories plus any custom ones already used, presets first.</summary>
    public static List<string> All(IEnumerable<Entry> entries)
    {
        var list = new List<string>(Presets);
        foreach (var c in entries.Select(e => e.Category).Where(c => !string.IsNullOrWhiteSpace(c))
                                 .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase))
            if (!list.Contains(c, StringComparer.CurrentCultureIgnoreCase)) list.Add(c);
        return list;
    }

    /// <summary>Sort key: presets in their listed order, then custom categories alphabetically.</summary>
    public static int Order(string category)
    {
        int i = Array.FindIndex(Presets, p => string.Equals(p, category, StringComparison.CurrentCultureIgnoreCase));
        return i >= 0 ? i : Presets.Length;
    }

    public static IEnumerable<Entry> Sorted(IEnumerable<Entry> entries) =>
        entries.OrderBy(e => Order(e.Category))
               .ThenBy(e => e.Category, StringComparer.CurrentCultureIgnoreCase)
               .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase);
}

sealed class VaultData
{
    public int Version { get; set; } = 1;
    public List<Entry> Entries { get; set; } = new();
}

/// <summary>
/// Encrypted password store.
///
/// File layout (two layers):
///   outer = DPAPI(CurrentUser)( inner )          -> file only opens under this Windows account on this PC
///   inner = "TVLT1" | salt[16] | iterations[4] | nonce[12] | tag[16] | ciphertext
///   key   = PBKDF2-SHA256(master password, salt, iterations) -> AES-256-GCM, header used as associated data
/// </summary>
public sealed class Vault
{
    static readonly byte[] Magic = "TVLT1"u8.ToArray();
    static readonly byte[] DpapiEntropy = "TrayVault.v1.dpapi"u8.ToArray();
    const int DefaultIterations = 600_000;
    const int HeaderLength = 5 + 16 + 4;

    byte[]? _key;
    byte[]? _salt;
    int _iterations = DefaultIterations;

    public string FilePath { get; }
    public List<Entry> Entries { get; private set; } = new();
    public bool IsUnlocked => _key != null;
    public bool Exists => File.Exists(FilePath);

    public Vault(string filePath) => FilePath = filePath;

    public void Create(string masterPassword)
    {
        if (Exists) throw new InvalidOperationException("A vault already exists at " + FilePath);
        SetNewKey(masterPassword);
        Entries = new();
        Save();
    }

    /// <summary>Returns false on a wrong master password. Throws if the file is unreadable/corrupt.</summary>
    public bool TryUnlock(string masterPassword)
    {
        var file = ReadFile();
        byte[] key = Derive(masterPassword, file.Salt, file.Iterations);
        if (TryOpen(file, key)) return true;
        CryptographicOperations.ZeroMemory(key);
        return false;
    }

    sealed record VaultFile(byte[] Header, byte[] Salt, int Iterations, byte[] Nonce, byte[] Tag, byte[] Cipher);

    VaultFile ReadFile()
    {
        byte[] blob;
        try
        {
            blob = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), DpapiEntropy, DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException)
        {
            throw new InvalidDataException(
                "This vault file can't be opened under this Windows account / PC, or it is damaged.\n" + FilePath);
        }

        return ParseInner(blob);
    }

    static VaultFile ParseInner(byte[] blob)
    {
        if (blob.Length < HeaderLength + 12 + 16 || !blob.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("The vault file is damaged or is not a TrayVault file.");

        int p = Magic.Length;
        byte[] salt = blob[p..(p + 16)]; p += 16;
        int iterations = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(p, 4)); p += 4;
        byte[] header = blob[..HeaderLength];
        byte[] nonce = blob[p..(p + 12)]; p += 12;
        byte[] tag = blob[p..(p + 16)]; p += 16;
        return new VaultFile(header, salt, iterations, nonce, tag, blob[p..]);
    }

    /// <summary>Decrypts with the given key; on success the vault is unlocked and keeps the key.</summary>
    static bool TryDecrypt(VaultFile file, byte[] key, out byte[] plain)
    {
        plain = new byte[file.Cipher.Length];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(file.Nonce, file.Cipher, file.Tag, plain, file.Header);
            return true;
        }
        catch (AuthenticationTagMismatchException)
        {
            return false;
        }
    }

    bool TryOpen(VaultFile file, byte[] key)
    {
        if (!TryDecrypt(file, key, out byte[] plain)) return false;

        try
        {
            Entries = JsonSerializer.Deserialize<VaultData>(plain)?.Entries ?? new();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }

        _key = key;
        _salt = file.Salt;
        _iterations = file.Iterations;
        return true;
    }

    // =====================================================================
    // Windows Hello
    //
    //   vault.hello = DPAPI(CurrentUser)( "TVHL1" | vaultSalt[16] | challenge[32] | nonce[12] | tag[16] | AES-GCM(vault key) )
    //   wrapping key = HKDF-SHA256( Windows Hello signature of challenge )
    //
    // The signature can only be produced by the Hello key in this PC's TPM, after a fingerprint / face / PIN check,
    // so copying vault.dat + vault.hello to another machine (or reading them as an admin) doesn't open them.
    // vaultSalt ties the file to the current master password; it goes stale when the master password changes.
    // =====================================================================

    static readonly byte[] HelloMagic = "TVHL1"u8.ToArray();
    static readonly byte[] HelloEntropy = "TrayVault.v1.hello"u8.ToArray();
    const int HelloHeaderLength = 5 + 16 + 32;

    /// <summary>Signs a challenge with the Hello key. create = make a new key first. Replaceable for tests.</summary>
    internal Func<byte[], bool, Task<byte[]>> HelloSigner { get; set; } =
        (challenge, create) => create ? WindowsHello.CreateAndSignAsync(challenge) : WindowsHello.SignAsync(challenge);

    /// <summary>Deletes the Hello key. Replaceable for tests (so they never touch the real key).</summary>
    internal Action HelloDeleter { get; set; } = WindowsHello.Delete;

    public string HelloPath => Path.ChangeExtension(FilePath, ".hello");
    public bool HelloEnabled => File.Exists(HelloPath);

    /// <summary>Creates a Hello key (Windows asks for your fingerprint, face or PIN) and stores the vault key wrapped by it.</summary>
    public async Task EnableHelloAsync()
    {
        EnsureUnlocked();
        byte[] key = (byte[])_key!.Clone();    // the vault may lock while Windows Hello waits
        byte[] salt = (byte[])_salt!.Clone();
        try
        {
            byte[] challenge = RandomNumberGenerator.GetBytes(32);
            byte[] signature = await HelloSigner(challenge, true);
            byte[] header = [.. HelloMagic, .. salt, .. challenge];
            byte[] wrap = HelloKey(signature, challenge);
            byte[] nonce = RandomNumberGenerator.GetBytes(12), tag = new byte[16], cipher = new byte[key.Length];
            try
            {
                using var aes = new AesGcm(wrap, 16);
                aes.Encrypt(nonce, key, cipher, tag, header);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(wrap);
                CryptographicOperations.ZeroMemory(signature);
            }
            byte[] outer = ProtectedData.Protect([.. header, .. nonce, .. tag, .. cipher], HelloEntropy, DataProtectionScope.CurrentUser);
            string tmp = HelloPath + ".tmp";
            File.WriteAllBytes(tmp, outer);
            File.Move(tmp, HelloPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Unlocks with Windows Hello. Throws HelloException; HelloProblem.Reset means Hello unlock can't work any more
    /// (Hello was reset or the master password changed) and has been turned off.
    /// </summary>
    public async Task UnlockWithHelloAsync()
    {
        byte[] blob;
        try
        {
            blob = ProtectedData.Unprotect(File.ReadAllBytes(HelloPath), HelloEntropy, DataProtectionScope.CurrentUser);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException)
        {
            DisableHello();
            throw new HelloException(HelloProblem.Reset, "The Windows Hello unlock file couldn't be read.");
        }
        if (blob.Length != HelloHeaderLength + 12 + 16 + 32 || !blob.AsSpan(0, HelloMagic.Length).SequenceEqual(HelloMagic))
        {
            DisableHello();
            throw new HelloException(HelloProblem.Reset, "The Windows Hello unlock file is damaged.");
        }

        var file = ReadFile();
        byte[] salt = blob[5..21], challenge = blob[21..HelloHeaderLength];
        if (!salt.AsSpan().SequenceEqual(file.Salt))
        {
            DisableHello();
            throw new HelloException(HelloProblem.Reset, "Your master password changed since Windows Hello was turned on.");
        }

        byte[] signature;
        try { signature = await HelloSigner(challenge, false); }
        catch (HelloException ex) when (ex.Problem == HelloProblem.Reset) { DisableHello(); throw; }

        byte[] wrap = HelloKey(signature, challenge);
        byte[] key = new byte[32];
        int p = HelloHeaderLength;
        try
        {
            using var aes = new AesGcm(wrap, 16);
            aes.Decrypt(blob.AsSpan(p, 12), blob.AsSpan(p + 28), blob.AsSpan(p + 12, 16), key, blob.AsSpan(0, HelloHeaderLength));
        }
        catch (AuthenticationTagMismatchException)
        {
            DisableHello();
            throw new HelloException(HelloProblem.Reset, "TrayVault's Windows Hello key changed.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrap);
            CryptographicOperations.ZeroMemory(signature);
            CryptographicOperations.ZeroMemory(blob);
        }

        if (!TryOpen(file, key))
        {
            CryptographicOperations.ZeroMemory(key);
            DisableHello();
            throw new HelloException(HelloProblem.Reset, "The Windows Hello unlock data no longer matches your vault.");
        }
    }

    /// <summary>Turns Windows Hello unlock off: deletes the wrapped key and TrayVault's Hello key.</summary>
    public void DisableHello()
    {
        try { if (File.Exists(HelloPath)) File.Delete(HelloPath); } catch (IOException) { }
        HelloDeleter();
    }

    static byte[] HelloKey(byte[] signature, byte[] challenge) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, signature, 32, challenge, "TrayVault.hello.v1"u8.ToArray());

    /// <summary>Checks a master password against the file without touching the current state.</summary>
    public bool VerifyMaster(string masterPassword)
    {
        var probe = new Vault(FilePath);
        bool ok = probe.TryUnlock(masterPassword);
        probe.Lock();
        return ok;
    }

    public void ChangeMaster(string newMasterPassword)
    {
        EnsureUnlocked();
        SetNewKey(newMasterPassword);
        Save();
    }

    public void Save()
    {
        byte[] outer = ProtectedData.Protect(BuildInner(), DpapiEntropy, DataProtectionScope.CurrentUser);
        WriteVaultFile(outer);
    }

    void WriteVaultFile(byte[] outer)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, outer);
        if (File.Exists(FilePath))
            File.Replace(tmp, FilePath, FilePath + ".bak"); // keeps the previous version as a backup
        else
            File.Move(tmp, FilePath);
    }

    /// <summary>The master-password layer: header | nonce | tag | AES-GCM(entries).</summary>
    byte[] BuildInner()
    {
        EnsureUnlocked();

        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(new VaultData { Entries = Entries });
        byte[] header = new byte[HeaderLength];
        Magic.CopyTo(header, 0);
        _salt!.CopyTo(header, Magic.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(Magic.Length + 16), _iterations);

        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] tag = new byte[16];
        byte[] cipher = new byte[plain.Length];
        try
        {
            using var aes = new AesGcm(_key!, 16);
            aes.Encrypt(nonce, plain, cipher, tag, header);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }

        return [.. header, .. nonce, .. tag, .. cipher];
    }

    // =====================================================================
    // Backups
    //
    //   backup = "TVBK1" | inner        (no DPAPI layer, so it opens on any PC)
    //
    // The inner layer is the same AES-256-GCM / PBKDF2 (600k) encryption as the vault, so a backup is
    // protected by the master password it was made with. Without that password the file is useless.
    // =====================================================================

    static readonly byte[] BackupMagic = "TVBK1"u8.ToArray();
    public const string BackupExtension = ".tvbackup";

    /// <summary>Writes an encrypted backup into the folder, checks it reads back, and returns its path.</summary>
    public string WriteBackup(string folder)
    {
        byte[] data = [.. BackupMagic, .. BuildInner()];
        Directory.CreateDirectory(folder);
        string name = $"TrayVault-backup-{DateTime.Now:yyyy-MM-dd-HHmm}";
        string path = Path.Combine(folder, name + BackupExtension);
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{name}-{i}{BackupExtension}");
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path);

        // Read it back and decrypt with the current key, so a bad USB stick is noticed now and not on restore day.
        var check = ParseInner(ReadBackupBytes(path));
        if (!TryDecrypt(check, _key!, out byte[] plain))
            throw new IOException("The backup was written but couldn't be read back. Try another drive or folder.");
        CryptographicOperations.ZeroMemory(plain);
        return path;
    }

    static byte[] ReadBackupBytes(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        if (data.Length < BackupMagic.Length || !data.AsSpan(0, BackupMagic.Length).SequenceEqual(BackupMagic))
            throw new InvalidDataException("That file isn't a TrayVault backup.");
        return data[BackupMagic.Length..];
    }

    /// <summary>An opened backup: its entries plus the encrypted data (to adopt it as a new vault).</summary>
    public sealed record Backup(List<Entry> Entries, byte[] Inner);

    /// <summary>Opens a backup with the master password it was made with. Null = wrong password.</summary>
    public static Backup? OpenBackup(string path, string password)
    {
        byte[] inner = ReadBackupBytes(path);
        var file = ParseInner(inner);
        byte[] key = Derive(password, file.Salt, file.Iterations);
        try
        {
            if (!TryDecrypt(file, key, out byte[] plain)) return null;
            try { return new Backup(JsonSerializer.Deserialize<VaultData>(plain)?.Entries ?? new(), inner); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>Replaces the entries with the backup's (master password unchanged). Keeps vault.before-restore.dat.</summary>
    public void RestoreEntries(Backup backup)
    {
        EnsureUnlocked();
        File.Copy(FilePath, Path.ChangeExtension(FilePath, ".before-restore.dat"), overwrite: true);
        Entries = backup.Entries;
        Save();
    }

    /// <summary>First run on a new PC: the backup becomes the vault, with the backup's master password.</summary>
    public bool CreateFromBackup(Backup backup, string password)
    {
        if (Exists) throw new InvalidOperationException("A vault already exists at " + FilePath);
        WriteVaultFile(ProtectedData.Protect(backup.Inner, DpapiEntropy, DataProtectionScope.CurrentUser));
        return TryUnlock(password);
    }

    public void Lock()
    {
        if (_key != null) CryptographicOperations.ZeroMemory(_key);
        _key = null;
        foreach (var e in Entries) e.Password = "";
        Entries = new();
    }

    void SetNewKey(string masterPassword)
    {
        if (_key != null) CryptographicOperations.ZeroMemory(_key);
        _salt = RandomNumberGenerator.GetBytes(16);
        _iterations = DefaultIterations;
        _key = Derive(masterPassword, _salt, _iterations);
    }

    void EnsureUnlocked()
    {
        if (_key == null || _salt == null) throw new InvalidOperationException("The vault is locked.");
    }

    static byte[] Derive(string password, byte[] salt, int iterations)
    {
        byte[] pw = Encoding.UTF8.GetBytes(password);
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(pw, salt, iterations, HashAlgorithmName.SHA256, 32);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pw);
        }
    }
}

public static class PasswordGenerator
{
    const string Chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#$%^&*-_=+?";

    public static string Generate(int length = 20)
    {
        var sb = new StringBuilder(length);
        for (int i = 0; i < length; i++) sb.Append(Chars[RandomNumberGenerator.GetInt32(Chars.Length)]);
        return sb.ToString();
    }
}
