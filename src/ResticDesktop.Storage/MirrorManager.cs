using System.Diagnostics;
using System.Text.Json;
using ResticDesktop.Core.Models;

namespace ResticDesktop.Storage;

public record MirrorOwnershipMarker(
    string Product,
    string InstallationId,
    string JobId,
    string RepositoryId,
    DateTime CreatedAtUtc
);

public record MirrorPublicationJournal(
    string CommittedGenerationId,
    string SnapshotId,
    int ExpectedFileCount,
    DateTime CommittedAtUtc
);

public record MirrorLatestState(
    string GenerationId,
    string SnapshotId,
    DateTime PromotedAtUtc
);

public class MirrorManager
{
    private readonly string _mirrorRoot;
    private readonly string _installationId;

    public MirrorManager(string mirrorRoot, string installationId)
    {
        _mirrorRoot = mirrorRoot;
        _installationId = installationId;
        if (!Directory.Exists(_mirrorRoot))
        {
            Directory.CreateDirectory(_mirrorRoot);
        }
    }

    public string GetJobMirrorDirectory(string jobId)
    {
        return Path.Combine(_mirrorRoot, jobId);
    }

    public static MirrorLatestState? TryReadCommittedState(string? mirrorRoot, string jobId)
    {
        if (string.IsNullOrWhiteSpace(mirrorRoot) || string.IsNullOrWhiteSpace(jobId))
            return null;

        try
        {
            if (!TryResolveSafeJobDirectory(mirrorRoot, jobId, out var jobDir, out _, out _))
                return null;

            var statePath = Path.Combine(jobDir, "latest_state.json");
            if (File.Exists(statePath))
            {
                var state = JsonSerializer.Deserialize<MirrorLatestState>(File.ReadAllText(statePath));
                if (state != null && !string.IsNullOrWhiteSpace(state.SnapshotId))
                {
                    return state;
                }
            }

            var journalPath = Path.Combine(jobDir, "publication.json");
            if (File.Exists(journalPath))
            {
                var journal = JsonSerializer.Deserialize<MirrorPublicationJournal>(File.ReadAllText(journalPath));
                if (journal != null && !string.IsNullOrWhiteSpace(journal.SnapshotId))
                {
                    return new MirrorLatestState(journal.CommittedGenerationId, journal.SnapshotId, journal.CommittedAtUtc);
                }
            }
        }
        catch { }

        return null;
    }

    public static bool ValidatePublishedLatestPath(
        string? mirrorRoot,
        string jobId,
        out string validatedLatestPath,
        out MirrorLatestState? committedState,
        out bool isUnsafeLink,
        out string reason)
    {
        validatedLatestPath = string.Empty;
        committedState = null;
        isUnsafeLink = false;
        reason = string.Empty;

        if (string.IsNullOrWhiteSpace(mirrorRoot))
        {
            reason = "Folder copy is not configured for this task.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(jobId) ||
            jobId.Contains("..", StringComparison.Ordinal) ||
            jobId.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }) >= 0)
        {
            isUnsafeLink = true;
            reason = "Task identifier is not valid for a mirror directory.";
            return false;
        }

        if (!TryResolveSafeJobDirectory(mirrorRoot, jobId, out var jobDir, out isUnsafeLink, out reason))
        {
            return false;
        }

        var markerPath = Path.Combine(jobDir, "ownership.json");
        if (!File.Exists(markerPath))
        {
            reason = "No published folder copy exists yet for this task.";
            return false;
        }

        try
        {
            var marker = JsonSerializer.Deserialize<MirrorOwnershipMarker>(File.ReadAllText(markerPath));
            if (marker == null ||
                !string.Equals(marker.Product, "ResticDesktop", StringComparison.Ordinal) ||
                !string.Equals(marker.JobId, jobId, StringComparison.Ordinal))
            {
                isUnsafeLink = true;
                reason = "Mirror folder ownership marker does not match this task.";
                return false;
            }
        }
        catch
        {
            isUnsafeLink = true;
            reason = "Mirror folder ownership marker is unreadable.";
            return false;
        }

        committedState = TryReadCommittedState(mirrorRoot, jobId);
        if (committedState == null || string.IsNullOrWhiteSpace(committedState.SnapshotId))
        {
            reason = "No committed folder copy publication metadata was found.";
            return false;
        }

        var latestDir = Path.GetFullPath(Path.Combine(jobDir, "Latest"));
        var normalizedJobDir = jobDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!latestDir.StartsWith(normalizedJobDir, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(latestDir), "Latest", StringComparison.OrdinalIgnoreCase))
        {
            isUnsafeLink = true;
            reason = "Published folder copy path failed boundary validation.";
            return false;
        }

        if (!Directory.Exists(latestDir))
        {
            reason = "The published Latest folder copy is missing on disk.";
            return false;
        }

        try
        {
            var latestInfo = new DirectoryInfo(latestDir);
            if (latestInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                isUnsafeLink = true;
                reason = "The Latest folder copy is a reparse point or symbolic link and cannot be opened safely.";
                return false;
            }
        }
        catch (Exception ex)
        {
            isUnsafeLink = true;
            reason = $"Could not verify mirror directory attributes: {ex.Message}";
            return false;
        }

        validatedLatestPath = latestDir;
        return true;
    }

    private static bool TryResolveSafeJobDirectory(
        string mirrorRoot,
        string jobId,
        out string jobDir,
        out bool isUnsafeLink,
        out string reason)
    {
        jobDir = string.Empty;
        isUnsafeLink = false;
        reason = string.Empty;

        try
        {
            var fullRoot = Path.GetFullPath(mirrorRoot.Trim());
            if (!Directory.Exists(fullRoot))
            {
                reason = "Configured mirror folder is unavailable.";
                return false;
            }

            if (new DirectoryInfo(fullRoot).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                isUnsafeLink = true;
                reason = "Mirror root directory is a symbolic link or reparse point.";
                return false;
            }

            var candidate = Path.GetFullPath(Path.Combine(fullRoot, jobId));
            var normalizedRoot = fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                isUnsafeLink = true;
                reason = "Mirror task path escapes the configured mirror root.";
                return false;
            }

            if (!Directory.Exists(candidate))
            {
                reason = "No published folder copy exists yet for this task.";
                return false;
            }

            if (new DirectoryInfo(candidate).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                isUnsafeLink = true;
                reason = "Mirror task directory is a symbolic link or reparse point.";
                return false;
            }

            jobDir = candidate;
            return true;
        }
        catch (Exception ex)
        {
            isUnsafeLink = true;
            reason = $"Invalid mirror path: {ex.Message}";
            return false;
        }
    }

    public void EnsureOwnershipMarker(string jobId, string repoId)
    {
        var jobDir = GetJobMirrorDirectory(jobId);
        Directory.CreateDirectory(jobDir);

        var markerPath = Path.Combine(jobDir, "ownership.json");
        if (!File.Exists(markerPath))
        {
            var marker = new MirrorOwnershipMarker(
                Product: "ResticDesktop",
                InstallationId: _installationId,
                JobId: jobId,
                RepositoryId: repoId,
                CreatedAtUtc: DateTime.UtcNow
            );
            File.WriteAllText(markerPath, JsonSerializer.Serialize(marker, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    public bool VerifyOwnership(string jobId)
    {
        var jobDir = GetJobMirrorDirectory(jobId);
        var markerPath = Path.Combine(jobDir, "ownership.json");
        if (!File.Exists(markerPath)) return false;

        try
        {
            var json = File.ReadAllText(markerPath);
            var marker = JsonSerializer.Deserialize<MirrorOwnershipMarker>(json);
            return marker != null && marker.InstallationId == _installationId && marker.JobId == jobId;
        }
        catch
        {
            return false;
        }
    }

    public string CreateStagingDirectory(string jobId, string generationId)
    {
        if (!VerifyOwnership(jobId))
        {
            throw new InvalidOperationException($"Invalid ownership marker for mirror job directory '{jobId}'. Operation cancelled.");
        }

        var stagingDir = Path.Combine(GetJobMirrorDirectory(jobId), "generations", generationId);
        Directory.CreateDirectory(stagingDir);
        return stagingDir;
    }

    public void CommitPublication(string jobId, string generationId, string snapshotId)
    {
        var jobDir = GetJobMirrorDirectory(jobId);
        var stagingDir = Path.Combine(jobDir, "generations", generationId);

        if (!Directory.Exists(stagingDir))
        {
            throw new DirectoryNotFoundException($"Generation staging directory '{generationId}' was not found.");
        }

        // Hitung kelengkapan berkas pada staging
        int fileCount = CountFilesRecursive(stagingDir);

        // 1. Pembaruan pointer Latest yang aman dari crash (Crash-Safe Promotion per RD-004)
        var latestDir = Path.Combine(jobDir, "Latest");
        var stagingTarget = latestDir + ".staging_" + Guid.NewGuid().ToString("N")[..8];

        try
        {
            if (Directory.Exists(stagingTarget))
            {
                Directory.Delete(stagingTarget, recursive: true);
            }

            // Salin ke staging target perantara
            Directory.CreateDirectory(stagingTarget);
            CopyDirectoryRecursive(stagingDir, stagingTarget);

            // Verifikasi kelengkapan berkas pada target perantara sebelum dipromosikan
            int stagedCount = CountFilesRecursive(stagingTarget);
            if (stagedCount != fileCount)
            {
                throw new IOException($"Mirror intermediate file count mismatch (Expected: {fileCount}, Staged: {stagedCount}).");
            }

            // Ganti pointer Latest secara aman
            var backupOld = latestDir + ".old_" + Guid.NewGuid().ToString("N")[..8];
            if (Directory.Exists(latestDir))
            {
                try
                {
                    Directory.Move(latestDir, backupOld);
                }
                catch
                {
                    // Fallback bila Directory.Move terhalang handle
                    Directory.Delete(latestDir, recursive: true);
                }
            }

            Directory.Move(stagingTarget, latestDir);

            // 2. Tulis State & Journal Publikasi secara Atomik HANYA SETELAH Latest berhasil dipromosikan (ADR-005, R2-07)
            var state = new MirrorLatestState(generationId, snapshotId, DateTime.UtcNow);
            var statePath = Path.Combine(jobDir, "latest_state.json");
            File.WriteAllText(statePath, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));

            var journal = new MirrorPublicationJournal(generationId, snapshotId, fileCount, DateTime.UtcNow);
            var journalPath = Path.Combine(jobDir, "publication.json");
            var tempJournal = journalPath + ".tmp";

            File.WriteAllText(tempJournal, JsonSerializer.Serialize(journal, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tempJournal, journalPath, overwrite: true);

            // Hapus backup lama bila berhasil
            if (Directory.Exists(backupOld))
            {
                TryDeleteObsoleteMirror(backupOld);
            }
        }
        finally
        {
            if (Directory.Exists(stagingTarget))
            {
                TryDeleteObsoleteMirror(stagingTarget);
            }
        }

        // 3. Bersihkan generasi usang, simpan 2 generasi committed terbaru
        PruneOldGenerations(jobId, keepCount: 2);
    }

    public void ReconcileStartup(string jobId)
    {
        var jobDir = GetJobMirrorDirectory(jobId);
        if (!Directory.Exists(jobDir)) return;

        // Bersihkan sisa direktori sementara akibat crash (tidak menghapus Latest aktif)
        CleanupTempDirectories(jobDir);

        var journalPath = Path.Combine(jobDir, "publication.json");
        if (!File.Exists(journalPath)) return;

        try
        {
            var journal = JsonSerializer.Deserialize<MirrorPublicationJournal>(File.ReadAllText(journalPath));
            if (journal != null)
            {
                var committedDir = Path.Combine(jobDir, "generations", journal.CommittedGenerationId);
                var latestDir = Path.Combine(jobDir, "Latest");

                if (!Directory.Exists(committedDir)) return;

                int expectedCount = journal.ExpectedFileCount > 0 ? journal.ExpectedFileCount : CountFilesRecursive(committedDir);
                int currentLatestCount = Directory.Exists(latestDir) ? CountFilesRecursive(latestDir) : -1;
                
                var statePath = Path.Combine(jobDir, "latest_state.json");
                MirrorLatestState? latestState = null;
                if (File.Exists(statePath))
                {
                    try { latestState = JsonSerializer.Deserialize<MirrorLatestState>(File.ReadAllText(statePath)); } catch { }
                }

                // Per RD-004 & R2-07: Bila Latest hilang, generasi tidak cocok dengan committed journal, atau file count berbeda: pulihkan!
                if (!Directory.Exists(latestDir) || latestState?.GenerationId != journal.CommittedGenerationId || currentLatestCount != expectedCount)
                {
                    if (Directory.Exists(latestDir))
                    {
                        try { Directory.Delete(latestDir, recursive: true); } catch { }
                    }

                    Directory.CreateDirectory(latestDir);
                    CopyDirectoryRecursive(committedDir, latestDir);

                    var newState = new MirrorLatestState(journal.CommittedGenerationId, journal.SnapshotId, DateTime.UtcNow);
                    File.WriteAllText(statePath, JsonSerializer.Serialize(newState, new JsonSerializerOptions { WriteIndented = true }));
                }
            }
        }
        catch
        {
            // Tangguh terhadap berkas journal rusak
        }
    }

    public void CleanupTempDirectories(string jobDir)
    {
        try
        {
            if (!Directory.Exists(jobDir)) return;

            // R2-07 FIX: Win32 wildcard "Latest.*" mencocokkan "Latest" tanpa ekstensi.
            // Kita HARUS mengecualikan direktori aktif "Latest" dan hanya menghapus "Latest.staging_*" atau "Latest.old_*".
            foreach (var d in Directory.GetDirectories(jobDir, "Latest.*"))
            {
                var name = Path.GetFileName(d);
                if (string.Equals(name, "Latest", StringComparison.OrdinalIgnoreCase))
                {
                    continue; // JANGAN HAPUS LATEST AKTIF!
                }

                if (name.StartsWith("Latest.staging_", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Latest.old_", StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteObsoleteMirror(d);
                }
            }
        }
        catch { }
    }

    private static int CountFilesRecursive(string dir)
    {
        if (!Directory.Exists(dir)) return 0;
        return Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
            .Count(f => !Path.GetFileName(f).StartsWith("."));
    }

    private void PruneOldGenerations(string jobId, int keepCount)
    {
        var genRoot = Path.Combine(GetJobMirrorDirectory(jobId), "generations");
        if (!Directory.Exists(genRoot)) return;

        var dirs = Directory.GetDirectories(genRoot)
                            .Select(d => new DirectoryInfo(d))
                            .Where(d => System.Text.RegularExpressions.Regex.IsMatch(d.Name, @"^gen_\d{8}_\d{6}$"))
                            .OrderByDescending(d => d.Name, StringComparer.Ordinal)
                            .Skip(keepCount)
                            .ToList();

        foreach (var dir in dirs)
        {
            TryDeleteObsoleteMirror(dir.FullName);
        }
    }

    private static void TryDeleteObsoleteMirror(string path)
    {
        try
        {
            var files = new List<FileInfo>();
            var pending = new Stack<DirectoryInfo>();
            pending.Push(new DirectoryInfo(path));
            while (pending.TryPop(out var directory))
            {
                if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Reparse point found in obsolete mirror.");
                foreach (var entry in directory.EnumerateFileSystemInfos())
                {
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("Reparse point found in obsolete mirror.");
                    if (entry is DirectoryInfo child) pending.Push(child);
                    else if (entry is FileInfo file && file.IsReadOnly) files.Add(file);
                }
            }
            foreach (var file in files) file.IsReadOnly = false;
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Mirror cleanup failed for '{path}': {ex.Message}");
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);

        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var dest = Path.Combine(targetDir, Path.GetFileName(file));
            File.Copy(file, dest, overwrite: true);
        }

        foreach (var sub in Directory.GetDirectories(sourceDir))
        {
            var destSub = Path.Combine(targetDir, Path.GetFileName(sub));
            CopyDirectoryRecursive(sub, destSub);
        }
    }
}
