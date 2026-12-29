using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ResticDesktop.Core.Security;
using ResticDesktop.Engine;
using ResticDesktop.Storage;
using ResticDesktop.Worker;
using ResticDesktop.Worker.Services;

var builder = Host.CreateApplicationBuilder(args);

// Configure Windows Service Lifetime per RD-001
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "ResticDesktopWorker";
});

// Setup paths configuration for persistent data, logs, and vault
var appData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
var resticDesktopRoot = Path.Combine(appData, "ResticDesktop");
var dataDir = Path.Combine(resticDesktopRoot, "data");
var logsDir = Path.Combine(resticDesktopRoot, "logs");
var vaultDir = Path.Combine(resticDesktopRoot, "vault");

Directory.CreateDirectory(dataDir);
Directory.CreateDirectory(logsDir);
Directory.CreateDirectory(vaultDir);

var dbPath = Path.Combine(dataDir, "metadata.db");

// Locate pinned restic binary portably (AC-039: zero hardcoded developer paths)
var resticBin = ResticEngineAdapter.ResolveBundledEnginePath(AppContext.BaseDirectory)
                ?? Path.Combine(AppContext.BaseDirectory, "engine", "restic.exe");

// Register Services in Composition Root
builder.Services.AddSingleton<IMetadataStore>(_ => new SqliteMetadataStore(dbPath));
builder.Services.AddSingleton<ICredentialVault>(_ => new DpapiCredentialVault(vaultDir));
builder.Services.AddSingleton<ISecretRedactor, SecretRedactor>();
builder.Services.AddSingleton<IPathValidator, PathValidator>();
builder.Services.AddSingleton(sp => new AuditLogWriter(logsDir, sp.GetRequiredService<ISecretRedactor>()));
builder.Services.AddSingleton<IResticEngineAdapter>(sp => new ResticEngineAdapter(resticBin, ResticEngineAdapter.DefaultPinnedSha256, sp.GetRequiredService<ISecretRedactor>()));
builder.Services.AddSingleton<BackupOrchestrator>();
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
