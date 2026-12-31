using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ResticDesktop.Core.Models;

namespace ResticDesktop.Storage;

public class RecoveryKitPackage
{
    public int Version { get; set; } = 1;
    public string SaltBase64 { get; set; } = string.Empty;
    public string NonceBase64 { get; set; } = string.Empty;
    public string TagBase64 { get; set; } = string.Empty;
    public string CiphertextBase64 { get; set; } = string.Empty;
}

public class RecoveryKitData
{
    public string InstallationId { get; set; } = string.Empty;
    public DateTime ExportedAtUtc { get; set; }
    public Dictionary<string, string> RepositoriesAndPassphrases { get; set; } = new();
    public Dictionary<string, string> ProviderSecrets { get; set; } = new();
    public List<RepositoryConfig> Repositories { get; set; } = new();
    public List<JobConfig>? Jobs { get; set; }
    public List<JobRevision>? JobRevisions { get; set; }
    public Dictionary<string, string>? SourceSecrets { get; set; }
}

public static class RecoveryKitManager
{
    private const int KeySize = 32; // 256 bits
    private const int NonceSize = 12; // 96 bits for AES-GCM
    private const int TagSize = 16; // 128 bits auth tag
    private const int SaltSize = 16; // 128 bits
    private const int Iterations = 600_000; // PBKDF2 iterations per ADR-003

    public static string ExportRecoveryKitJson(RecoveryKitData data, string exportPassword)
    {
        if (string.IsNullOrEmpty(exportPassword))
            throw new ArgumentException("Export password cannot be empty", nameof(exportPassword));

        var plainJson = JsonSerializer.Serialize(data);
        var plainBytes = Encoding.UTF8.GetBytes(plainJson);

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var ciphertext = new byte[plainBytes.Length];

        var key = Rfc2898DeriveBytes.Pbkdf2(exportPassword, salt, Iterations, HashAlgorithmName.SHA256, KeySize);

        using var aesGcm = new AesGcm(key, TagSize);
        aesGcm.Encrypt(nonce, plainBytes, ciphertext, tag);

        var package = new RecoveryKitPackage
        {
            Version = 1,
            SaltBase64 = Convert.ToBase64String(salt),
            NonceBase64 = Convert.ToBase64String(nonce),
            TagBase64 = Convert.ToBase64String(tag),
            CiphertextBase64 = Convert.ToBase64String(ciphertext)
        };

        return JsonSerializer.Serialize(package, new JsonSerializerOptions { WriteIndented = true });
    }

    public static RecoveryKitData ImportRecoveryKitJson(string recoveryKitJson, string exportPassword)
    {
        if (string.IsNullOrEmpty(exportPassword))
            throw new ArgumentException("Password cannot be empty", nameof(exportPassword));

        var package = JsonSerializer.Deserialize<RecoveryKitPackage>(recoveryKitJson)
                      ?? throw new FormatException("Invalid Recovery Kit package format.");

        var salt = Convert.FromBase64String(package.SaltBase64);
        var nonce = Convert.FromBase64String(package.NonceBase64);
        var tag = Convert.FromBase64String(package.TagBase64);
        var ciphertext = Convert.FromBase64String(package.CiphertextBase64);

        var key = Rfc2898DeriveBytes.Pbkdf2(exportPassword, salt, Iterations, HashAlgorithmName.SHA256, KeySize);

        var decryptedBytes = new byte[ciphertext.Length];
        using var aesGcm = new AesGcm(key, TagSize);

        // Throws CryptographicException if password or auth tag is wrong!
        aesGcm.Decrypt(nonce, ciphertext, tag, decryptedBytes);

        var plainJson = Encoding.UTF8.GetString(decryptedBytes);
        return JsonSerializer.Deserialize<RecoveryKitData>(plainJson)
               ?? throw new FormatException("Decrypted Recovery Kit payload is corrupted.");
    }
}
