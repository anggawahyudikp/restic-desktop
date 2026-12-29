using System.IO;

namespace ResticDesktop.Core.Security;

public interface IPathValidator
{
    bool IsPathSafeForSource(string candidatePath, IEnumerable<string> restrictedRoots, out string rejectionReason);
    bool IsPathSafeForRestoreTarget(string targetDir, IEnumerable<string> restrictedRoots, out string rejectionReason);
    bool IsPathSafeForRepository(string repoPath, out string rejectionReason);
    string GetCanonicalPath(string path);
    bool IsReparsePoint(string path);
    bool HasReparsePointInHierarchy(string path);
}

public class PathValidator : IPathValidator
{
    private static readonly HashSet<string> SystemBlockedPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        @"C:\Windows",
        @"C:\Program Files",
        @"C:\Program Files (x86)",
        @"C:\ProgramData\Microsoft",
        @"C:\Recovery"
    };

    public string GetCanonicalPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Path cannot be empty", nameof(path));

        return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public bool IsReparsePoint(string path)
    {
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
            {
                var attr = File.GetAttributes(path);
                return (attr & FileAttributes.ReparsePoint) != 0;
            }
        }
        catch
        {
            // Ignore access errors during check
        }
        return false;
    }

    public bool HasReparsePointInHierarchy(string path)
    {
        try
        {
            var dir = new DirectoryInfo(path);
            while (dir != null)
            {
                if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }
                dir = dir.Parent;
            }
        }
        catch
        {
            // Ignore access errors during check
        }
        return false;
    }

    public bool IsPathSafeForSource(string candidatePath, IEnumerable<string> restrictedRoots, out string rejectionReason)
    {
        rejectionReason = string.Empty;

        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            rejectionReason = "Source directory path cannot be empty.";
            return false;
        }

        string canonical;
        try
        {
            canonical = GetCanonicalPath(candidatePath);
        }
        catch (Exception ex)
        {
            rejectionReason = $"Invalid directory path: {ex.Message}";
            return false;
        }

        var root = Path.GetPathRoot(canonical);
        if (canonical.StartsWith(@"\\", StringComparison.Ordinal))
        {
            // The root of a named UNC share is a valid source. Reject device paths and OS shares.
            var segments = (root ?? string.Empty).Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length != 2 || segments[0] is "." or "?" ||
                segments[1].Equals("ADMIN$", StringComparison.OrdinalIgnoreCase) ||
                segments[1].Equals("IPC$", StringComparison.OrdinalIgnoreCase) ||
                (segments[1].Length == 2 && char.IsAsciiLetter(segments[1][0]) && segments[1][1] == '$'))
            {
                rejectionReason = "SMB source must target a standard shared folder, not a device path or administrative share.";
                return false;
            }
        }
        else if (string.Equals(canonical, root, StringComparison.OrdinalIgnoreCase))
        {
            rejectionReason = "System drive root cannot be used directly as a backup source without a subfolder.";
            return false;
        }

        // Block OS directories
        foreach (var blocked in SystemBlockedPrefixes)
        {
            if (canonical.StartsWith(blocked, StringComparison.OrdinalIgnoreCase))
            {
                rejectionReason = $"Protected operating system directory ({blocked}) is not allowed as a backup source.";
                return false;
            }
        }

        // Prevent overlap with restricted app roots (repo, cache, mirror, restore)
        foreach (var restricted in restrictedRoots)
        {
            if (string.IsNullOrWhiteSpace(restricted)) continue;
            var canonicalRestricted = GetCanonicalPath(restricted);

            if (canonical.Equals(canonicalRestricted, StringComparison.OrdinalIgnoreCase))
            {
                rejectionReason = $"Source path conflicts directly with application system directory: {canonicalRestricted}";
                return false;
            }

            if (canonical.StartsWith(canonicalRestricted + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                rejectionReason = $"Source path lies inside a restricted application directory: {canonicalRestricted}";
                return false;
            }

            if (canonicalRestricted.StartsWith(canonical + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                rejectionReason = $"Source path encloses a restricted application directory: {canonicalRestricted}";
                return false;
            }
        }

        return true;
    }

    public bool IsPathSafeForRestoreTarget(string targetDir, IEnumerable<string> restrictedRoots, out string rejectionReason)
    {
        rejectionReason = string.Empty;

        if (string.IsNullOrWhiteSpace(targetDir))
        {
            rejectionReason = "Restore target path cannot be empty.";
            return false;
        }

        string canonical;
        try
        {
            canonical = GetCanonicalPath(targetDir);
        }
        catch (Exception ex)
        {
            rejectionReason = $"Invalid restore target path: {ex.Message}";
            return false;
        }

        // 1. Disallow restoring directly to a drive volume root
        var root = Path.GetPathRoot(canonical);
        if (string.Equals(canonical, root, StringComparison.OrdinalIgnoreCase))
        {
            rejectionReason = "Restoring data directly to a drive root volume is not allowed.";
            return false;
        }

        // 2. Block OS directories
        foreach (var blocked in SystemBlockedPrefixes)
        {
            if (canonical.StartsWith(blocked, StringComparison.OrdinalIgnoreCase))
            {
                rejectionReason = $"Restore target cannot be inside an operating system directory ({blocked}).";
                return false;
            }
        }

        // 3. Block reparse points / symlinks / junctions
        if (HasReparsePointInHierarchy(canonical))
        {
            rejectionReason = "Restore target or its ancestor folders contain a disallowed reparse point, junction, or symlink.";
            return false;
        }

        // 4. Two-way isolation against restricted roots
        foreach (var restricted in restrictedRoots)
        {
            if (string.IsNullOrWhiteSpace(restricted)) continue;
            var canonicalRestricted = GetCanonicalPath(restricted);

            if (canonical.Equals(canonicalRestricted, StringComparison.OrdinalIgnoreCase))
            {
                rejectionReason = $"Restore target cannot overwrite a protected directory: {canonicalRestricted}";
                return false;
            }

            if (canonical.StartsWith(canonicalRestricted + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                rejectionReason = $"Restore target cannot reside inside a protected directory: {canonicalRestricted}";
                return false;
            }

            if (canonicalRestricted.StartsWith(canonical + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                rejectionReason = $"Restore target cannot wrap a protected directory: {canonicalRestricted}";
                return false;
            }
        }

        // 5. DEC-08 Out-Of-Place policy: Target must be non-existent or empty
        try
        {
            if (Directory.Exists(canonical))
            {
                if (Directory.EnumerateFileSystemEntries(canonical).Any())
                {
                    rejectionReason = "Restore target already exists and is not empty. Out-of-place restore requires a new or empty folder (DEC-08).";
                    return false;
                }
            }
        }
        catch (Exception ex)
        {
            rejectionReason = $"Failed to verify restore target directory state: {ex.Message}";
            return false;
        }

        return true;
    }

    public bool IsPathSafeForRepository(string repoPath, out string rejectionReason)
    {
        rejectionReason = string.Empty;

        if (string.IsNullOrWhiteSpace(repoPath))
        {
            rejectionReason = "Repository path cannot be empty.";
            return false;
        }

        string canonical;
        try
        {
            canonical = GetCanonicalPath(repoPath);
        }
        catch (Exception ex)
        {
            rejectionReason = $"Invalid repository path: {ex.Message}";
            return false;
        }

        var root = Path.GetPathRoot(canonical);
        if (string.Equals(canonical, root, StringComparison.OrdinalIgnoreCase))
        {
            rejectionReason = "Creating a repository directly at the root of a drive volume is not allowed.";
            return false;
        }

        if (!string.IsNullOrEmpty(root) && !Directory.Exists(root))
        {
            rejectionReason = $"Target volume or drive '{root}' is not mounted or could not be found (R4-01/AC-008).";
            return false;
        }

        foreach (var blocked in SystemBlockedPrefixes)
        {
            if (canonical.StartsWith(blocked, StringComparison.OrdinalIgnoreCase))
            {
                rejectionReason = $"Repository path cannot reside inside an operating system directory ({blocked}).";
                return false;
            }
        }

        if (HasReparsePointInHierarchy(canonical))
        {
            rejectionReason = "Repository path or its ancestors contain a disallowed reparse point, junction, or symlink.";
            return false;
        }

        return true;
    }
}
