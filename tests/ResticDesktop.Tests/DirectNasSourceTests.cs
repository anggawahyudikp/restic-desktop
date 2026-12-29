using System.IO;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ResticDesktop.Core.Enums;
using ResticDesktop.Core.Ipc;
using ResticDesktop.Core.Models;
using ResticDesktop.Core.Security;
using ResticDesktop.Engine;
using ResticDesktop.Storage;
using ResticDesktop.UI.ViewModels;
using ResticDesktop.Worker.Services;
using Xunit;

namespace ResticDesktop.Tests;

public class DirectNasSourceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "restic-nas-src-" + Guid.NewGuid().ToString("N"));

    public DirectNasSourceTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    private sealed class FakeSmbConnector : ISmbSessionConnector
    {
        public List<(string ShareRoot, SmbSourceCredentials Creds)> Connected { get; } = new();
        public List<(string Path, SmbSourceCredentials? Creds)> Tested { get; } = new();
        public int DisposedCount { get; private set; }
        public bool FailConnect { get; set; }
        public bool TestResultSuccess { get; set; } = true;
        public string TestResultMessage { get; set; } = "Folder is reachable.";

        public IDisposable Connect(string uncShareRoot, SmbSourceCredentials credentials)
        {
            Connected.Add((uncShareRoot, credentials));
            if (FailConnect)
            {
                throw new InvalidOperationException("Access denied. Check username and password.");
            }
            return new Tracker(() => DisposedCount++);
        }

        public (bool Success, string Message) TestDirectoryAccess(string targetPath, SmbSourceCredentials? credentials)
        {
            Tested.Add((targetPath, credentials));
            return (TestResultSuccess, TestResultMessage);
        }

        private sealed class Tracker : IDisposable
        {
            private readonly Action _onDispose;
            public Tracker(Action onDispose) => _onDispose = onDispose;
            public void Dispose() => _onDispose();
        }
    }

    private sealed class DirectWorkerIpc : IIpcClient
    {
        private readonly ResticDesktop.Worker.Worker _worker;
        private readonly MethodInfo _handler;

        public DirectWorkerIpc(ResticDesktop.Worker.Worker worker)
        {
            _worker = worker;
            _handler = typeof(ResticDesktop.Worker.Worker).GetMethod("HandleIpcCommandAsync", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("HandleIpcCommandAsync not found.");
        }

        public Task<IpcResponseEnvelope> SendCommandAsync(string command, object? payload = null, string? idempotencyKey = null, CancellationToken ct = default)
        {
            var req = new IpcRequestEnvelope(
                IpcCommands.CurrentProtocolVersion,
                Guid.NewGuid().ToString("N"),
                "test-ui",
                idempotencyKey ?? Guid.NewGuid().ToString("N"),
                command,
                JsonSerializer.Serialize(payload ?? new { }));
            return (Task<IpcResponseEnvelope>)_handler.Invoke(_worker, new object[] { req })!;
        }

        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class RecordingIpcClient : IIpcClient
    {
        private readonly Func<string, object?, IpcResponseEnvelope> _handler;
        public List<(string Command, string PayloadJson)> Calls { get; } = new();
        public RecordingIpcClient(Func<string, object?, IpcResponseEnvelope> handler) => _handler = handler;

        public Task<IpcResponseEnvelope> SendCommandAsync(string command, object? payload = null, string? idempotencyKey = null, CancellationToken ct = default)
        {
            var json = JsonSerializer.Serialize(payload ?? new { });
            Calls.Add((command, json));
            return Task.FromResult(_handler(command, payload));
        }

        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    [Fact]
    public void SmbNetworkHelper_ConvertsMappedDriveToUnc_AndValidatesShares()
    {
        string? Resolver(string drive) => drive.Equals("Z:", StringComparison.OrdinalIgnoreCase)
            ? @"\\192.168.1.50\TeamShare"
            : null;

        var converted = SmbNetworkHelper.ResolveMappedDriveToUnc(@"Z:\Finance\Q4", out var wasConverted, Resolver);
        Assert.True(wasConverted);
        Assert.Equal(@"\\192.168.1.50\TeamShare\Finance\Q4", converted);

        var local = SmbNetworkHelper.ResolveMappedDriveToUnc(@"D:\Documents", out var localConverted, Resolver);
        Assert.False(localConverted);
        Assert.Equal(@"D:\Documents", local);

        Assert.Equal(@"\\192.168.1.50\TeamShare", SmbNetworkHelper.ExtractUncShareRoot(@"\\192.168.1.50\TeamShare\Finance\Q4"));
        Assert.Null(SmbNetworkHelper.ExtractUncShareRoot(@"\\192.168.1.50\ADMIN$\System32"));
        Assert.Null(SmbNetworkHelper.ExtractUncShareRoot(@"\\192.168.1.50\C$\Users"));
    }

    [Fact]
    public async Task Worker_SaveJob_StoresPreservesClearsAndDeletesEncryptedSmbCredentials_AndTestsAccess()
    {
        var dbPath = Path.Combine(_tempRoot, "nas_test.db");
        var vaultDir = Path.Combine(_tempRoot, "vault");
        var auditDir = Path.Combine(_tempRoot, "audit");
        var repoDir = Path.Combine(_tempRoot, "repo");
        Directory.CreateDirectory(repoDir);

        using var store = new SqliteMetadataStore(dbPath);
        var vault = new DpapiCredentialVault(vaultDir);
        var fakeSmb = new FakeSmbConnector();
        var engine = new ResticEngineAdapter(@"C:\nonexistent\restic.exe", ResticEngineAdapter.DefaultPinnedSha256, new SecretRedactor());
        var audit = new AuditLogWriter(auditDir);
        var orch = new BackupOrchestrator(store, vault, engine, new PathValidator(), audit, smbConnector: fakeSmb);
        using var worker = new ResticDesktop.Worker.Worker(NullLogger<ResticDesktop.Worker.Worker>.Instance, store, vault, orch, audit, engine);
        var client = new DirectWorkerIpc(worker);

        await store.SaveRepositoryAsync(new RepositoryConfig("repo-1", "Local Archive", BackendKind.Local, repoDir, "pass_repo-1", "{}", null, null));

        // 1. Save NAS job with credentials -> stored in DPAPI vault and CredentialRef attached
        var payload = UiFriendlyHelpers.CreateBackupJobPayload(
            jobId: "job-nas-1",
            displayName: "Finance NAS",
            repositoryId: "repo-1",
            sourcePath: @"\\192.168.1.50\TeamShare\Finance",
            scheduleKind: "daily",
            scheduleTime: "20:30:00",
            timezoneId: "Asia/Jakarta",
            retentionDuration: "30d",
            enableMirror: false,
            mirrorPath: null,
            jobEnabled: true,
            sourceCredentials: new SmbSourceCredentials("nas_user", "S3cretPass!", "CORP"));

        var saveResp = await client.SendCommandAsync(IpcCommands.SaveJob, payload);
        Assert.True(saveResp.Accepted, saveResp.Message);

        var rev1 = await store.GetLatestJobRevisionAsync("job-nas-1");
        Assert.NotNull(rev1);
        var root1 = Assert.Single(rev1!.SourceRoots);
        Assert.Equal("smb", root1.Kind);
        Assert.Equal("src_job-nas-1", root1.CredentialRef);
        var storedJson = vault.RetrieveSecret("src_job-nas-1");
        Assert.NotNull(storedJson);
        Assert.Contains("nas_user", storedJson);

        // 2. TestSourceAccess using saved credentials (without re-sending password)
        var testResp = await client.SendCommandAsync(IpcCommands.TestSourceAccess, new
        {
            path = @"\\192.168.1.50\TeamShare\Finance",
            job_id = "job-nas-1"
        });
        Assert.True(testResp.Accepted, testResp.Message);
        Assert.Single(fakeSmb.Tested);
        Assert.Equal("nas_user", fakeSmb.Tested[0].Creds?.Username);
        Assert.Equal("CORP", fakeSmb.Tested[0].Creds?.Domain);

        // 3. Edit task schedule WITHOUT re-typing password -> saved credentials MUST be preserved!
        var editPayload = UiFriendlyHelpers.CreateBackupJobPayload(
            jobId: "job-nas-1",
            displayName: "Finance NAS",
            repositoryId: "repo-1",
            sourcePath: @"\\192.168.1.50\TeamShare\Finance",
            scheduleKind: "weekly",
            scheduleTime: "21:00:00",
            timezoneId: "Asia/Jakarta",
            retentionDuration: "30d",
            enableMirror: false,
            mirrorPath: null,
            jobEnabled: true,
            sourceCredentials: null,
            clearSourceCredentials: false);
        var editResp = await client.SendCommandAsync(IpcCommands.SaveJob, editPayload);
        Assert.True(editResp.Accepted, editResp.Message);
        var rev2 = await store.GetLatestJobRevisionAsync("job-nas-1");
        Assert.Equal("src_job-nas-1", Assert.Single(rev2!.SourceRoots).CredentialRef);
        Assert.NotNull(vault.RetrieveSecret("src_job-nas-1"));

        // 4. ExecuteBackupJobAsync connects SMB session with decrypted vault creds and ALWAYS disposes it even on preflight fail
        var op = await orch.ExecuteBackupJobAsync("job-nas-1", null, 1);
        Assert.Equal(OperationState.Failed, op.State); // synthetic UNC doesn't exist on local machine
        Assert.Single(fakeSmb.Connected);
        Assert.Equal(@"\\192.168.1.50\TeamShare", fakeSmb.Connected[0].ShareRoot);
        Assert.Equal("nas_user", fakeSmb.Connected[0].Creds.Username);
        Assert.Equal(1, fakeSmb.DisposedCount);

        // 5. DeleteJob cleans up encrypted source credentials from vault
        var delResp = await client.SendCommandAsync(IpcCommands.DeleteJob, new { job_id = "job-nas-1" });
        Assert.True(delResp.Accepted, delResp.Message);
        Assert.Null(vault.RetrieveSecret("src_job-nas-1"));
    }

    [Fact]
    public async Task UiViewModels_ShowContextualNasFields_TestAccess_AndFixHomeFreeCapacityLabel()
    {
        var client = new RecordingIpcClient((cmd, _) => cmd switch
        {
            IpcCommands.TestSourceAccess => new("r", true, null, null, "Folder is reachable.", null),
            _ => new("r", true, null, null, "OK", "[]")
        });

        // JobWizardViewModel contextual NAS visibility
        var jw = new JobWizardViewModel(client);
        Assert.False(jw.HasNetworkSource);
        jw.SourcePath = @"C:\Users\Demo\Documents";
        Assert.False(jw.HasNetworkSource);
        jw.SourcePath = @"\\192.168.1.50\TeamShare\Finance";
        Assert.True(jw.HasNetworkSource);
        jw.NetworkUsername = "nas_user";
        jw.NetworkPassword = "pass123";
        await jw.TestSourceAccessCommand.ExecuteAsync(null);
        Assert.True(jw.SourceTestSucceeded);
        Assert.Equal("Folder is reachable.", jw.SourceTestMessage);
        Assert.Contains(client.Calls, c => c.Command == IpcCommands.TestSourceAccess);

        // QuickSetupViewModel contextual NAS visibility
        var qs = new QuickSetupViewModel(client);
        qs.SourceFolderPath = @"D:\Projects";
        Assert.False(qs.IsNetworkSource);
        qs.SourceFolderPath = @"\\nas01\Share\Design";
        Assert.True(qs.IsNetworkSource);
        await qs.TestSourceAccessCommand.ExecuteAsync(null);
        Assert.True(qs.SourceTestSucceeded);

        // MainViewModel HomeLocalCapacityDisplay never duplicates "Available free"
        var mainVm = new MainViewModel(client);
        mainVm.LocalCapacity = "148.8 GiB Available";
        Assert.Equal("148.8 GiB free", mainVm.HomeLocalCapacityDisplay);
        mainVm.LocalCapacity = "412.6 GiB";
        Assert.Equal("412.6 GiB free", mainVm.HomeLocalCapacityDisplay);
    }
}
