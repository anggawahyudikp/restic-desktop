# Changelog paket PRD

## 1.0.0-rc10 — 25 November 2026 (Audit Fixes: Collision-Safe Recovery Kit Import, Post-Delete Snapshot Restore & Distinct RC10 Packaging)

- **Recovery Kit Import Collision & Credential Write Guard (`Worker.cs`, `DpapiCredentialVault.cs` — Temuan P1 Audit 2026-11-25):**
  - Menambahkan validasi *preflight* menyeluruh sebelum menyentuh Windows Vault atau SQLite pada `ImportRecoveryKit`: memblokir benturan `RepositoryId` dengan repository aktif (`RECOVERY_KIT_CONFLICT`), menolak kunci kredensial yang mereferensikan repository aktif atau sudah ada di vault, menolak kunci kredensial asing yang tidak sah (`INVALID_RECOVERY_KEY`), memvalidasi hak tulis & strict ACL `DpapiCredentialVault.VerifyWritable()`, serta melakukan rollback atomik jika penulisan gagal di tengah jalan.
- **Browse & Restore Snapshot Historis Pasca-Penghapusan Backup Plan (`BackupOrchestrator.cs`, `Worker.cs`, `MainViewModel.cs`, `RestoreJobViewModel.cs`):**
  - `SnapshotItemViewModel` kini membawa `RepositoryId`; `MainViewModel.LoadWorkspaceSnapshotsAsync` menambahkan opsi filter `"Archived Plan · <jobId>"`; `BrowseSelectedSnapshotAsync` dan `ExecuteQuickRestoreAsync` meresolusi `repository_id` & `snapshot_id` secara langsung meski Backup Plan telah dihapus.
  - `BackupOrchestrator.ExecuteRestoreJobAsync`, `Worker.ListSnapshotEntries`, `CreateRestorePlan`, dan `ExecuteRestore` mendukung pemulihan penuh maupun terfilter pada snapshot historis yang plannya sudah dihapus sambil tetap menegakkan pembatasan target restore aman (*out-of-place* terhadap `recordedSnap.Paths`).
- **Pemisahan Versi Installer (`installer/ResticDesktop.iss`):**
  - Mengubah versi default dan nama artefak installer menjadi **`1.0.0-rc10`** (`dist/ResticDesktop_Setup_v1.0.0-rc10_x64.exe`) agar tidak tumpang tindih label dengan paket migrasi `rc9` pada VM104.
- **Verifikasi & Paket Release:**
  - **xUnit Test Suite:** **85/85 Passed (0 Failed, 0 Skipped, 0 Warning(s), 0 Error(s))** (`1.5102 Minutes`) — mencakup 2 tes regresi Restic nyata baru (`RecoveryKitImport_BlocksIdAndCredentialCollisions_BeforeMutatingVault_AndKeepsCheckRepositoryGreen` & `HistoricalSnapshotBrowseAndRestore_SucceedsAfterBackupPlanDeleted`).
  - **Program Diagnostik Mandiri:** **20 Scenarios Executed (`exit code 0`)**.
  - **Pemindaian Statis:** `NON_COMMENT_INDO_HITS=0`, `PORTABILITY_HITS=0`.
  - **Paket Installer:** `dist/ResticDesktop_Setup_v1.0.0-rc10_x64.exe` (**82.484.562 bytes** / ~78,66 MiB, SHA256: `1E87F74CAED92931A081DD4FE3F85B772EECEFDF7A9B4B3D870D1BD3F9E6A4A0`, 650 file terpublikasi di `publish_r14_rc10/manifest_sha256.txt`).

## 1.0.0-rc9 — 25 November 2026 (Complete Desktop Lifecycle, Recovery Kit UI, Safe Delete, Multi-Folder/Excludes & Light/Dark Theme)

- **Recovery Kit UI & Copy Password (`RecoveryKitDialog.xaml`, `RecoveryKitViewModel.cs`, `RecoveryKitManager.cs`, `Worker.cs`):**
  - Ditambahkan dialog UI lengkap + perintah IPC (`ExportRecoveryKit`, `ImportRecoveryKit`) untuk mengekspor dan mengimpor berkas **Recovery Kit terenkripsi AES-256-GCM (`.rkit`)** yang memulihkan rahasia DPAPI dan konfigurasi repositori secara *fail-closed* (`INVALID_RECOVERY_KIT`).
  - Ditambahkan tombol **"Copy Password"** / **"Copy"** (`UiFriendlyHelpers.CopyToClipboardSafely`) di `QuickSetupDialog` dan `RepositoryWizardDialog`.
- **Safe Delete Backup Plan & Storage Location (`SqliteMetadataStore.cs`, `Worker.cs`, `MainViewModel.cs`):**
  - Ditambahkan `DeleteJob` (menolak penghapusan saat job aktif berjalan dengan `JOB_IN_USE`; menghapus jadwal/revisi lokal sementara **snapshot historis di penyimpanan tetap aman**) dan `DeleteRepository` (fail-closed `REPO_IN_USE` jika masih direferensikan plan; memutus relasi & kunci DPAPI lokal tanpa menghapus berkas backup fisik di disk/cloud), lengkap dengan dialog konfirmasi `ConfirmPrompt`.
- **Multi-Folder Sources & Exclude Filters (`JobWizardViewModel.cs`, `JobWizardDialog.xaml`, `UiFriendlyHelpers.cs`):**
  - Mendukung penambahan banyak folder sumber dalam satu Backup Plan (`+ Add Extra Folder...`, `ExtraSourceFolders`) serta filter pengecualian pola (`ExcludePatternsText`) dilengkapi tombol prasetel `"Add Common Junk Filters"` (`*.tmp, ~$*, Thumbs.db, desktop.ini, node_modules, .git, bin, obj`).
- **Live Busy Progress, Safe 15s Auto-Refresh & Actionable Offline Banner (`MainViewModel.cs`, `MainWindow.xaml`):**
  - Ditambahkan bilah progres operasional (`IsBusyOperation`, `BusyOperationText`), penyegaran otomatis `DispatcherTimer` 15 detik pada instance UI runtime (`startAutoRefresh: true`, dinonaktifkan pada tes terisolasi), serta tombol **"Try Reconnect"** dan **"Open Services"** (`services.msc`) di banner offline.
- **Restore Plan Filter & Skala Sumbu Grafik (`MainViewModel.cs`, `MainWindow.xaml`):**
  - Ditambahkan filter dropdown Backup Plan (`RestoreJobFilterOptions`) dan pencarian cepat snapshot (`SnapshotSearchQuery`) pada workspace *Restore Files*, serta label sumbu Y (`DailyChartMaxLabel`/`MidLabel`, `SizeChartMaxLabel`/`MidLabel`) dan tick sumbu X (`AxisLabel`) pada grafik *Reports & Trends*.
- **Windows Integration, Light/Dark Theme & Keyboard Shortcuts (`ThemeManager.cs`, `TrayIconHelper.cs`, `App.xaml.cs`, `MyBcaTheme.xaml`):**
  - Diimplementasikan switch tema **Light / Dark Mode** persisten (`%LocalAppData%\ResticDesktop\ui_settings.json`) berbasis `{DynamicResource}` aman lintas-thread `Dispatcher` di seluruh 6 jendela UI — menyelesaikan `F-UI-02` menjadi **PASS**.
  - Ditambahkan penjaga *single-instance* (`Mutex` di `App.xaml.cs`), global exception handler, ikon tray sistem murni Win32 (`Shell_NotifyIconW` di `TrayIconHelper.cs`), serta pintasan papan ketik `F5` / `Ctrl+R`.
- **Pembersihan Copy UI Bebas Tanda Kurung Template (`Views/*.xaml`, `MainWindow.xaml`, `ViewModels/*.cs`):**
  - Menghapus keterangan/tag AI-template di dalam tanda kurung `(...)` termasuk kode spek (`BE-01..10`, `AC-040`, `DEC-08`), tag `(Optional)`/`(Required)`/`(Default 22)`/`(e.g. ...)`/`(Service Active)`/`(s)`/`(Zero Remote Scan)` menjadi label desktop Windows yang langsung dan bersih (opsi `(Recommended)` serta filter dialog file standar tetap dipertahankan).
- **Verifikasi & Paket Release:**
  - **xUnit Test Suite:** **83/83 Passed (0 Failed, 0 Skipped, 0 Warning(s), 0 Error(s))** — mencakup tes baru `DesktopLifecycle_MultiRootExcludes_RecoveryKit_SafeDeletes_FiltersAndTheme_WorkEndToEnd` & pemeriksaan STA 6 jendela termasuk `RecoveryKitDialog`.
  - **Program Diagnostik Mandiri:** **20 Scenarios Executed (`exit code 0`)** — seluruh skenario target (`r7_mybca_ui_and_snapshot_browser` memverifikasi semua 6 window & `uiIconsAttached: true`).
  - **Paket Installer:** `dist/ResticDesktop_Setup_v1.0.0_x64.exe` (**82.479.616 bytes** / ~78,66 MiB, SHA256: `0EAAD783A1833EE9E5CD42377693BCEA66A67F74586C895FDB0C11BFABA75D98`, 650 file terpublikasi di `publish_r13_clean/manifest_sha256.txt`).

## 1.0.0-rc8 — 25 November 2026 (Clean Native Windows UI Polish: Non-Template Layout, 1-Bar Status Strip & Contextual Controls)

- **Native Light Design System (`Themes/MyBcaTheme.xaml`, `ViewModels/Converters.cs`):**
  - Menghilangkan estetika template admin/fintech: mengganti sidebar gradien biru + aksen cyan mencolok + `DropShadowEffect` blur dengan **sidebar netral terang (`#F4F6F9` + garis pembatas `1px #E2E8F0`)**, kanvas utama `#FFFFFF`, aksen Cobalt terpadu (`#1D4ED8`), font `Segoe UI Variable Text`, dan border tajam `1px` (`CornerRadius="6..8"`).
- **Home Layout Anti-Template (`MainWindow.xaml`, `MainViewModel.cs`):**
  - Menghapus Hero Banner gradien + 4 KPI Card redundan yang mengulang informasi 3×. Diganti **1-Row Compact Protection Status Strip** dan kartu onboarding datar 3-kolom dengan pemisah `1px`.
  - Menghilangkan tombol `Cancel` merah permanen pada baris idle (kini hanya muncul saat `JobRowViewModel.IsRunning == true`), mengganti tumpukan badge pil menjadi indikator status dot yang tenang + header tabel Title Case, menampilkan *empty state* bersih saat belum ada plan, serta menambahkan garis bantu horizontal pada grafik laporan.
- **Native Modal Dialogs (`QuickSetupDialog`, `JobWizardDialog`, `RepositoryWizardDialog`, `RestoreJobDialog`):**
  - Mengubah header gradien ALL CAPS + pill dekoratif dan card bershadow bertumpuk menjadi dialog putih bersih dengan pembatas garis `1px` dan judul Title Case (`JobWizardViewModel.WizardHeaderTitle`).
- **Verifikasi & Paket Release:**
  - **xUnit Test Suite:** **82/82 Passed (0 Failed, 0 Skipped, 0 Warnings, 0 Errors)**.
  - **Program Diagnostik Mandiri:** **20 Scenarios Executed (`exit code 0`)** — 19 `RESOLVED` (termasuk skenario #20 `r7_mybca_ui_and_snapshot_browser` dengan semua 5 window & `uiIconsAttached: true`) + telemetri skenario #2.
  - **Paket Installer:** `dist/ResticDesktop_Setup_v1.0.0_x64.exe` (**82.464.696 bytes** / 78,64 MiB, SHA256: `3CD18A9A2A8440A497546B9C1982E31E5C3132B74F72A87699C9E47CFC2DA485`, 650 file terpublikasi di `publish_r11_native/manifest_sha256.txt`).

## 1.0.0-rc7 — 25 November 2026 (Everyday Beginner-Friendly UX, 3-Step Onboarding, 1-Page Quick Setup & Safe Subfolder Restore)

- **Plain Everyday UI Copy & Progressive Disclosure (`MainWindow.xaml`, Wizards):**
  - Diselaraskan label navigasi & kanvas ke bahasa sehari-hari yang mudah dipahami pengguna awam: *Home*, *Backup Plans*, *Storage Locations*, *Restore Files*, *Reports & Trends*, *History*, serta label aksi yang lebih natural (*Quick Setup*, *Add Storage*, *New Plan*, *Back Up Now*, *Free Up Space*, *Verify Files*).
  - Pengaturan teknis (*Repository ID*, *Immutable Plan ID*, *Timezone ID*, *Mirror Staging*, *Sanitized Address Preview*, *Capabilities*) dirapikan ke dalam panel `<Expander Header="Advanced Settings (Optional)" IsExpanded="False">` dan `<Expander Header="Technical Details & Capabilities (Optional)" IsExpanded="False">` beserta `ToolTip` tanpa mengurangi kepatuhan audit/PRD.
- **First-Run Onboarding Checklist & 1-Page Quick Setup Wizard (`QuickSetupDialog.xaml` & `QuickSetupViewModel.cs`):**
  - Ditambahkan kartu **3-Step Getting Started Checklist** di *Home* (`ShowOnboardingChecklist`, `StepStorageDone`, `StepPlanDone`, `StepFirstBackupDone`, `DismissOnboardingCommand`) dan perbaikan `MainViewModel.CheckWorkerConnectionAsync` agar baris `[LAB]` selalu dibersihkan saat beralih ke Worker live kosong.
  - Ditambahkan dialog `QuickSetupDialog` (`780×620` auto-clamped `WindowBoundsHelper`) yang memandu pemilihan folder, pembuatan penyimpanan lokal/USB dengan rekomendasi kata sandi (`UiFriendlyHelpers.GenerateReadablePassphrase()`), pilihan jadwal dropdown, dan eksekusi backup perdana dalam 1 layar.
- **Human-Friendly Pickers, Password Suggestion & Safe Restore Target (`UiFriendlyHelpers.cs`):**
  - Input manual `HH:mm:ss` / `30d` di `JobWizardDialog` dilengkapi pemilih dropdown *How Often*, *Run Time (24h)*, dan *Keep Old Backups For*.
  - `RepositoryWizardDialog` menambahkan tombol **"Suggest Safe Password"** (`GeneratePasswordCommand`) lengkap dengan sinkronisasi `PasswordBox` dan banner pengingat.
  - Target restore default diarahkan otomatis ke subfolder berstempel waktu (`Desktop\Restic_Restored\Restored_Backup_...`) dilengkapi tombol **"Auto Safe Folder"** dan **"Open Restored Folder"** di Workspace *Restore Files* maupun `RestoreJobDialog`.
- **Verifikasi & Paket Release:**
  - **xUnit Test Suite:** **82/82 Passed (0 Failed, 0 Skipped, 0 Warnings, 0 Errors)** — mencakup test baru pada `UiOverhaulTests.cs` (`FriendlyHelpers_And_Wizards_SupportHumanPickers_PasswordGen_And_SafeRestoreSubfolders`, `QuickSetup_And_OnboardingChecklist_GuideNewUsers_EndToEnd`, dan STA check `QuickSetupDialog`).
  - **Program Diagnostik Mandiri:** **20 Scenarios Executed (`exit code 0`)** — 19 skenario berstatus `RESOLVED` (mencakup skenario #20 `r7_mybca_ui_and_snapshot_browser` dengan semua 5 window termasuk `QuickSetupDialog` & `uiIconsAttached: true`) ditambah telemetri diagnostik skenario #2.
  - **Paket Installer:** `dist/ResticDesktop_Setup_v1.0.0_x64.exe` (**82.440.265 bytes** / 78,62 MiB, SHA256: `05FE98FE7FDDBCFBB1CCED5B4515B684180456D35D888F420A0B62A250CCEA26`, 650 file terpublikasi di `publish_r10_friendly/manifest_sha256.txt`).

## 1.0.0-rc6 — 24 November 2026 (myBCA-Inspired UI/UX Overhaul, Left-Sidebar Design System, 100% Full English & Interactive Snapshot Browser)

- **Pure Custom WPF myBCA-Inspired Design System (`Themes/MyBcaTheme.xaml` & `Themes/Icons.xaml`):**
  - Rombak menyeluruh antarmuka ke layout **Left Navigation Sidebar** (`#052E54 -> #0B5A9D` gradient) + kanvas utama lapang (`#F2F6FA`) yang mencakup 6 workspace terstruktur: *Overview*, *Backup Jobs*, *Repositories*, *Snapshots & Restore*, *Analytics & Reports*, dan *Activity & Audit Logs*.
  - Ditambahkan sistem komponen modern pure WPF tanpa library UI pihak ketiga (`BcaCardStyle`, pill badges, custom toggle switches, rounded buttons/inputs, vector path `Icons.xaml`, zero emoji/glip ASCII), dilengkapi ikon produk kustom multi-resolusi [ResticDesktop.ico](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.UI/Assets/ResticDesktop.ico) & [ResticLogo.png](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.UI/Assets/ResticLogo.png) (`<ApplicationIcon>`, Window `Icon` di ke-4 jendela, brand emblem sidebar, serta `SetupIconFile` pada installer), ukuran jendela ramah layar laptop (`MainWindow` `1220×720`, wizard dialog `640–650px` + `WindowBoundsHelper` auto-clamp terhadap `SystemParameters.WorkArea`), perbaikan responsivitas bar filter Analitik / header Snapshots / `DataGrid` `MinWidth`, watermark pencarian + tombol clear, empty states, tombol `Browse Folder...` Repository Wizard, dismiss banner `×`, dan `IsDefault`/`IsCancel` dialog.
  - Setiap `Window` (`MainWindow.xaml`, `Views/RepositoryWizardDialog.xaml`, `Views/JobWizardDialog.xaml`, `Views/RestoreJobDialog.xaml`) me-merge resource tema langsung di `<Window.Resources>` agar konsisten saat runtime maupun dalam skenario pengujian/diagnostik terisolasi.
- **100% Full English Localization End-to-End:**
  - Seluruh copy UI XAML, ViewModel (`MainViewModel`, `RepositoryWizardViewModel`, `JobWizardViewModel`, `RestoreJobViewModel`), validasi jalur & backend (`BackendConfigs`, `PathValidator`, `BackendUriBuilder`, `BackendWizardService`), IPC Client/Server (`NamedPipeIpcClient`, `NamedPipeIpcServer`), engine/vault/mirror/recovery kit (`ResticEngineAdapter`, `DpapiCredentialVault`, `MirrorManager`, `RecoveryKitManager`), Worker & Orchestrator (`Worker`, `BackupOrchestrator`), proyeksi status `AnalyticsAggregator`, serta ekspor `WeeklyReportGenerator` (TXT/JSON) diselaraskan ke **100% English** (`0` string literal bahasa Indonesia tersisa di `src/`).
- **Interactive Snapshot Browser & Workspace Workflows (`IpcCommands.ListJobRevisions`, `ListOperations`, `ListSnapshotEntries`):**
  - Ditambahkan `ResticEngineAdapter.ListSnapshotFilesAsync` (`restic ls <snapshotId> --json --recursive`) dan helper tree interaktif `SnapshotTreeHelper.cs` (`SnapshotTreeBuilder`, checkbox kaskade folder-ke-anak, `AttachSelectionChangedCallback`, `FormatSelectionSummary`) baik di workspace *Snapshots & Restore* maupun di `RestoreJobDialog.xaml`.
  - Job workspace kini mendukung filter pencarian (`JobSearchQuery`), tombol *Edit* (`JobWizardDialog` mode edit + jadwal `daily` / `weekly` / `paused`), dan toggle *Pause/Resume* (`ToggleJobPauseCommand`).
  - Repositories & Maintenance workspace mendukung *Integrity Check* (metadata & 10% data subset), *Retention Cleanup Preview/Commit*, serta halaman *Activity & Audit Logs* untuk memantau riwayat operasi dan fase.
- **Verifikasi & Paket Release:**
  - **xUnit Test Suite:** **80/80 Passed (0 Failed, 0 Skipped, 0 Warnings, 0 Errors)** — mencakup `UiOverhaulTests.cs` (tree builder, real `ListSnapshotEntries`/`ListJobRevisions`/`ListOperations`, navigation/pause/restore ViewModel, `WindowBoundsHelper` DPI clamping, serta konstruksi STA + `Icon != null` seluruh 4 window WPF).
  - **Program Diagnostik Mandiri:** **20/20 Scenarios Lulus** (mencakup skenario #20 `r7_mybca_ui_and_snapshot_browser` dengan `uiWindowsConstructed: true` & `uiIconsAttached: true`).
  - **Paket Installer:** `dist/ResticDesktop_Setup_v1.0.0_x64.exe` (**82.416.598 bytes** / 78,60 MiB, SHA256: `11AC3E846510A8B1FF0E43D8EB10521D23674BFC87387521AA5C2B32878DA7FF`, 650 file terpublikasi di `publish_r9_responsive/manifest_sha256.txt`).

## 1.0.0-rc5 — 24 November 2026 (Audit R6 Remediation: Restore Subtree/Subset, Idempotensi Transaksional, Konsistensi Analitik/Laporan, Fail-Closed Vault ACL & Method Delta Guard)

- **Remediasi Penuh Temuan Audit R6 ([AUDIT_REMEDIATION_REPORT_2026-11-23_R6.md](file:///c:/Users/USER/Downloads/RESTIC/docs/evidence/AUDIT_REMEDIATION_REPORT_2026-11-23_R6.md)):**
  - **R6-01 (Subtree & Subset Out-of-Place Restore):** `BackupOrchestrator.ExecuteRestoreJobAsync` kini memetakan source root snapshot (`<snapshotId>:<treeSubpath>`) langsung ke target pemulihan (termasuk dukungan multi-root per alias dan filter pilihan file/folder `selected_paths` dari `RestoreJobViewModel` & `RestoreJobDialog.xaml`), meniadakan gagal restore pada set-timestamp ancestor OS seperti `C\Users` sambil mempertahankan seluruh exit code error secara jujur.
  - **R6-02 (Atomic Transactional IPC Idempotency & Crash Recovery):** Migrasi skema SQLite `v2 -> v3` (`payload_hash`, `status`, `operation_id`), klaim key atomik `TryClaimIdempotencyKeyAsync`, koordinasi in-flight concurrent request di `Worker.HandleIpcCommandAsync`, penolakan `IDEMPOTENCY_PAYLOAD_MISMATCH`, serta rekonsiliasi klaim `IN_PROGRESS` saat startup pasca-crash.
  - **R6-03 (Unified Schedule & Revision Aggregation):** `AnalyticsAggregator.ComputeAsync` kini menghitung ekspektasi dan occurrence terlewat lintas riwayat `JobRevision` (`daily`, `weekly`, `paused`, perubahan schedule, retry, dan `Mirror` gagal), dan `WeeklyReportGenerator` sepenuhnya memproyeksikan hasil dari bundle `AnalyticsAggregator` tersebut.
  - **R6-04 (Fail-Closed DPAPI Vault ACL):** Dihapus blok `catch { }` senyap di `DpapiCredentialVault.ApplyStrictDirectoryAcl`, ditambahkan `VerifyStrictDirectoryAcl` sebelum persistensi secret, penolakan SID permisif luas, serta galat terstruktur `ACL_ENFORCEMENT_FAILED` di `Worker.cs`.
  - **R6-05 (Observation Method Compatibility Guard):** `AnalyticsAggregator` mensyaratkan kesamaan `QuantityType` dan `Method` untuk baseline net delta ukuran repositori; perubahan metode melaporkan `"Baseline belum tersedia (Metode berubah...)"` tanpa merusak delta negatif pada metode yang sama.
- **Verifikasi & Paket Release:**
  - **xUnit Test Suite:** **72/72 Passed (0 Failed, 0 Skipped)** — mencakup 8 tes regresi R6 baru pada `AuditRemediationR6Tests.cs`.
  - **Program Diagnostik Mandiri:** **19/19 Scenarios RESOLVED**.
  - **Paket Installer:** `dist/ResticDesktop_Setup_v1.0.0_x64.exe` (**82.262.035 bytes**, SHA256: `895404B58025A9841D386B928D4B25B7DA02E7E805CB0787B513BC09C4B28753`).

## 1.0.0-rc4 — 23 November 2026 (Penyelesaian Teknis Penuh, Data-Driven Analitik, IPC/Vault Hardening & Traceability)

- **Data-Driven Analytics, Overview & Reporting Terpadu (`ANALYTICS_SPEC.md` / AC-042..044):**
  - Penambahan modul terpadu `AnalyticsAggregator.cs` sebagai satu sumber kebenaran untuk `GetOverview`, `GetAnalytics`, dan `WeeklyReportGenerator`.
  - Seluruh grafik statis di `MainWindow.xaml` (30 bar statis Grafik 1 dan 3 job hardcoded Grafik 3) digantikan penuh dengan `ItemsControl` terikat data (`DailyOutcomeBars`, `SizeObservationBars`, `JobDurationBars`) plus `DataGrid` Tabel Bukti (`AnalyticsEvidenceRows`) serta filter interaktif (`RangeOptions`, `RepositoryFilterOptions`, `TimezoneOptions`, dan toggle `MeasureWholePipeline`).
  - Pengamatan ukuran repositori lokal (`REPOSITORY_FILE_LENGTH_BYTES`) dijalankan di latar belakang pasca-init/backup/cleanup, mendukung net delta bertanda (termasuk delta negatif pasca-prune) tanpa pemindaian remote saat query UI.
  - Card RPO Overview dan baris tabel pekerjaan kini memproyeksikan status aktual dari operasi dan snapshot (`> 24.0h` eksak tanpa grace tersembunyi).
  - Sinkronisasi ekspor laporan dari UI kini didelegasikan ke Worker melalui IPC (`IpcCommands.ExportReport` dan `IpcCommands.ExportDiagnostics`), meniadakan bypass akses langsung SQLite/ProgramFiles dari UI.
  - Penambahan `SemaphoreSlim` (`_connectionLock` dan `_analyticsLock`) pada `MainViewModel.cs` guna mencegah race condition pembaruan koleksi UI secara konkuren.
- **Keamanan IPC, Idempotensi Persisten, & Migrasi Vault/Schema (AC-003, AC-031..034, R4-03, R4-06):**
  - `NamedPipeIpcServer` memproses koneksi secara konkuren, melakukan pembacaan envelope sebelum `RunAsClient`, menegakkan penghalang pre-enrollment (`OWNER_NOT_ENROLLED` sebelum `EnrollOwner`), dan bersifat fail-closed bila persistensi gagal (`ENROLLMENT_PERSISTENCE_FAILED`).
  - Eliminasi race `Pipe is broken` pada `NamedPipeIpcClient` & server dengan I/O byte mentah berbatas newline.
  - `DpapiCredentialVault` mendukung migrasi eksplisit blob DPAPI `CurrentUser` ke `LocalMachine` (`MigrateLegacyScopeIfNeeded`) dengan marker `vault.scope` dan Strict NTFS ACL. Perbaikan konfigurasi path vault pada `ResticDesktop.Worker/Program.cs`.
  - `SqliteMetadataStore`: perbaikan parsing seluruh timestamp UTC dengan `ParseUtc` (`DateTimeStyles.RoundtripKind`) dan penambahan migrasi skema `v1 -> v2` (`ipc_idempotency`, `cleanup_plans`).
- **Kelengkapan Perintah Worker & Validasi Keamanan Lanjut (AC-008, AC-015, AC-023, AC-026, AC-039):**
  - Implementasi penuh handler IPC yang tersisa: `CancelOperation` (pembatalan per operasi menggunakan `CancellationTokenSource` terisolasi), `CreateRestorePlan`, `TestConnection`, `PreviewCleanup`, `CommitCleanup`, `CheckRepository`, `ExportReport`, dan `ExportDiagnostics`.
  - Klasifikasi benar pembatalan (`OperationState.Cancelled`, `OccurrenceStatus.Cancelled`) di `BackupOrchestrator.cs`.
  - Penambahan `PathValidator.IsPathSafeForRepository` menolak volume hilang/root drive/reparse point dan `REPO_ALREADY_EXISTS`.
  - Penjadwal persisten melanjutkan item antrean `Pending` pasca-restart bila masih berada di jendela catch-up 24 jam.
  - Penghapusan seluruh developer path ter-hardcode melalui `ResticEngineAdapter.ResolveBundledEnginePath()`.
- **Verifikasi & Artefak Akhir:**
  - **xUnit Test Suite:** **64/64 Passed (0 Failed, 0 Skipped)** — termasuk suite komprehensif baru `FinalAcceptanceTests.cs`.
  - **Program Diagnostik Mandiri:** **14/14 Scenarios RESOLVED**.
  - **Paket Installer Final:** `dist/ResticDesktop_Setup_v1.0.0_x64.exe` (82.243.667 bytes, SHA256: `7D053498347757EC0779A9D53770D065ACC0CDC1EEB0CA511B7DB79A0573DE81`).
  - **Traceability Penuh:** Pembaruan [REQUIREMENTS_INDEX.md](file:///c:/Users/USER/Downloads/RESTIC/docs/backup-desktop/REQUIREMENTS_INDEX.md) dan penyusunan [COMPLETION_TRACEABILITY_REPORT.md](file:///c:/Users/USER/Downloads/RESTIC/docs/evidence/COMPLETION_TRACEABILITY_REPORT.md).

## 1.0.0-rc3 — 16 November 2026 (Audit R4 Remediation)

- Penyelesaian seluruh 6 temuan audit R4 (`Audit_Progress_Restic_Desktop_2026-11-16_R4.md`):
  - **R4-01 (Fresh Repository Initialization on Save):**
    - `RepositoryWizardViewModel` menyediakan mode Inisialisasi Baru vs Hubungkan Eksisting (`InitializeNewRepository` / `AttachExistingRepository`).
    - Worker service membedakan alur: inisialisasi baru memanggil `_engine.InitRepositoryAsync` (menghasilkan berkas `config` di disk), sedangkan hubungkan eksisting memanggil `_engine.ListSnapshotsAsync`.
    - Kegagalan init/attach secara otomatis me-rollback secret vault dan menolak penyimpanan record SQLite.
    - Operator dapat menyelesaikan setup repositori baru dan mengeksekusi backup pertama secara bitwise langsung dari UI tanpa bantuan eksternal.
  - **R4-02 (Dynamic Repository Picker on Job Creation):**
    - Penambahan query IPC `ListRepositories` pada protokol dan worker service.
    - `JobWizardViewModel` memuat repositori yang tersedia via `LoadRepositoriesAsync()` ke dalam koleksi `AvailableRepositories`.
    - `JobWizardDialog.xaml` menyajikan `ComboBox` repositori dengan tampilan nama, backend, dan endpoint aman (menggantikan input manual internal GUID ID).
    - Worker memvalidasi integritas `job.RepositoryId` di database sebelum menyimpan job (`REPO_NOT_FOUND`).
  - **R4-03 (Strict Enrollment Authorization & NTFS ACL Protection):**
    - IPC Server Named Pipe membatasi first-run owner enrollment hanya kepada identitas pengguna dengan hak Administrator atau Console Interactive.
    - Callback persistensi enrollment ditunggu secara sinkron sebelum memproses request berikutnya.
    - `DpapiCredentialVault.ApplyStrictDirectoryAcl` memutus warisan ACL (`preserveInheritance: false`) dan secara eksklusif memberikan hak kepada `SYSTEM`, `BuiltinAdministrators`, identitas proses lokal, dan `OwnerSid`.
    - ACL diterapkan pada folder `ProgramData/ResticDesktop/data` dan `vault`.
  - **R4-04 (Zero Remote Scan Analytics & Occurrence Aggregation):**
    - Recursive filesystem walk (`EnumerateFiles`) dihapus total dari handler `GetAnalytics`.
    - Ukuran repositori menggunakan cache `ObservedSizeBytes` atau status transparan "Belum diobservasi" / "Baseline belum tersedia".
    - Agregasi 30 hari dihitung dari kejadian terjadwal (`OccurrenceType.Scheduled`) dari store occurrences, menyajikan breakdown sukses, partial, failed, dan missed.
    - Durasi pekerjaan secara ketat menyaring fase backup saja (`OperationType.Backup && State == OperationState.Success`).
    - Binding dinamis UI pada `MainWindow.xaml` untuk header observasi dan indikator missed jobs.
  - **R4-05 (Longevity Rigor, Pinned Engine 0.19.1 & Mandatory Cloud Proof):**
    - Label pengujian soak diperbarui menjadi **Accelerated Cycle Regression PASS** (menghindari klaim keliru soak kalender 7 hari / reboot OS penuh).
    - Identitas engine pinned dicatat secara akurat sebagai **restic 0.19.1** (go1.26.4).
    - Nilai peak memory diselaraskan dengan bukti JSON riil (Run 1: 62.85 MB, Run 2: 69.79 MB).
    - Persyaratan validasi live cloud backend ditegaskan sebagai **MANDATORY** sebelum rilis G6 v1.0.0 Stable (kecuali PO mengubah PRD scope secara formal).
  - **R4-06 (Structured Rejection of Unsupported Commands):**
    - Penambahan validasi `ProtocolVersion == 1` di awal penerimaan request IPC.
    - Pemisahan `IpcCommands.Ping` dari blok default.
    - Perintah tidak dikenal ditolak secara terstruktur dengan `Accepted: false` dan `ErrorCode: "UNSUPPORTED_COMMAND"`.
- Pengujian otomatis: **58/58 xUnit tests PASS (0 failed, 0 skipped)**.
- Diagnostik independen: **11/11 skenario PASS (0 failed)**.
- Biner installer diperbarui: `dist/ResticDesktop_Setup_v1.0.0_x64.exe` (82.181.107 bytes, SHA256: `5F4F9D4E0AA0F7AE3814980464939369F1A6763C1C493394F7A6BC87A2527798`).
- Laporan evidensi komprehensif: `docs/evidence/AUDIT_REMEDIATION_REPORT_2026-11-16_R4.md` dan pembaruan `docs/evidence/G5_RELEASE_CANDIDATE_REPORT.md`.

## 1.0.0-rc2 — 16 November 2026 (Audit R3 Remediation)

- Penyelesaian seluruh 6 temuan audit R3 (`Audit_Progress_Restic_Desktop_2026-11-16_R3.md`):
  - **R3-01 (UI Workflows & Passphrase Input):**
    - Penambahan input `PasswordBox` untuk Passphrase Repositori dan Konfirmasi Passphrase pada `RepositoryWizardDialog.xaml` beserta penanganan event terproteksi pada code-behind.
    - Pembuatan dialog `JobWizardDialog.xaml` dan `JobWizardViewModel.cs` untuk pembuatan konfigurasi pekerjaan backup baru via `IpcCommands.SaveJob`.
    - Pembuatan dialog `RestoreJobDialog.xaml` dan `RestoreJobViewModel.cs` untuk browse snapshot dan restore out-of-place (RD-008) via `IpcCommands.ExecuteRestore`.
    - Penyingkiran total fallback penulisan lokal SQLite/vault dari UI (fail-closed security).
  - **R3-02 (First-Run Dynamic Owner Enrollment & DPAPI Safety):**
    - Named pipe IPC server kini mengizinkan identitas non-SYSTEM terautentikasi pertama untuk mengklaim peran Owner SID instalasi, memicu event callback `OnOwnerEnrolled` untuk memperbarui `installation.json` dan SQLite store secara persisten.
    - `DpapiCredentialVault` menggunakan scope `LocalMachine` dengan fallback `CurrentUser` dan melempar `CryptographicException` jika dekripsi gagal (mencegah penimpaan/wiping vault kosong).
  - **R3-03 (Scheduler Catch-up Multi-Day Lookback):**
    - `CheckAndTriggerScheduledJobsAsync` kini mengevaluasi seluruh jadwal terlewat dari batas revisi efektif (hingga 7 hari ke belakang) sampai hari ini.
    - Jadwal kemarin (<= 24 jam) saat worker hidup sebelum jadwal hari ini berhasil dipicu sebagai 1 run catch-up (`Pending`).
    - Jadwal > 24 jam dicatat secara persisten sebagai `OccurrenceStatus.Missed`.
  - **R3-04 (Local SMB Trial Labeling & Artifact Rigor):**
    - Pelabelan akurat sebagai **LOCAL SMB TRIAL (ENGINE & APPLICATION VERIFIED) — STATUS: PASS**.
    - Pemeliharaan dua bundel terpisah independen: `lab_nas_trial/run_01` dan `lab_nas_trial/run_02`.
    - Pengukuran `PeakMemoryMb` riil pada proses restic engine (Run 1: 69.93 MB, Run 2: 62.55 MB).
    - Status produksi Synology NAS dan VM104 tetap dikarantina dan berstatus PENDING alokasi hardware PO.
  - **R3-05 (Aggregated Analytics & Clamped Reporting Scope):**
    - `WeeklyReportGenerator` mengklem tanggal mulai ke tanggal efektif job (`Math.Max(rev.EffectiveFromUtc, periodStartUtc)`), mencegah penalti missed bagi job yang baru dibuat di tengah periode.
    - Penambahan IPC handler `GetAnalytics` dan `ListSnapshots` pada worker service.
    - Binding dinamis UI Analitik (`MainWindow.xaml`) ke kapasitas disk lokal C: dan statistik observasi repositori riil.
  - **R3-06 (Gate Rigor & Release Candidate):**
    - Seluruh test suite xUnit lulus: **54/54 passed, 0 failed, 0 skipped** (termasuk implementasi baru NFR-06 fault injection resilience dan NFR-07 soak & longevity simulation).
    - Program diagnostik mandiri: **8/8 skenario lulus (0 failed)**.
    - Pelaksanaan simulasi soak otomatis 7 hari (`scripts/run_soak_simulation.ps1`) dalam 2 putaran independen (`soak_run_01` dan `soak_run_02`), membuktikan 7 siklus sukses, 2 kali worker reboot, memori stabil bounded (~62 MB), dan 100% bitwise restore drill match.
- Biner rilis mandiri diperbarui: `dist/ResticDesktop_Setup_v1.0.0_x64.exe` (82.176.177 bytes, SHA256: `5D7108587F52646E0B6F37578D274C810C7CBE3ABAD3B0B15FCE3AADCF8B472B`).
- Penyusunan dokumen Gate G5: `docs/evidence/G5_RELEASE_CANDIDATE_REPORT.md`.

## 1.0.0-rc1 — 16 November 2026

- Penyelesaian seluruh 8 temuan audit R2 (`Audit_Progress_Restic_Desktop_2026-11-13_R2.md`):
  - R2-01: Constructor parameterless pada ViewModel WPF untuk composition root XAML.
  - R2-02: `EnsureOpenAsync` pada seluruh query/command SQLite store, eliminasi deadlock dengan `_initLock` terpisah.
  - R2-03: Persistensi `installation.json` untuk OwnerSid dan InstallationId; validasi token Named Pipe ACL mencakup OwnerSid, LocalSystemSid, dan Administrator group.
  - R2-04: Pemisahan penyimpanan passphrase repository (`pass_{repoId}`) dan kredensial backend (`cred_{repoId}`) pada DPAPI vault; decoding otomatis ke environment variables resmi engine.
  - R2-05: Pemetaan status operasi riil (string/integer enum), penggantian mock data dengan job riil dari worker, dan penanganan status gagal transparan.
  - R2-06: Konversi jam jadwal lokal ke UTC berbasis timezone, penanganan catch-up/missed 24 jam, dan `SemaphoreSlim` serialisasi eksekusi.
  - R2-07: Perbaikan wildcard cleanup mirror (`Latest.*` mengecualikan direktori aktif `Latest`); tracking generasi atomik di `latest_state.json`.
  - R2-08: Penutupan kontrak acceptance (retensi durasi dan klasifikasi exit 0 memanggil modul produksi); penambahan real-time streaming log ke disk; kalkulasi expected occurrences laporan mingguan berbasis ritme jadwal revisi (`daily`).
- Pengujian otomatis: 48/48 xUnit tests PASS (0 failed, 0 skipped) dan 5/5 skenario diagnostik auditor runtime PASS.
- Biner rilis mandiri: `dist/ResticDesktop_Setup_v1.0.0_x64.exe` (82,147,415 bytes, SHA256: `097A1B61B64785FF2AFFE3EDA4C9F2156C5EA5E2DC2268C992CEA19DD48EC1A7`).
- Pelaksanaan Gate G4 (NAS Read Trial): Berhasil mengeksekusi backup dan safe out-of-place restore share SMB `\\localhost\TESTSCAN` (7 berkas PDF, 442,734 bytes) ke repositori LAB terisolasi dengan 100% bitwise hash match, penegakan strictly read-only (0 bytes ditulis ke sumber), dan VM104 tetap terisolasi/dikarantina.

## 0.4 — 12 November 2026

- Nama aplikasi Restic Desktop disepakati pengguna dan diterapkan pada dokumen aktif serta contoh UI.
- Pilihan C# WPF dikonfirmasi setelah pembahasan Rust; detail runtime, worker, database, IPC dan platform gate tetap melalui ADR.
- Nama produk dihapus dari keputusan yang masih terbuka; detail identitas visual tetap menunggu review.
- Tidak ada implementasi, pengujian aplikasi, instalasi atau perubahan server/NAS.

## 0.3 — 12 November 2026

- Persetujuan pengguna untuk menu Analitik dicatat pada keputusan produk.
- Ditambahkan ANALYTICS_SPEC dan F-ANA-01..12: tiga grafik hasil backup harian, ukuran/pertumbuhan repository dan durasi pekerjaan.
- Definisi selected attempt per occurrence, manual/retry/missed, coverage, ukuran repository vs source/packed added, baseline/delta/gap dan duration exclusions diperjelas.
- Overview, Analytics dan Reports wajib menggunakan aggregator yang sama dan drill-down evidence.
- Visual baseline diperluas dengan layar Analitik; ditambahkan AC-042..044 dan AC-041 disesuaikan.
- Nilai PARTIAL pada fase BACKUP diperjelas agar klasifikasi exit 3 konsisten dengan requirement backup.
- Tidak ada implementasi atau pengujian aplikasi, instalasi maupun perubahan server/NAS.

## 0.2 — 12 November 2026

- Arahan pengguna tentang UI myBCA dan penolakan terhadap template AI ditambahkan sebagai keputusan desain.
- Referensi gambar resmi BCA ditelaah dari internet sesuai permintaan pengguna; sumber dan tanggal referensi dicatat.
- Ditambahkan UI_DESIGN_BRIEF: interpretasi visual untuk Windows, kandidat font, sistem ikon, token awal, state dan review tiga layar.
- Ditambahkan F-VIS-01..08, gate G0V, dan skenario AC-041.
- Detail font asli myBCA tidak diklaim terverifikasi. Font/palet/ukuran/ikon produk tetap usulan sampai baseline ditinjau.
- Scope backend, data source, restore, laptop-first dan deployment VM104 tidak berubah.
- Tidak ada implementasi atau pengujian aplikasi, instalasi, maupun perubahan server/NAS.

## 0.1 — 12 November 2026

- Draft pertama PRD produk umum native Windows dengan semua backend resmi Restic.
- Arsitektur usulan, alur UI, keputusan, 40 acceptance scenarios dan kontrak audit disusun.
- Seluruh requirement berstatus NOT_RUN; belum ada persetujuan baseline implementasi.
