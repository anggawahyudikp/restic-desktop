using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;

namespace ResticDesktop.UI.ViewModels;

public record ScheduleFrequencyOption(string Label, string Kind)
{
    public override string ToString() => Label;
}

public record RetentionChoiceOption(string Label, string Duration)
{
    public override string ToString() => Label;
}

public record WeekDayOption(string Label, int DayOfWeek)
{
    public override string ToString() => Label;
}

public record CompressionOption(string Label, string Mode)
{
    public override string ToString() => Label;
}

public static class UiFriendlyHelpers
{
    public static readonly IReadOnlyList<ScheduleFrequencyOption> ScheduleFrequencies = new List<ScheduleFrequencyOption>
    {
        new("Every Day (Recommended)", "daily"),
        new("Every Week", "weekly"),
        new("Manual Only", "paused")
    };

    public static readonly IReadOnlyList<RetentionChoiceOption> RetentionChoices = new List<RetentionChoiceOption>
    {
        new("Keep for 7 days", "7d"),
        new("Keep for 30 days (Recommended)", "30d"),
        new("Keep for 90 days", "90d"),
        new("Keep for 1 year", "365d")
    };

    public static readonly IReadOnlyList<string> ScheduleHours =
        Enumerable.Range(0, 24).Select(h => h.ToString("00")).ToList();

    public static readonly IReadOnlyList<string> ScheduleMinutes = new List<string>
    {
        "00", "15", "30", "45"
    };

    public static readonly IReadOnlyList<WeekDayOption> WeekDays = new List<WeekDayOption>
    {
        new("Monday", (int)DayOfWeek.Monday),
        new("Tuesday", (int)DayOfWeek.Tuesday),
        new("Wednesday", (int)DayOfWeek.Wednesday),
        new("Thursday", (int)DayOfWeek.Thursday),
        new("Friday", (int)DayOfWeek.Friday),
        new("Saturday", (int)DayOfWeek.Saturday),
        new("Sunday", (int)DayOfWeek.Sunday)
    };

    public static readonly IReadOnlyList<CompressionOption> CompressionModes = new List<CompressionOption>
    {
        new("Auto", "auto"),
        new("Maximum", "max"),
        new("Off", "off")
    };

    private static readonly string UiSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ResticDesktop",
        "ui_settings.json");

    public static bool LoadBoolUiSetting(string key, bool defaultValue)
    {
        try
        {
            if (File.Exists(UiSettingsPath))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(UiSettingsPath));
                if (doc.RootElement.TryGetProperty(key, out var val) &&
                    (val.ValueKind == System.Text.Json.JsonValueKind.True || val.ValueKind == System.Text.Json.JsonValueKind.False))
                {
                    return val.GetBoolean();
                }
            }
        }
        catch { }
        return defaultValue;
    }

    public static void SaveBoolUiSetting(string key, bool value)
    {
        try
        {
            var dir = Path.GetDirectoryName(UiSettingsPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var dict = new Dictionary<string, object?>();
            if (File.Exists(UiSettingsPath))
            {
                try
                {
                    var existing = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object?>>(File.ReadAllText(UiSettingsPath));
                    if (existing != null) dict = existing;
                }
                catch { }
            }
            dict[key] = value;
            File.WriteAllText(UiSettingsPath, System.Text.Json.JsonSerializer.Serialize(dict));
        }
        catch { }
    }

    public static string GenerateReadablePassphrase()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        Span<char> chars = stackalloc char[12];
        for (int i = 0; i < chars.Length; i++)
        {
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        }
        return $"Vault-{new string(chars[..4])}-{new string(chars[4..8])}-{new string(chars[8..12])}!";
    }

    public static string BuildSafeTimestampRestorePath(string? baseDirectory = null)
    {
        string rootDir = !string.IsNullOrWhiteSpace(baseDirectory)
            ? baseDirectory
            : ResolveDefaultRestoreBaseDirectory();

        string folderName = $"Restored_Backup_{DateTime.Now:yyyy-MM-dd_HHmmss}";
        return Path.Combine(rootDir, folderName);
    }

    public static string ResolveDefaultRestoreBaseDirectory()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!string.IsNullOrWhiteSpace(desktop))
        {
            return Path.Combine(desktop, "Restic_Restored");
        }
        return @"C:\Restic_Restore_Out";
    }

    public static bool OpenFolderInExplorer(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return false;
        }

        var psi = new ProcessStartInfo
        {
            FileName = "explorer.exe",
            UseShellExecute = false
        };
        psi.ArgumentList.Add(directoryPath);
        Process.Start(psi);
        return true;
    }

    public const string CommonJunkExcludePresets = "*.tmp, ~$*, Thumbs.db, desktop.ini, node_modules, .git, bin, obj";

    public static List<string> ParseLinesOrCommaList(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return new List<string>();
        return input
            .Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool CopyToClipboardSafely(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            System.Windows.Clipboard.SetText(text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string NormalizeSelectedFolderPath(string path, out bool convertedFromMappedDrive, Func<string, string?>? driveResolver = null)
        => SmbNetworkHelper.ResolveMappedDriveToUnc(path, out convertedFromMappedDrive, driveResolver);

    public static object CreateBackupJobPayload(
        string jobId,
        string displayName,
        string repositoryId,
        string sourcePath,
        string scheduleKind,
        string scheduleTime,
        string timezoneId,
        string retentionDuration,
        bool enableMirror,
        string? mirrorPath,
        bool jobEnabled,
        IEnumerable<string>? extraSourcePaths = null,
        IEnumerable<string>? excludePatterns = null,
        SmbSourceCredentials? sourceCredentials = null,
        bool clearSourceCredentials = false,
        int? dayOfWeek = null,
        bool useVss = false,
        int? limitUploadKbps = null,
        string? compressionMode = null)
    {
        var revId = $"rev_{Guid.NewGuid():N}";
        var allPaths = new List<string>();
        if (!string.IsNullOrWhiteSpace(sourcePath))
        {
            allPaths.Add(sourcePath.Trim());
        }
        if (extraSourcePaths != null)
        {
            foreach (var extra in extraSourcePaths)
            {
                if (!string.IsNullOrWhiteSpace(extra) &&
                    !allPaths.Contains(extra.Trim(), StringComparer.OrdinalIgnoreCase))
                {
                    allPaths.Add(extra.Trim());
                }
            }
        }

        var sourceRoots = new List<SourceRoot>();
        for (int i = 0; i < allPaths.Count; i++)
        {
            var p = allPaths[i];
            var alias = Path.GetFileName(p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(alias)) alias = $"Source{i + 1}";
            sourceRoots.Add(new SourceRoot(
                Id: $"src-{i + 1:00}",
                Kind: p.StartsWith(@"\\") ? "smb" : "local",
                Path: p,
                Alias: i == 0 ? "MainSource" : alias,
                CredentialRef: null
            ));
        }

        var excludes = excludePatterns?
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => e.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? new List<string>();

        bool effectiveEnabled = jobEnabled && !string.Equals(scheduleKind, "paused", StringComparison.OrdinalIgnoreCase);

        var job = new JobConfig(
            JobId: jobId,
            DisplayName: displayName,
            RepositoryId: repositoryId,
            Enabled: effectiveEnabled,
            TimeoutSeconds: 3600,
            CurrentScopeRevisionId: revId
        );

        var revision = new JobRevision(
            ScopeRevisionId: revId,
            JobId: jobId,
            SourceRoots: sourceRoots,
            Excludes: excludes,
            Schedule: new ScheduleConfig(
                Kind: scheduleKind,
                LocalTime: scheduleTime,
                TimezoneId: timezoneId,
                CatchUpMode: "once",
                DayOfWeek: string.Equals(scheduleKind, "weekly", StringComparison.OrdinalIgnoreCase) ? dayOfWeek : null,
                UseVss: useVss,
                LimitUploadKbps: limitUploadKbps is > 0 ? limitUploadKbps : null,
                CompressionMode: string.IsNullOrWhiteSpace(compressionMode) ? null : compressionMode),
            Retention: new RetentionPolicy(Enabled: true, Kind: "keep_within", Duration: retentionDuration, Ownership: "this_job"),
            Mirror: new MirrorConfig(Enabled: enableMirror, Required: false, RootPath: enableMirror ? mirrorPath : null, Mode: "generation_staging"),
            AllowEmpty: false,
            EffectiveFromUtc: DateTime.UtcNow
        );

        return new
        {
            job,
            revision,
            source_credentials = sourceCredentials,
            clear_source_credentials = clearSourceCredentials
        };
    }
}
