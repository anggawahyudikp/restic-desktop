using System.Net;
using System.Net.Http;
using System.Text;
using ResticDesktop.Core.Ipc;
using ResticDesktop.UI.ViewModels;
using Xunit;

namespace ResticDesktop.Tests;

public class UpdateCheckerTests
{
    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public List<Uri?> RequestedUris { get; } = new();

        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUris.Add(request.RequestUri);
            return Task.FromResult(_responder(request));
        }
    }

    private sealed class StubIpc : IIpcClient
    {
        public Task<IpcResponseEnvelope> SendCommandAsync(string command, object? payload = null, string? idempotencyKey = null, CancellationToken ct = default)
            => Task.FromResult(new IpcResponseEnvelope("r", true, null, null, "OK", "[]"));

        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    [Theory]
    [InlineData("1.2.1", "v1.3.0", true)]
    [InlineData("1.2.1", "1.2.2", true)]
    [InlineData("1.2.0-rc10", "1.2.0", true)]
    [InlineData("1.2.1", "v1.2.1", false)]
    [InlineData("1.2.1", "1.2.0", false)]
    [InlineData("1.2.1", "1.2.1-rc1", false)]
    public void SemVerComparison_HandlesReleaseAndPreReleaseAccurately(string current, string latest, bool expectedNewer)
    {
        Assert.Equal(expectedNewer, GitHubUpdateCheckerService.IsNewerVersion(current, latest));
    }

    [Theory]
    [InlineData("octocat/restic-desktop", true)]
    [InlineData("my-org/restic.desktop_win", true)]
    [InlineData("", false)]
    [InlineData("just-a-repo", false)]
    [InlineData("https://evil.example/a/b", false)]
    [InlineData("owner/../other", false)]
    public void RepoSlugValidation_RejectsInvalidAndUnsafeInputs(string slug, bool expectedValid)
    {
        Assert.Equal(expectedValid, GitHubUpdateCheckerService.IsValidRepositorySlug(slug));
    }

    [Fact]
    public async Task GitHubUpdateChecker_DetectsNewerRelease_PrefersExeAsset_AndHandles404Cleanly()
    {
        const string releaseJson = """
        {
          "tag_name": "v1.3.0",
          "html_url": "https://github.com/myorg/restic-desktop/releases/tag/v1.3.0",
          "published_at": "2027-01-10T08:00:00Z",
          "body": "## What's New\n- Faster SMB backups\n- Improved dark theme",
          "assets": [
            {
              "name": "manifest_sha256.txt",
              "browser_download_url": "https://github.com/myorg/restic-desktop/releases/download/v1.3.0/manifest_sha256.txt"
            },
            {
              "name": "ResticDesktop_Setup_v1.3.0_x64.exe",
              "browser_download_url": "https://github.com/myorg/restic-desktop/releases/download/v1.3.0/ResticDesktop_Setup_v1.3.0_x64.exe"
            }
          ]
        }
        """;

        var handler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri.Contains("emptyorg/restic-desktop"))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
            };
        });

        var svc = new GitHubUpdateCheckerService(handler, currentVersionOverride: "1.2.1");

        // 1. Newer release available -> detects v1.3.0 and picks .exe asset
        var newer = await svc.CheckForUpdatesAsync("myorg/restic-desktop");
        Assert.True(newer.Checked);
        Assert.True(newer.IsUpdateAvailable);
        Assert.Equal("Version 1.3.0 is available.", newer.StatusMessage);
        Assert.Equal("https://github.com/myorg/restic-desktop/releases/download/v1.3.0/ResticDesktop_Setup_v1.3.0_x64.exe", newer.Release?.InstallerDownloadUrl);
        Assert.Contains("Faster SMB backups", newer.Release?.SummaryNotes);

        // 2. Repo exists but has no releases yet (404) -> calm message, no crash
        var notFound = await svc.CheckForUpdatesAsync("emptyorg/restic-desktop");
        Assert.True(notFound.Checked);
        Assert.False(notFound.IsUpdateAvailable);
        Assert.Contains("No releases published", notFound.StatusMessage);

        // 3. Already on 1.3.0 -> Up to date
        var svcLatest = new GitHubUpdateCheckerService(handler, currentVersionOverride: "1.3.0");
        var same = await svcLatest.CheckForUpdatesAsync("myorg/restic-desktop");
        Assert.True(same.Checked);
        Assert.False(same.IsUpdateAvailable);
        Assert.Contains("Up to date", same.StatusMessage);
    }

    [Fact]
    public async Task MainViewModel_CheckForUpdates_UsesDefaultRepoAutomatically_AndOpensTrustedDownloadWhenAvailable()
    {
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
            {
              "tag_name": "v1.4.0",
              "html_url": "https://github.com/anggawahyudikp/restic-desktop/releases/tag/v1.4.0",
              "body": "- Direct NAS improvements",
              "assets": [
                {
                  "name": "ResticDesktop_Setup_v1.4.0_x64.exe",
                  "browser_download_url": "https://github.com/anggawahyudikp/restic-desktop/releases/download/v1.4.0/ResticDesktop_Setup_v1.4.0_x64.exe"
                }
              ]
            }
            """, Encoding.UTF8, "application/json")
        });

        string? openedUrl = null;
        var vm = new MainViewModel(new StubIpc())
        {
            UpdateChecker = new GitHubUpdateCheckerService(handler, currentVersionOverride: "1.2.1"),
            OpenExternalUrl = url => { openedUrl = url; return true; }
        };

        // Default repository is preconfigured — user simply clicks Check for updates!
        Assert.Equal("anggawahyudikp/restic-desktop", vm.UpdateRepositorySlug);
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Contains(handler.RequestedUris, u => u != null && u.AbsoluteUri.Contains("anggawahyudikp/restic-desktop/releases/latest"));
        Assert.True(vm.HasUpdateAvailable);
        Assert.Equal("v1.4.0", vm.UpdateAvailableVersionLabel);
        Assert.Contains("Direct NAS improvements", vm.UpdateReleaseNotes);

        vm.OpenUpdateDownloadCommand.Execute(null);
        Assert.Equal("https://github.com/anggawahyudikp/restic-desktop/releases/download/v1.4.0/ResticDesktop_Setup_v1.4.0_x64.exe", openedUrl);
    }
}
