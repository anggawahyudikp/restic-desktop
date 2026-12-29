using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace ResticDesktop.Storage;

public interface ICredentialVault
{
    string StoreSecret(string secret, string? credentialRef = null);
    string? RetrieveSecret(string credentialRef);
    void DeleteSecret(string credentialRef);
}

public class DpapiCredentialVault : ICredentialVault
{
    private readonly string _vaultDirectory;
    private readonly string _vaultFilePath;
    private readonly byte[] _entropy;
    private readonly DataProtectionScope _scope;
    private readonly string? _ownerSid;
    private readonly Action<string, string?> _aclEnforcer;
    private readonly object _lock = new();

    public DpapiCredentialVault(
        string vaultDirectory,
        string appEntropy = "ResticDesktopEntropy2026",
        DataProtectionScope scope = DataProtectionScope.LocalMachine,
        string? ownerSid = null,
        Action<string, string?>? aclEnforcer = null)
    {
        if (string.IsNullOrWhiteSpace(vaultDirectory))
            throw new ArgumentException("Vault directory cannot be empty.", nameof(vaultDirectory));

        _vaultDirectory = vaultDirectory;
        _ownerSid = ownerSid;
        _aclEnforcer = aclEnforcer ?? ((dir, sid) => ApplyStrictDirectoryAcl(dir, sid));

        if (!Directory.Exists(vaultDirectory))
        {
            Directory.CreateDirectory(vaultDirectory);
        }

        EnsureStrictAclEnforced();

        _vaultFilePath = Path.Combine(vaultDirectory, "vault.dat");
        _entropy = Encoding.UTF8.GetBytes(appEntropy);
        _scope = scope;
    }

    private static bool IsOverlyBroadSid(SecurityIdentifier sid) =>
        sid.IsWellKnown(WellKnownSidType.WorldSid) ||
        sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid) ||
        sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid) ||
        sid.IsWellKnown(WellKnownSidType.AnonymousSid);

    public static void ApplyStrictDirectoryAcl(string directoryPath, string? ownerSid = null)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            throw new ArgumentException("Directory path cannot be empty.", nameof(directoryPath));

        if (!OperatingSystem.IsWindows()) return;

        var dInfo = new DirectoryInfo(directoryPath);
        if (!dInfo.Exists) dInfo.Create();

        SecurityIdentifier? ownerIdentifier = null;
        if (!string.IsNullOrWhiteSpace(ownerSid) && !ownerSid.Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase))
        {
            ownerIdentifier = new SecurityIdentifier(ownerSid);
            if (IsOverlyBroadSid(ownerIdentifier))
            {
                throw new UnauthorizedAccessException($"Owner SID '{ownerSid}' rejected because it is overly permissive for vault ACL (fail-closed).");
            }
        }

        var dSecurity = new DirectorySecurity();
        // Disable ACL inheritance and purge inherited rules (R4-03 / R6-04 fail-closed)
        dSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        // SYSTEM: FullControl
        var sysSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        dSecurity.AddAccessRule(new FileSystemAccessRule(sysSid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));

        // Administrators: FullControl
        var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        dSecurity.AddAccessRule(new FileSystemAccessRule(adminSid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));

        // Current Process Identity: FullControl
        var currentUser = WindowsIdentity.GetCurrent().User
            ?? throw new UnauthorizedAccessException("Current process identity does not have a valid Windows SID to secure the vault directory.");

        if (!currentUser.Equals(sysSid) && !currentUser.Equals(adminSid))
        {
            dSecurity.AddAccessRule(new FileSystemAccessRule(currentUser, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }

        // OwnerSid (when valid, non-SYSTEM, specific): Modify
        if (ownerIdentifier != null &&
            !ownerIdentifier.Equals(sysSid) &&
            !ownerIdentifier.Equals(adminSid) &&
            !ownerIdentifier.Equals(currentUser))
        {
            dSecurity.AddAccessRule(new FileSystemAccessRule(ownerIdentifier, FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }

        dInfo.SetAccessControl(dSecurity);
        VerifyStrictDirectoryAcl(directoryPath, ownerSid);
    }

    public static void VerifyStrictDirectoryAcl(string directoryPath, string? ownerSid = null)
    {
        if (!OperatingSystem.IsWindows()) return;

        var dInfo = new DirectoryInfo(directoryPath);
        if (!dInfo.Exists)
            throw new DirectoryNotFoundException($"Vault directory '{directoryPath}' was not found during ACL verification.");

        var currentSecurity = dInfo.GetAccessControl();
        if (!currentSecurity.AreAccessRulesProtected)
        {
            throw new UnauthorizedAccessException($"ACL inheritance protection is not enabled on vault directory '{directoryPath}' (fail-closed).");
        }

        var sysSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var currentUser = WindowsIdentity.GetCurrent().User
            ?? throw new UnauthorizedAccessException("Current process identity does not have a valid Windows SID.");

        var allowedSids = new HashSet<SecurityIdentifier> { sysSid, adminSid, currentUser };
        if (!string.IsNullOrWhiteSpace(ownerSid) && !ownerSid.Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase))
        {
            var ownerIdentifier = new SecurityIdentifier(ownerSid);
            if (IsOverlyBroadSid(ownerIdentifier))
            {
                throw new UnauthorizedAccessException($"Owner SID '{ownerSid}' rejected because it is overly permissive (fail-closed).");
            }
            allowedSids.Add(ownerIdentifier);
        }

        var rules = currentSecurity.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.IsInherited)
            {
                throw new UnauthorizedAccessException($"Inherited ACL rules detected on '{directoryPath}' (fail-closed).");
            }

            if (rule.AccessControlType == AccessControlType.Allow)
            {
                var sid = rule.IdentityReference as SecurityIdentifier
                    ?? rule.IdentityReference.Translate(typeof(SecurityIdentifier)) as SecurityIdentifier;
                if (sid == null || !allowedSids.Contains(sid))
                {
                    throw new UnauthorizedAccessException($"Unauthorized non-owner SID '{sid?.Value ?? rule.IdentityReference.Value}' holds access on vault directory '{directoryPath}' (fail-closed).");
                }
            }
        }
    }

    private void EnsureStrictAclEnforced()
    {
        _aclEnforcer(_vaultDirectory, _ownerSid);
        VerifyStrictDirectoryAcl(_vaultDirectory, _ownerSid);
    }

    public void VerifyWritable()
    {
        lock (_lock)
        {
            EnsureStrictAclEnforced();
            _ = LoadVaultDictionary();
        }
    }

    public string StoreSecret(string secret, string? credentialRef = null)
    {
        if (string.IsNullOrEmpty(secret))
            throw new ArgumentException("Secret cannot be empty", nameof(secret));

        lock (_lock)
        {
            EnsureStrictAclEnforced();
            var dict = LoadVaultDictionary();
            var targetRef = string.IsNullOrWhiteSpace(credentialRef) ? $"cred_{Guid.NewGuid():N}" : credentialRef;
            dict[targetRef] = secret;
            SaveVaultDictionary(dict);
            return targetRef;
        }
    }

    public string? RetrieveSecret(string credentialRef)
    {
        if (string.IsNullOrWhiteSpace(credentialRef))
            return null;

        lock (_lock)
        {
            var dict = LoadVaultDictionary();
            return dict.TryGetValue(credentialRef, out var secret) ? secret : null;
        }
    }

    public void DeleteSecret(string credentialRef)
    {
        if (string.IsNullOrWhiteSpace(credentialRef))
            return;

        lock (_lock)
        {
            var dict = LoadVaultDictionary();
            if (dict.Remove(credentialRef))
            {
                SaveVaultDictionary(dict);
            }
        }
    }

    public bool WasMigratedFromCurrentUser { get; private set; }

    public bool MigrateLegacyScopeIfNeeded()
    {
        lock (_lock)
        {
            if (!File.Exists(_vaultFilePath)) return false;
            var dict = LoadVaultDictionary();
            return WasMigratedFromCurrentUser;
        }
    }

    private Dictionary<string, string> LoadVaultDictionary()
    {
        if (!File.Exists(_vaultFilePath))
            return new Dictionary<string, string>();

        var encryptedBytes = File.ReadAllBytes(_vaultFilePath);
        if (encryptedBytes.Length == 0)
            return new Dictionary<string, string>();

        byte[]? decryptedBytes = null;
        bool migratedScope = false;
        try
        {
            decryptedBytes = ProtectedData.Unprotect(encryptedBytes, _entropy, _scope);
        }
        catch (CryptographicException)
        {
            // Eksplisit migrasi scope dari CurrentUser ke LocalMachine bila vault berasal dari skema lama (R4-03)
            if (_scope == DataProtectionScope.LocalMachine)
            {
                try
                {
                    decryptedBytes = ProtectedData.Unprotect(encryptedBytes, _entropy, DataProtectionScope.CurrentUser);
                    migratedScope = true;
                }
                catch { }
            }
        }

        if (decryptedBytes == null)
        {
            throw new CryptographicException($"Failed to decrypt credential vault at '{_vaultFilePath}'. Credentials cannot be accessed by the current process identity.");
        }

        var scopeMarkerPath = _vaultFilePath + ".scope";
        bool needsScopeMigration = _scope == DataProtectionScope.LocalMachine &&
                                   (!File.Exists(scopeMarkerPath) || !File.ReadAllText(scopeMarkerPath).Trim().Equals("LocalMachine", StringComparison.OrdinalIgnoreCase));

        var json = Encoding.UTF8.GetString(decryptedBytes);
        var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();

        if (migratedScope || needsScopeMigration)
        {
            // Enkripsi ulang secara eksplisit ke scope target LocalMachine dengan proteksi ACL aktif
            SaveVaultDictionary(dict);
            WasMigratedFromCurrentUser = true;
        }

        return dict;
    }

    private void SaveVaultDictionary(Dictionary<string, string> dict)
    {
        var json = JsonSerializer.Serialize(dict);
        var plainBytes = Encoding.UTF8.GetBytes(json);
        var encryptedBytes = ProtectedData.Protect(plainBytes, _entropy, _scope);

        var tempPath = _vaultFilePath + ".tmp";
        File.WriteAllBytes(tempPath, encryptedBytes);
        File.Move(tempPath, _vaultFilePath, overwrite: true);
        File.WriteAllText(_vaultFilePath + ".scope", _scope.ToString());
    }
}
