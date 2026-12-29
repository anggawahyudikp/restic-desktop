# Laporan Penyelesaian Teknis & Matriks Traceability Akhir — Restic Desktop v1.0.0-rc10

- **Tanggal Penyelesaian:** 25 November 2026
- **Versi Paket Release Candidate:** `1.0.0-rc10` (.NET 10 LTS Self-Contained x64)
- **Paket Installer:** `dist/ResticDesktop_Setup_v1.0.0-rc10_x64.exe`
  - **Ukuran:** 82.484.562 bytes (~78,66 MiB)
  - **SHA256:** `1E87F74CAED92931A081DD4FE3F85B772EECEFDF7A9B4B3D870D1BD3F9E6A4A0`
- **Biner Engine Pinned:** `tools/engine/restic.exe` (`restic 0.19.1 compiled with go1.26.4 on windows/amd64`, SHA256: `B0DD1FD21EEA5D8FE1325F55F7118213C21F36DE8A261E04C0624A5AB9FD7830`)
- **Hasil Suite Uji Otomatis (xUnit):** **85 Passed, 0 Failed, 0 Skipped** (1.5102 min VSTest, 0 Warning(s), 0 Error(s))
- **Hasil Program Diagnostik Mandiri:** **20 Scenarios Verified** (exit code `0`)
- **Portabilitas Source Code:** **0** path pengembang ter-hardcode & **0** referensi IP karantina VM104 (`10.11.125.104`) pada `src/`, `tests/`, dan `tools/diagnostics/`.

---

## 1. Peningkatan Teknis Terbaru (rc9 → rc10: Audit 2026-11-25 Fixes)

1. **Preflight Benturan & Hak Tulis Impor Recovery Kit (`Worker.cs`, `DpapiCredentialVault.cs`):** Penolakan atomik `RECOVERY_KIT_CONFLICT` / `INVALID_RECOVERY_KEY` sebelum menyentuh Windows Vault atau SQLite ketika `RepositoryId` atau kunci kredensial bentrok dengan repository aktif, pemeriksaan strict ACL `VerifyWritable()`, dan rollback bila terjadi kegagalan penulisan parsial.
2. **Browse & Restore Snapshot Historis Pasca-Hapus Plan (`BackupOrchestrator.cs`, `Worker.cs`, `MainViewModel.cs`, `RestoreJobViewModel.cs`):** Snapshot milik Backup Plan yang telah dihapus tetap dapat difilter, dijelajahi file-nya (`ListSnapshotEntries`), dan dipulihkan (*out-of-place safe restore*) dengan resolusi `RepositoryId` + `recordedSnap.Paths` guard.
3. **Pemisahan Label Rilis (`installer/ResticDesktop.iss`):** Paket terbaru dilabeli secara terpisah sebagai **`1.0.0-rc10`** (`ResticDesktop_Setup_v1.0.0-rc10_x64.exe`).

## 2. Peningkatan Baseline Sebelumnya (rc8 → rc9: Recovery Kit UI, Safe Delete, Multi-Folder/Excludes, Theme & Tray Integration)

1. **Recovery Kit Export/Import & Password Copy (`RecoveryKitDialog.xaml`, `RecoveryKitViewModel.cs`, `Worker.cs`, `QuickSetupDialog`, `RepositoryWizardDialog`):** Dialog ekspor/impor `.rkit` terenkripsi AES-256-GCM yang memulihkan kunci DPAPI dan record repositori secara *fail-closed*, plus tombol 1-klik salin password.
2. **Safe Delete Lifecycle (`SqliteMetadataStore.cs`, `Worker.cs`, `MainViewModel.cs`):** Penghapusan jadwal Backup Plan (`DeleteJob`, fail-closed `JOB_IN_USE`) dan pelepasan Storage Location (`DeleteRepository`, fail-closed `REPO_IN_USE`) dengan konfirmasi pengguna tanpa menyentuh file snapshot/backup di disk/cloud.
3. **Multi-Folder Sources, Excludes, Restore Plan Filter & Skala Sumbu Grafik (`JobWizardViewModel.cs`, `UiFriendlyHelpers.cs`, `MainViewModel.cs`, `MainWindow.xaml`):** Mendukung folder tambahan dan prasetel exclude, filter dropdown Backup Plan + pencarian di *Restore Files*, label skala sumbu Y & tick sumbu X pada grafik, progres sibuk global (`IsBusyOperation`), auto-refresh `15s`, tombol cepat banner offline (`Try Reconnect`, `Open Services`), single-instance `Mutex`, tray Win32 `Shell_NotifyIconW`, `F5`/`Ctrl+R`, serta **Light/Dark Theme switch persisten** (`ThemeManager.cs` — menuntaskan `F-UI-02` menjadi **PASS**).

## 2. Peningkatan Baseline Sebelumnya (rc7 → rc8: Clean Native Light Desktop Aesthetic)

1. **Anti-Template Visual Hierarchy (`Themes/MyBcaTheme.xaml`, `MainWindow.xaml`, `Converters.cs`):** Sidebar ringan `#F4F6F9` + garis pembatas `1px`, kanvas `#FFFFFF`, aksen Cobalt tunggal `#1D4ED8`, zero `DropShadowEffect`, penghapusan hero banner & 4 kartu KPI berulang menjadi 1-row *Protection Status Strip*, status dot tenang menggantikan pil warna-warni, serta tombol `Cancel` yang hanya tampil saat `IsRunning == true`.
2. **Native Modal Dialogs & Charts (`QuickSetupDialog.xaml`, `JobWizardDialog.xaml`, `RepositoryWizardDialog.xaml`, `RestoreJobDialog.xaml`):** Header putih datar berbatas hairline `1px` tanpa banner gradien/ALL CAPS, pembagian form bergaris tipis tanpa kotak bershadow bertumpuk, dan garis bantu horizontal pada grafik analitik.

## 2. Peningkatan Baseline Sebelumnya (rc6 → rc7: Beginner-Friendly UX, 3-Step Onboarding & 1-Page Quick Setup)

1. **Everyday Labels & Progressive Disclosure (`MainWindow.xaml`, Wizards):** Navigasi & kopian antarmuka disederhanakan (*Home*, *Backup Plans*, *Storage Locations*, *Restore Files*, *Reports & Trends*, *History*) sambil mempertahankan rincian teknis (`Job ID`, `Repository ID`, `Timezone ID`, `Mirror Staging`, `Sanitized Address`, `Capabilities`) di balik panel `<Expander>` terlipat dan tooltips.
2. **3-Step Onboarding & Quick Setup (`QuickSetupDialog.xaml`, `QuickSetupViewModel.cs`, `MainViewModel.cs`):** Kartu *Getting Started* 3 langkah di halaman *Home*, `QuickSetupDialog` 1 halaman (`UiFriendlyHelpers.CreateBackupJobPayload`), generator kata sandi aman (`GenerateReadablePassphrase`), pembersihan otomatis baris demo `[LAB]` saat terhubung ke Worker kosong, pemilih jadwal/retensi dropdown, serta subfolder restore berstempel waktu (`Auto Safe Folder` + `Open Restored Folder`).

## 2. Peningkatan Baseline Sebelumnya (rc5 → rc6: myBCA-Inspired UI/UX Overhaul & Full English)

1. **Design System Pure WPF (`Themes/MyBcaTheme.xaml`, `Themes/Icons.xaml`, `Assets/ResticDesktop.ico`, `Assets/ResticLogo.png`):** Gradient Left Navigation Sidebar (`#052E54 -> #0B5A9D`), kanvas `#F2F6FA`, 6 workspace terdedikasi (*Overview*, *Backup Jobs*, *Repositories*, *Snapshots & Restore*, *Analytics & Reports*, *Activity & Audit Logs*), logo/ikon multi-resolusi di taskbar/window/installer, ikon vektor XAML tanpa emoji, badge status pill, toggle switches, dan backend tiles 2-kolom pada `RepositoryWizardDialog.xaml`.
2. **100% Full English Localization:** Seluruh XAML, ViewModel, `BackendConfigs`, `NamedPipeIpcClient`, `NamedPipeIpcServer`, Worker IPC, Orchestrator, `PathValidator`, `BackendUriBuilder`, `BackendWizardService`, `ResticEngineAdapter`, `DpapiCredentialVault`, `MirrorManager`, `RecoveryKitManager`, status proyeksi `AnalyticsAggregator`, dan ekspor TXT/JSON `WeeklyReportGenerator` (`0` string literal bahasa Indonesia tersisa di `src/`).
3. **Interactive Snapshot Browser & Extended Job/Repo Management:** Penambahan `IpcCommands.ListJobRevisions`, `ListOperations`, `ListSnapshotEntries`, `ResticEngineAdapter.ListSnapshotFilesAsync`, dan `SnapshotTreeHelper.cs` (tree checkbox kaskade) beserta kontrol edit/pause/resume job, search filter, check metadata/subset, preview/commit cleanup, dan activity log viewer. diverifikasi di [UiOverhaulTests.cs](file:///c:/Users/USER/Downloads/RESTIC/tests/ResticDesktop.Tests/UiOverhaulTests.cs) dan skenario diagnostik #20.

## 2. Peningkatan Teknis Baseline Sebelumnya (rc4 → rc5 & Remediasi R6)

Lihat detail matriks perbaikan R6-01 s/d R6-05 pada [AUDIT_REMEDIATION_REPORT_2026-11-23_R6.md](file:///c:/Users/USER/Downloads/RESTIC/docs/evidence/AUDIT_REMEDIATION_REPORT_2026-11-23_R6.md). Ringkasan:
1. Pemetaan subtree/subset out-of-place restore (`BackupOrchestrator.ExecuteRestoreJobAsync`, `RestoreJobViewModel`, `RestoreJobDialog.xaml`) menghindari error timestamp ancestor OS seperti `C\Users` sambil mempertahankan seluruh error exit code secara jujur.
2. Idempotensi transaksional atomik lintas request konkuren & pemulihan crash (`SqliteMetadataStore` v3 `ipc_idempotency`, `Worker.HandleIpcCommandAsync`, `PerformStartupReconciliationAsync`, canonical payload SHA256 hashing).
3. Penyatuan sumber kebenaran jadwal/revisi (`AnalyticsAggregator.BuildUnifiedScheduledItemsForJob` + `WeeklyReportGenerator` sebagai proyeksi) dan validasi kesesuaian `QuantityType` + `Method` pada delta ukuran repositori.
4. Penegakan fail-closed ACL pada `DpapiCredentialVault` tanpa silent `catch { }` dan propagasi error `ACL_ENFORCEMENT_FAILED`.

## 3. Peningkatan Teknis Baseline Sebelumnya (rc3 → rc4)

1. **Data-Driven Analytics & Overview Penuh (`ANALYTICS_SPEC.md`):**
   - Dibangun kelas agregator tunggal [AnalyticsAggregator.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Storage/AnalyticsAggregator.cs) yang digunakan bersama oleh Worker (`GetOverview`, `GetAnalytics`), `WeeklyReportGenerator` (`ExportReport`), dan UI (`MainWindow.xaml` + `MainViewModel.cs`).
   - Seluruh elemen statis demo pada tab Analitik `MainWindow.xaml` (30 bar statis Grafik 1 dan 3 job statis Grafik 3) digantikan oleh `ItemsControl` terikat data: `DailyOutcomeBars`, `SizeObservationBars`, `JobDurationBars`, dan `AnalyticsEvidenceRows` (Tabel Bukti di bawah grafik).
   - Filter interaktif (`7 Hari`/`30 Hari`, `Repository`, `Zona Waktu`, toggle `Fase BACKUP` vs `Seluruh Pekerjaan`) memicu query real-time ke cache proyeksi SQLite tanpa memicu filesystem scan remote.
   - Ukuran repositori lokal (`REPOSITORY_FILE_LENGTH_BYTES`) diamati di latar belakang pasca-init, pasca-backup, dan pasca-cleanup (menghasilkan delta bertanda yang sah, termasuk delta negatif setelah prune).
   - Card 1–3 pada tab Overview (termasuk `LongestRpoSummary` dengan ambang tepat 24 jam tanpa grace tersembunyi) serta setiap baris pekerjaan kini diproyeksikan langsung dari status dan fase operasi aktual.
   - `ExportWeeklyReportAsync` tidak lagi mengakses SQLite/Program Files dari UI: delegasi penuh melalui IPC `IpcCommands.ExportReport` dan `IpcCommands.ExportDiagnostics`.

2. **Keamanan IPC Named Pipe, Pre-Enrollment Barrier & DPAPI Vault Hardening:**
   - [NamedPipeIpcServer.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Worker/Ipc/NamedPipeIpcServer.cs) membaca envelope sebelum menjalankan OS token impersonation (`RunAsClient`), memproses koneksi secara konkuren (`CancelOperation` dan `Ping` tidak terblokir selama `QueueBackup`), menolak perintah mutasi sebelum `OwnerSid` di-enroll secara eksplisit (`OWNER_NOT_ENROLLED`), dan menggagalkan proses (*fail-closed*) apabila persistensi owner gagal (`ENROLLMENT_PERSISTENCE_FAILED`).
   - Dihilangkan seluruh *flush-on-dispose* bug (`Pipe is broken`) pada [NamedPipeIpcClient.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Core/Ipc/NamedPipeIpcClient.cs) dan server.
   - [DpapiCredentialVault.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Storage/DpapiCredentialVault.cs) melakukan migrasi eksplisit blob DPAPI `CurrentUser` lama ke `LocalMachine` (`MigrateLegacyScopeIfNeeded`) dengan penanda `vault.scope` serta ACL NTFS ketat (memutus inheritance; hanya mengizinkan `SYSTEM`, `BuiltinAdministrators`, identitas host, dan `OwnerSid`).
   - Perbaikan konstruksi jalur vault di [Program.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Worker/Program.cs) (sekarang melewati `vaultDir` langsung dan menggunakan `ResticEngineAdapter.ResolveBundledEnginePath()` secara portabel).

3. **Kelengkapan Kontrak Perintah Worker, Idempotensi Persisten, Migrasi DB v2, & Penjadwalan:**
   - [SqliteMetadataStore.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Storage/SqliteMetadataStore.cs) memperbaiki seluruh parsing timestamp ISO-8601 (`ParseUtc` dengan `DateTimeStyles.RoundtripKind` agar tidak bergeser ke zona waktu lokal) serta menerapkan migrasi skema `v1 -> v2` (`ipc_idempotency`, `cleanup_plans`).
   - Seluruh perintah yang dideklarasikan pada [IpcProtocol.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Core/Ipc/IpcProtocol.cs) kini ditangani di [Worker.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Worker/Worker.cs): `EnrollOwner`, `CancelOperation` (berbasis `CancellationTokenSource` per operasi), `CreateRestorePlan`, `TestConnection`, `PreviewCleanup`, `CommitCleanup`, `CheckRepository`, `ExportReport`, `ExportDiagnostics`, selain handler inti.
   - Validasi idempotency key persisten mencegah duplikasi operasi/snapshot saat retry IPC bahkan setelah worker restart (`AC-003`).
   - Klasifikasi pembatalan (`OperationState.Cancelled` & `OccurrenceStatus.Cancelled`) pada [BackupOrchestrator.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Worker/Services/BackupOrchestrator.cs) dan validasi jalur volume/existing-repo pada [PathValidator.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Core/Security/PathValidator.cs).
   - Penjadwalan persisten melanjutkan antrean `Pending` yang tertunda pasca-restart bila masih dalam jendela catch-up 24 jam.

---

## 4. Matriks Acceptance Criteria (AC-001 s/d AC-044)

| Kelompok AC | Cakupan | Bukti Uji & Lokasi Kode | Status |
|---|---|---|---|
| **AC-001, AC-034, AC-035, AC-040** | Paket installer, migrasi schema v1→v2, uninstall preserve policy, recovery kit AES-GCM, pinning restic 0.19.1 | `installer/ResticDesktop.iss`, `RecoveryKitManager.cs`, `CoreAcceptanceTests`, `FinalAcceptanceTests.AC034` (live elevated setup/uninstall di host target menunggu staging host) | **PACKAGE_AND_CODE_PASS / HOST_INSTALL_PENDING** |
| **AC-002, AC-012, AC-013** | Layanan background mandiri, catch-up 24h, missed >24h, timezone/UTC ISO roundtrip, restart queue resume | `Worker.cs`, `AuditRemediationR3Tests.R3_03`, Diagnostik #6 | **PASS** |
| **AC-003** | Serialisasi antrean & idempotency key persisten lintas IPC pipe dan worker restart | `SqliteMetadataStore`, `Worker.cs`, `FinalAcceptanceTests.AC003`, Diagnostik #12 | **PASS** |
| **AC-004, AC-005, AC-006, AC-007, AC-008** | Backup riil pertama & kedua (file tambah/ubah/hapus/Unicode), allow_empty, overlap & missing-volume/existing-repo protection | `BackupOrchestrator.cs`, `PathValidator.cs`, `CoreAcceptanceTests`, `AuditRemediationR4Tests`, `FinalAcceptanceTests.R4_01_EdgeCases` | **PASS** |
| **AC-009, AC-010, AC-011** | Klasifikasi Exit 3 Partial, Exit 0 tanpa summary -> Failed, bounded RAM 5MB streaming stderr/stdout ke disk | `ResticEngineAdapter.cs`, `CoreAcceptanceTests`, `AuditRemediationR2Tests` | **PASS** |
| **AC-014, BE-01..BE-10** | Wizard 10 backend, secret redaction, SMB read-only trial (`run_01`, `run_02`), test connection aman | `BackendBreadthTests`, `scripts/run_g4_nas_trial.ps1` (Cloud live & Synology NAS fisik menunggu akun & hardware PO) | **LOCAL_SMB_PASS / CLOUD_AND_NAS_PENDING** |
| **AC-015, AC-016** | Cancel per-operation via `CancelOperation` IPC, startup crash/interruption reconciliation | `BackupOrchestrator.cs`, `Worker.CancelOperation`, `SoakAndLongevityTests` | **PASS** |
| **AC-017, AC-018, AC-019** | Browse snapshot, preview restore plan, out-of-place non-empty reject, traversal/system/reparse block, bitwise restore verify | `RestoreJobViewModel.cs`, `PathValidator.cs`, `LocalEndToEndTests`, `CoreAcceptanceTests` | **PASS** |
| **AC-020, AC-021, AC-022** | Mirror generation staging, ownership marker, wildcard cleanup safe (`Latest.*` guard), crash journal recovery | `MirrorManager.cs`, `AuditRemediationR2Tests`, `LocalEndToEndTests`, Diagnostik #4 & #5 | **PASS** |
| **AC-023 s/d AC-027** | Retensi `keep-within` 30d, unmanaged safe, preview/commit cleanup plan, ambang keselamatan >50% hold, append-only guard, `restic check` | `BackupOrchestrator.PreviewRetentionPolicyAsync`, `Worker.CommitCleanup`, `CheckRepository`, `FinalAcceptanceTests` | **PASS** |
| **AC-028, AC-029** | Audit log JSONL/TXT/SHA256, laporan mingguan clamped ke tanggal efektif & manual dipisah dari scheduled | `AuditLogWriter.cs`, `WeeklyReportGenerator.cs`, `AuditRemediationR2Tests`, `R3_05`, Diagnostik #8 | **PASS** |
| **AC-030** | RPO 24 jam eksak tanpa toleransi tersembunyi, `NO_BACKUP` saat snapshot kosong | `AnalyticsAggregator.ComputeAsync`, `MainViewModel.RpoStatus` | **PASS** |
| **AC-031, AC-032, AC-033** | Named Pipe OS impersonation ACL, pre-enrollment barrier (`OWNER_NOT_ENROLLED`), Strict NTFS ACL (`data` & `vault`), migrasi scope DPAPI, zero secret leak | `NamedPipeIpcServer.cs`, `DpapiCredentialVault.cs`, `SecretRedactor.cs`, `FinalAcceptanceTests.AC001_AC031`, `AC033`, Diagnostik #14 | **PASS** |
| **AC-036, AC-037, AC-039** | Zero remote full scan saat buka UI, portabilitas kode (`0` hardcoded dev paths/IPs), karantina mutlak VM104 | `AnalyticsAggregator.cs`, `ResticEngineAdapter.ResolveBundledEnginePath`, pemeriksaan statis `src/` & `tests/` | **PASS** |
| **AC-038 (NFR-06/07)** | Fault injection + regresi multi-siklus (7 siklus percepatan, 2 simulasi restart worker, bitwise hash match) | `SoakAndLongevityTests`, `scripts/run_soak_simulation.ps1` | **ACCELERATED_PASS / CALENDAR_SOAK_PENDING** |
| **AC-041 s/d AC-044** | Analitik 3 grafik data-bound + tabel bukti + konsistensi Overview/Analytics/Reports + fixture adversarial | `AnalyticsAggregator.cs`, `MainWindow.xaml`, `MainViewModel.cs`, `FinalAcceptanceTests.AC042_AC043_AC044`, Diagnostik #13 | **PASS** |

---

## 4. Batasan Eksternal Sebelum Produksi (Gate G6 / G7)

Sesuai komitmen kejujuran pelaporan (*no fabricated proof*), komponen perangkat lunak telah tuntas dibangun dan terverifikasi lokal secara menyeluruh; empat tahapan operasional eksternal tetap menunggu infrastruktur/izin dari Product Owner:

1. **Bukti Live Cloud Backend (Mandatory untuk Gate G6 Stable):** Penyediaan kredensial sandbox bucket/container non-produksi (S3, B2, Azure Blob, GCS, Swift, atau SFTP/REST) untuk eksekusi uji integrasi live endpoint.
2. **Uji Read-Only Hardware Synology NAS Fisik:** Penjadwalan akses baca-saja ke share NAS Synology fisik yang ditetapkan administrator.
3. **Host Staging Soak Kalender 7 Hari & Lifecycle Installer OS:** Pemasangan installer secara elevated pada mesin staging bersih untuk menjalankan service terus-menerus selama $\ge 7$ hari kalender dengan $\ge 2$ reboot OS fisik serta validasi upgrade/uninstall.
4. **Karantina Mutlak VM104 (`10.11.125.104`):** Tetap diisolasi total dan tidak disentuh hingga seluruh gerbang G6 disahkan oleh pemilik produk.
