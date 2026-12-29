using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ResticDesktop.UI.ViewModels;

public record GitHubReleaseInfo(
    string TagName,
    string NormalizedVersion,
    string ReleasePageUrl,
    string? InstallerDownloadUrl,
    string SummaryNotes,
    DateTime? PublishedAtUtc
);

public record UpdateCheckResult(
    bool Checked,
    bool IsUpdateAvailable,
    string StatusMessage,
    GitHubReleaseInfo? Release
);

public interface IUpdateCheckerService
{
    string CurrentVersion { get; }
    string LoadSavedRepository();
    void SaveRepository(string repoSlug);
    Task<UpdateCheckResult> CheckForUpdatesAsync(string repoSlug, CancellationToken ct = default);
}

public sealed partial class GitHubUpdateCheckerService : IUpdateCheckerService
{
    public const string DefaultRepositorySlug = "anggawahyudikp/restic-desktop";

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ResticDesktop",
        "ui_settings.json");

    private static readonly Regex RepoSlugRegex = new(
        @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly HttpClient _httpClient;

    public string CurrentVersion { get; }

    public GitHubUpdateCheckerService(HttpMessageHandler? handler = null, string? currentVersionOverride = null)
    {
        CurrentVersion = string.IsNullOrWhiteSpace(currentVersionOverride)
            ? ResolveAppVersion()
            : NormalizeVersionString(currentVersionOverride);

        _httpClient = handler != null
            ? new HttpClient(handler, disposeHandler: false)
            : new HttpClient();
        _httpClient.Timeout = TimeSpan.FromSeconds(8);
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"ResticDesktop/{CurrentVersion}");
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public static string ResolveAppVersion()
    {
        var asm = typeof(GitHubUpdateCheckerService).Assembly;
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            var plusIdx = infoVer.IndexOf('+');
            var clean = plusIdx > 0 ? infoVer[..plusIdx] : infoVer;
            return NormalizeVersionString(clean);
        }

        var v = asm.GetName().Version;
        return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "1.2.1";
    }

    public static string NormalizeVersionString(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
        var s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[1..];
        return s.Trim();
    }

    public static bool IsValidRepositorySlug(string? repoSlug)
    {
        if (string.IsNullOrWhiteSpace(repoSlug)) return false;
        var trimmed = repoSlug.Trim();
        return !trimmed.Contains("..") && RepoSlugRegex.IsMatch(trimmed);
    }

    public static bool IsNewerVersion(string currentVersion, string candidateVersion)
    {
        var (curCore, curPre) = ParseSemVer(currentVersion);
        var (candCore, candPre) = ParseSemVer(candidateVersion);
        if (curCore == null || candCore == null) return false;

        int cmp = candCore.CompareTo(curCore);
        if (cmp != 0) return cmp > 0;

        // Same numeric core: stable (no prerelease) is newer than prerelease (e.g. 1.2.0 > 1.2.0-rc10)
        if (string.IsNullOrEmpty(curPre) && string.IsNullOrEmpty(candPre)) return false;
        if (string.IsNullOrEmpty(candPre) && !string.IsNullOrEmpty(curPre)) return true;
        if (!string.IsNullOrEmpty(candPre) && string.IsNullOrEmpty(curPre)) return false;
        return string.Compare(candPre, curPre, StringComparison.OrdinalIgnoreCase) > 0;
    }

    private static (Version? Core, string PreRelease) ParseSemVer(string raw)
    {
        var clean = NormalizeVersionString(raw);
        var dashIdx = clean.IndexOf('-');
        var corePart = dashIdx >= 0 ? clean[..dashIdx] : clean;
        var prePart = dashIdx >= 0 ? clean[(dashIdx + 1)..] : string.Empty;

        var parts = corePart.Split('.');
        if (parts.Length == 2) corePart += ".0";
        if (Version.TryParse(corePart, out var parsed))
        {
            return (new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build)), prePart);
        }
        return (null, string.Empty);
    }

    public static GitHubReleaseInfo? ParseReleaseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
        var htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() ?? "" : "";
        var body = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? "" : "";
        DateTime? publishedAt = null;
        if (root.TryGetProperty("published_at", out var pubEl) &&
            DateTime.TryParse(pubEl.GetString(), out var parsedDate))
        {
            publishedAt = parsedDate.ToUniversalTime();
        }

        if (string.IsNullOrWhiteSpace(tag) || !IsTrustedGitHubUrl(htmlUrl))
        {
            return null;
        }

        string? installerUrl = null;
        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsEl.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                var dl = asset.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() ?? "" : "";
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && IsTrustedGitHubUrl(dl))
                {
                    installerUrl = dl;
                    break;
                }
            }
        }

        return new GitHubReleaseInfo(
            TagName: tag,
            NormalizedVersion: NormalizeVersionString(tag),
            ReleasePageUrl: htmlUrl,
            InstallerDownloadUrl: installerUrl,
            SummaryNotes: FormatReleaseHighlights(body),
            PublishedAtUtc: publishedAt
        );
    }

    public static bool IsTrustedGitHubUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return false;
        var host = uri.Host;
        return host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatReleaseHighlights(string? markdownBody)
    {
        if (string.IsNullOrWhiteSpace(markdownBody)) return string.Empty;
        var lines = markdownBody
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim().TrimStart('#', '-', '*', '•', ' '))
            .Where(l => !string.IsNullOrWhiteSpace(l) &&
                        !l.StartsWith("![", StringComparison.Ordinal) &&
                        !l.StartsWith("Full Changelog", StringComparison.OrdinalIgnoreCase))
            .Take(3)
            .ToList();

        var joined = string.Join(" · ", lines);
        return joined.Length > 200 ? joined[..197].TrimEnd() + "..." : joined;
    }

    public string LoadSavedRepository()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
                if (doc.RootElement.TryGetProperty("update_repo", out var val) &&
                    val.ValueKind == JsonValueKind.String)
                {
                    var saved = val.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(saved) && IsValidRepositorySlug(saved))
                    {
                        return saved;
                    }
                }
            }
        }
        catch { }
        return DefaultRepositorySlug;
    }

    public void SaveRepository(string repoSlug)
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            var dict = new Dictionary<string, object?>();
            if (File.Exists(SettingsPath))
            {
                try
                {
                    var existing = JsonSerializer.Deserialize<Dictionary<string, object?>>(File.ReadAllText(SettingsPath));
                    if (existing != null) dict = existing;
                }
                catch { }
            }

            dict["update_repo"] = repoSlug?.Trim() ?? string.Empty;
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(dict));
        }
        catch { }
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(string repoSlug, CancellationToken ct = default)
    {
        var trimmed = repoSlug?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return new UpdateCheckResult(false, false, "Enter your GitHub repository as owner/restic-desktop.", null);
        }

        if (!IsValidRepositorySlug(trimmed))
        {
            return new UpdateCheckResult(false, false, "Use format owner/repo, for example username/restic-desktop.", null);
        }

        var apiUrl = $"https://api.github.com/repos/{trimmed}/releases/latest";
        try
        {
            using var resp = await _httpClient.GetAsync(apiUrl, ct);
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(true, false, "No releases published on GitHub yet.", null);
            }
            if (resp.StatusCode == HttpStatusCode.Forbidden)
            {
                return new UpdateCheckResult(false, false, "GitHub rate limit reached. Try again later.", null);
            }
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(false, false, "Could not reach GitHub Releases.", null);
            }

            var json = await resp.Content.ReadAsStringAsync(ct);
            var release = ParseReleaseJson(json);
            if (release == null)
            {
                return new UpdateCheckResult(false, false, "Could not read release information.", null);
            }

            if (IsNewerVersion(CurrentVersion, release.NormalizedVersion))
            {
                return new UpdateCheckResult(true, true, $"Version {release.NormalizedVersion} is available.", release);
            }

            return new UpdateCheckResult(true, false, $"Up to date · v{CurrentVersion}", release);
        }
        catch (TaskCanceledException)
        {
            return new UpdateCheckResult(false, false, "Update check timed out.", null);
        }
        catch (HttpRequestException)
        {
            return new UpdateCheckResult(false, false, "Offline. Connect to the internet to check for updates.", null);
        }
        catch
        {
            return new UpdateCheckResult(false, false, "Could not check for updates.", null);
        }
    }

    public static bool OpenTrustedUrl(string? url)
    {
        if (!IsTrustedGitHubUrl(url)) return false;
        try
        {
            Process.Start(new ProcessStartInfo(url!) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
