# Restic Desktop

A calm, minimalist Windows desktop application for automated folder backups and safe file recovery powered by [Restic](https://restic.net/).

## Highlights

- **Automated Background Backups** — Runs as a Windows Service (`ResticDesktopWorker`) so scheduled backups complete even when Windows is locked.
- **Direct NAS / SMB Support** — Back up network shares (`\\server\share\folder`) directly without mapping a drive letter. Mapped drives selected via Browse are converted automatically, with encrypted DPAPI credentials and built-in **Test access** verification.
- **Safe File Restore** — Browse snapshot file trees, filter files in-memory, and restore into a new timestamped folder without overwriting originals.
- **Recovery Kit** — Export and import encrypted backup credentials for disaster recovery.
- **Minimalist Light & Dark UI** — Adaptive Windows desktop interface with clean task overview, History, Reports, and built-in **Check for updates** via GitHub Releases.

## Download

Download the latest x64 self-contained Windows installer (`ResticDesktop_Setup_v*_x64.exe`) from [**GitHub Releases**](https://github.com/anggawahyudikp/restic-desktop/releases/latest).

Verify integrity using the accompanying `SHA256SUMS_v*.txt` checksum file.

## Building from Source

Requirements:
- Windows 10/11 x64
- .NET 10 SDK (`tools/dotnet/dotnet.exe` or system `dotnet`)
- Pinned official `restic.exe` placed at `tools/engine/restic.exe`
- [Inno Setup 6.7+](https://jrsoftware.org/isinfo.php) (for building the Setup `.exe`)

```powershell
# Build & run tests
dotnet build ResticDesktop.slnx -c Release
dotnet test tests/ResticDesktop.Tests/ResticDesktop.Tests.csproj -c Release --no-build

# Publish self-contained x64 release
./scripts/publish_release.ps1 -PublishDirectory ./publish_release

# Build Windows installer
ISCC.exe "/DMyAppVersion=1.2.1" "/DPublishRoot=$PWD\publish_release" installer/ResticDesktop.iss
```
