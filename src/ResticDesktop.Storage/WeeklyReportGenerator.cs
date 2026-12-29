using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Models;

namespace ResticDesktop.Storage;

public record WeeklyReportSummary(
    string ReportId,
    DateTime PeriodStartUtc,
    DateTime PeriodEndUtc,
    string DisplayTimezone,
    int ExpectedOccurrences,
    int SuccessfulOccurrences,
    int PartialOccurrences,
    int FailedOccurrences,
    int MissedOccurrences,
    int ManualRunsCount,
    List<WeeklyReportJobEntry> JobEntries,
    int PendingOrActiveOccurrences = 0,
    int CancelledOrInterruptedOccurrences = 0,
    int UnknownOccurrences = 0,
    string RepositorySizeSummary = "Not observed yet",
    string RepositoryNetDelta = "Baseline unavailable",
    string DurationScopeLabel = "Successful BACKUP phase only (queue wait excluded)"
);

public record WeeklyReportJobEntry(
    string JobId,
    string DisplayName,
    int ScheduledOccurrences,
    int SuccessCount,
    int PartialCount,
    int FailedCount,
    int MissedCount,
    int ManualCount,
    string LastSnapshotId,
    DateTime? LastSnapshotTimeUtc
);

public class WeeklyReportGenerator
{
    private readonly IMetadataStore _store;
    private readonly string _reportsDirectory;

    public WeeklyReportGenerator(IMetadataStore store, string reportsDirectory)
    {
        _store = store;
        _reportsDirectory = reportsDirectory;
        if (!Directory.Exists(_reportsDirectory))
        {
            Directory.CreateDirectory(_reportsDirectory);
        }
    }

    public Func<DateTime> UtcNowProvider { get; set; } = () => DateTime.UtcNow;

    public async Task<(string txtPath, string jsonPath, string sha256)> GenerateReportAsync(
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        string timezoneId = "Asia/Jakarta",
        CancellationToken ct = default)
    {
        var aggregator = new AnalyticsAggregator(_store)
        {
            UtcNowProvider = UtcNowProvider
        };

        var analyticsBundle = await aggregator.ComputeAsync(
            new AnalyticsQueryOptions(
                PeriodStartUtc: periodStartUtc,
                PeriodEndUtc: periodEndUtc,
                DisplayTimezoneId: timezoneId
            ), ct);

        var reportId = $"rep_{periodStartUtc:yyyyMMdd}_{periodEndUtc:yyyyMMdd}";
        var jobEntries = (analyticsBundle.JobPeriodEntries ?? new List<JobPeriodReportEntry>())
            .Select(e => new WeeklyReportJobEntry(
                JobId: e.JobId,
                DisplayName: e.DisplayName,
                ScheduledOccurrences: e.ScheduledOccurrences,
                SuccessCount: e.SuccessCount,
                PartialCount: e.PartialCount,
                FailedCount: e.FailedCount,
                MissedCount: e.MissedCount,
                ManualCount: e.ManualCount,
                LastSnapshotId: e.LastSnapshotId,
                LastSnapshotTimeUtc: e.LastSnapshotTimeUtc
            ))
            .ToList();

        int totalExpected = analyticsBundle.ExpectedOccurrences;
        int totalSuccess = analyticsBundle.SuccessCount;
        int totalPartial = analyticsBundle.PartialCount;
        int totalFailed = analyticsBundle.FailedCount;
        int totalMissed = analyticsBundle.MissedCount;
        int totalManual = analyticsBundle.ManualRunsCount;

        var summary = new WeeklyReportSummary(
            ReportId: reportId,
            PeriodStartUtc: periodStartUtc,
            PeriodEndUtc: periodEndUtc,
            DisplayTimezone: timezoneId,
            ExpectedOccurrences: totalExpected,
            SuccessfulOccurrences: totalSuccess,
            PartialOccurrences: totalPartial,
            FailedOccurrences: totalFailed,
            MissedOccurrences: totalMissed,
            ManualRunsCount: totalManual,
            JobEntries: jobEntries,
            PendingOrActiveOccurrences: analyticsBundle.PendingOrActiveCount,
            CancelledOrInterruptedOccurrences: analyticsBundle.CancelledOrInterruptedCount,
            UnknownOccurrences: analyticsBundle.UnknownCount,
            RepositorySizeSummary: analyticsBundle.FormattedRepositorySize,
            RepositoryNetDelta: analyticsBundle.NetDeltaFormatted,
            DurationScopeLabel: analyticsBundle.DurationScopeLabel
        );

        // 1. Tulis JSON
        var jsonFileName = $"report_weekly_{periodStartUtc:yyyyMMdd}_{periodEndUtc:yyyyMMdd}.json";
        var jsonPath = Path.Combine(_reportsDirectory, jsonFileName);
        var jsonContent = JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(jsonPath, jsonContent, Encoding.UTF8, ct);

        // 2. Tulis Notepad-Scannable TXT per PRD §16 / AC-029
        var txtFileName = $"report_weekly_{periodStartUtc:yyyyMMdd}_{periodEndUtc:yyyyMMdd}.txt";
        var txtPath = Path.Combine(_reportsDirectory, txtFileName);

        var sb = new StringBuilder();
        sb.AppendLine("================================================================================");
        sb.AppendLine("RESTIC DESKTOP - WEEKLY BACKUP PERFORMANCE REPORT");
        sb.AppendLine("================================================================================");
        sb.AppendLine($"Report Period   : {periodStartUtc:yyyy-MM-dd} to {periodEndUtc:yyyy-MM-dd} (UTC)");
        sb.AppendLine($"Display Timezone: {timezoneId}");
        sb.AppendLine($"Total Scheduled : {totalExpected} occurrences (Schedule Denominator)");
        sb.AppendLine($"Outcomes        : {totalSuccess} Success, {totalPartial} Partial, {totalFailed} Failed, {totalMissed} Missed");
        sb.AppendLine($"Other States    : {analyticsBundle.PendingOrActiveCount} Pending/Active, {analyticsBundle.CancelledOrInterruptedCount} Cancelled/Interrupted, {analyticsBundle.UnknownCount} Unknown");
        sb.AppendLine($"Manual Runs     : {totalManual} runs (Outside scheduled cadence)");
        sb.AppendLine($"Repository Size : {analyticsBundle.FormattedRepositorySize} | Delta: {analyticsBundle.NetDeltaFormatted}");
        sb.AppendLine($"Duration Scope  : {analyticsBundle.DurationScopeLabel}");
        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine(string.Format("{0,-20} | {1,-10} | {2,-7} | {3,-7} | {4,-7} | {5,-20}", 
            "JOB NAME", "SCHEDULED", "SUCCESS", "PARTIAL", "FAILED", "LAST SNAPSHOT"));
        sb.AppendLine("--------------------------------------------------------------------------------");

        foreach (var entry in jobEntries)
        {
            var snapTimeStr = entry.LastSnapshotTimeUtc.HasValue 
                ? entry.LastSnapshotTimeUtc.Value.ToString("yyyy-MM-dd HH:mm") 
                : "None Yet";

            sb.AppendLine(string.Format("{0,-20} | {1,-10} | {2,-7} | {3,-7} | {4,-7} | {5,-20}",
                entry.DisplayName.Length > 20 ? entry.DisplayName[..17] + "..." : entry.DisplayName,
                entry.ScheduledOccurrences,
                entry.SuccessCount,
                entry.PartialCount,
                entry.FailedCount,
                snapTimeStr
            ));
        }

        sb.AppendLine("================================================================================");
        sb.AppendLine($"Automatically generated by Restic Desktop at {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        await File.WriteAllTextAsync(txtPath, sb.ToString(), Encoding.UTF8, ct);

        // 3. Hitung SHA256 dari berkas TXT
        using var sha = SHA256.Create();
        var txtBytes = await File.ReadAllBytesAsync(txtPath, ct);
        var hash = Convert.ToHexStringLower(sha.ComputeHash(txtBytes));

        return (txtPath, jsonPath, hash);
    }
}
