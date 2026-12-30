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

        if (blob.Length < HeaderLength + 12 + 16 || !blob.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("The vault file is damaged or is not a TrayVault file.");

        int p = Magic.Length;
        byte[] salt = blob[p..(p + 16)]; p += 16;
        int iterations = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(p, 4)); p += 4;
        byte[] header = blob[..HeaderLength];
        byte[] nonce = blob[p..(p + 12)]; p += 12;
        byte[] tag = blob[p..(p + 16)]; p += 16;
        byte[] cipher = blob[p..];

        byte[] key = Derive(masterPassword, salt, iterations);
        byte[] plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, cipher, tag, plain, header);
        }
        catch (AuthenticationTagMismatchException)
        {
            CryptographicOperations.ZeroMemory(key);
            return false;
        }

        try
        {
            Entries = JsonSerializer.Deserialize<VaultData>(plain)?.Entries ?? new();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }

        _key = key;
        _salt = salt;
        _iterations = iterations;
        return true;
    }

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

        byte[] inner = [.. header, .. nonce, .. tag, .. cipher];
        byte[] outer = ProtectedData.Protect(inner, DpapiEntropy, DataProtectionScope.CurrentUser);

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, outer);
        if (File.Exists(FilePath))
            File.Replace(tmp, FilePath, FilePath + ".bak"); // keeps the previous version as a backup
        else
            File.Move(tmp, FilePath);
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
