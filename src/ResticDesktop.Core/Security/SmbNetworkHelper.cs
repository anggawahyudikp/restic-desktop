using System.Runtime.InteropServices;

namespace ResticDesktop.Core.Security;

public record SmbSourceCredentials(
    string Username,
    string Password,
    string? Domain = null
);

public interface ISmbSessionConnector
{
    IDisposable Connect(string uncShareRoot, SmbSourceCredentials credentials);
    (bool Success, string Message) TestDirectoryAccess(string targetPath, SmbSourceCredentials? credentials);
}

public static class SmbNetworkHelper
{
    public static bool IsUncPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var trimmed = path.Trim();
        return trimmed.StartsWith(@"\\", StringComparison.Ordinal) &&
               !trimmed.StartsWith(@"\\?\", StringComparison.Ordinal) &&
               !trimmed.StartsWith(@"\\.\", StringComparison.Ordinal);
    }

    public static string? ExtractUncShareRoot(string? path)
    {
        if (!IsUncPath(path)) return null;
        var trimmed = path!.Trim().TrimEnd('\\', '/');
        var segments = trimmed.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2) return null;
        var server = segments[0];
        var share = segments[1];
        if (server is "." or "?" ||
            share.Equals("ADMIN$", StringComparison.OrdinalIgnoreCase) ||
            share.Equals("IPC$", StringComparison.OrdinalIgnoreCase) ||
            (share.Length == 2 && char.IsAsciiLetter(share[0]) && share[1] == '$'))
        {
            return null;
        }
        return $@"\\{server}\{share}";
    }

    public static string ResolveMappedDriveToUnc(string path, out bool wasConverted, Func<string, string?>? driveResolver = null)
    {
        wasConverted = false;
        if (string.IsNullOrWhiteSpace(path)) return path;

        var trimmed = path.Trim();
        if (trimmed.Length < 2 || !char.IsAsciiLetter(trimmed[0]) || trimmed[1] != ':')
        {
            return trimmed;
        }

        var driveRoot = $"{char.ToUpperInvariant(trimmed[0])}:";
        string? remoteRoot = driveResolver != null
            ? driveResolver(driveRoot)
            : TryGetWindowsMappedUncRoot(driveRoot);

        if (string.IsNullOrWhiteSpace(remoteRoot) || !IsUncPath(remoteRoot))
        {
            return trimmed;
        }

        var cleanRemote = remoteRoot.Trim().TrimEnd('\\', '/');
        var remainder = trimmed.Length > 2 ? trimmed[2..].TrimStart('\\', '/') : string.Empty;
        wasConverted = true;
        return string.IsNullOrEmpty(remainder) ? cleanRemote : $@"{cleanRemote}\{remainder}";
    }

    private static string? TryGetWindowsMappedUncRoot(string localDriveName)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            int length = 512;
            var buffer = new char[length];
            int result = WNetGetConnectionW(localDriveName, buffer, ref length);
            if (result == 234 && length > buffer.Length) // ERROR_MORE_DATA
            {
                buffer = new char[length];
                result = WNetGetConnectionW(localDriveName, buffer, ref length);
            }
            if (result == 0)
            {
                int nullIdx = Array.IndexOf(buffer, '\0');
                return nullIdx >= 0 ? new string(buffer, 0, nullIdx) : new string(buffer);
            }
        }
        catch { }
        return null;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern int WNetGetConnectionW(string localName, [Out] char[] remoteName, ref int length);
}

public sealed class WindowsSmbSessionConnector : ISmbSessionConnector
{
    private const int ResourceTypeDisk = 1;
    private const int ErrorSuccess = 0;
    private const int ErrorAccessDenied = 5;
    private const int ErrorBadNetName = 67;
    private const int ErrorBadNetPath = 53;
    private const int ErrorInvalidPassword = 86;
    private const int ErrorLogonFailure = 1326;
    private const int ErrorSessionCredentialConflict = 1219;

    public IDisposable Connect(string uncShareRoot, SmbSourceCredentials credentials)
    {
        if (!OperatingSystem.IsWindows())
        {
            return NoOpDisposable.Instance;
        }

        var shareRoot = SmbNetworkHelper.ExtractUncShareRoot(uncShareRoot)
            ?? throw new ArgumentException($"Invalid network share path: {uncShareRoot}", nameof(uncShareRoot));

        var user = string.IsNullOrWhiteSpace(credentials.Domain)
            ? credentials.Username.Trim()
            : $@"{credentials.Domain.Trim()}\{credentials.Username.Trim()}";

        var netResource = new NetResource
        {
            Scope = 0,
            ResourceType = ResourceTypeDisk,
            DisplayType = 0,
            Usage = 0,
            LocalName = null,
            RemoteName = shareRoot,
            Comment = null,
            Provider = null
        };

        int code = WNetAddConnection2W(ref netResource, credentials.Password, user, 0);
        if (code == ErrorSuccess)
        {
            return new ActiveSmbConnection(shareRoot);
        }

        // If Windows reports credential conflict, retry once after closing any stale idle session on this exact share.
        if (code == ErrorSessionCredentialConflict)
        {
            WNetCancelConnection2W(shareRoot, 0, false);
            code = WNetAddConnection2W(ref netResource, credentials.Password, user, 0);
            if (code == ErrorSuccess)
            {
                return new ActiveSmbConnection(shareRoot);
            }
        }

        throw new InvalidOperationException(DescribeWin32NetworkError(code, shareRoot));
    }

    public (bool Success, string Message) TestDirectoryAccess(string targetPath, SmbSourceCredentials? credentials)
    {
        IDisposable? session = null;
        try
        {
            if (credentials != null && !string.IsNullOrWhiteSpace(credentials.Username))
            {
                var shareRoot = SmbNetworkHelper.ExtractUncShareRoot(targetPath);
                if (string.IsNullOrWhiteSpace(shareRoot))
                {
                    return (false, "Use a valid network folder path such as \\\\nas\\share\\folder.");
                }
                session = Connect(shareRoot, credentials);
            }

            if (!Directory.Exists(targetPath))
            {
                return (false, "Folder not found. Check the path and network connection.");
            }

            // Probe actual read permission by enumerating at most one entry.
            _ = Directory.EnumerateFileSystemEntries(targetPath).Take(1).ToList();
            return (true, "Folder is reachable.");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "Access denied. Check username, password, and share permissions.");
        }
        catch (InvalidOperationException ex)
        {
            return (false, ex.Message);
        }
        catch (IOException ex)
        {
            return (false, $"Cannot read folder: {ex.Message}");
        }
        catch (Exception ex)
        {
            return (false, $"Connection test failed: {ex.Message}");
        }
        finally
        {
            session?.Dispose();
        }
    }

    public static string DescribeWin32NetworkError(int errorCode, string shareRoot) => errorCode switch
    {
        ErrorAccessDenied or ErrorInvalidPassword or ErrorLogonFailure =>
            "Access denied. Check username and password.",
        ErrorBadNetPath or ErrorBadNetName =>
            $"Network path not found: {shareRoot}",
        ErrorSessionCredentialConflict =>
            "Another active connection to this server uses different credentials.",
        _ => $"Could not connect to {shareRoot} (Windows error {errorCode})."
    };

    private sealed class ActiveSmbConnection : IDisposable
    {
        private readonly string _remoteName;
        private int _disposed;

        public ActiveSmbConnection(string remoteName) => _remoteName = remoteName;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                try { WNetCancelConnection2W(_remoteName, 0, false); } catch { }
            }
        }
    }

    private sealed class NoOpDisposable : IDisposable
    {
        public static readonly NoOpDisposable Instance = new();
        public void Dispose() { }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetResource
    {
        public int Scope;
        public int ResourceType;
        public int DisplayType;
        public int Usage;
        public string? LocalName;
        public string? RemoteName;
        public string? Comment;
        public string? Provider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern int WNetAddConnection2W(ref NetResource netResource, string? password, string? username, int flags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern int WNetCancelConnection2W(string name, int flags, bool force);
}
