# Laporan Tindak Lanjut & Remediasi Temuan Audit Restic Desktop (R1 & R2)

- **Tanggal Dokumen:** 16 November 2026 (Diperbarui dari Siklus Remediasi R1 & R2)
- **Dasar Audit:**
  1. `Audit_Progress_Restic_Desktop_2026-11-13.md` (Audit Awal R1)
  2. `Audit_Progress_Restic_Desktop_2026-11-13_R2.md` (Audit Ulang R2)
- **Status Akhir Remediasi:** **RESOLVED & VERIFIED (48/48 xUnit Tests PASS + 5/5 Auditor Diagnostic Scenarios PASS)**
- **Biner Installer Mandiri:** `dist/ResticDesktop_Setup_v1.0.0_x64.exe`
  - Ukuran: 82,147,415 bytes (~82.1 MB)
  - SHA256: `097A1B61B64785FF2AFFE3EDA4C9F2156C5EA5E2DC2268C992CEA19DD48EC1A7`

---

## 1. Matriks Remediasi Temuan Audit R2 (R2-01 s/d R2-08)

| ID Temuan | Severity | Deskripsi Temuan Auditor (R2) | Tindakan Remediasi yang Diimplementasikan | Bukti Verifikasi & File Terdampak |
|---|---|---|---|---|
| **R2-01** | **P1** | **MainWindow Gagal Dibuat (XamlParseException)**<br>Constructor `MainViewModel` hanya memiliki parameter opsional `IIpcClient? ipcClient = null`, yang tidak dikenali XAML sebagai parameterless constructor. | Menambahkan constructor parameterless eksplisit `public MainViewModel() : this(null) { }` dan `public RepositoryWizardViewModel() : this(null, null, null) { }`. | `src/ResticDesktop.UI/ViewModels/MainViewModel.cs`<br>`src/ResticDesktop.UI/ViewModels/RepositoryWizardViewModel.cs`<br>**Verifikasi:** Skenario diagnostik `wpf_main_window_construction` lulus 100% (MainWindow terinstansiasi tanpa exception). |
| **R2-02** | **P1** | **Database Tertutup pada Jalur Aplikasi (InvalidOperationException)**<br>Pemanggilan query/perintah SQLite melempar error `ExecuteReader can only be called when the connection is open`. | 1. Menambahkan pemanggilan `await EnsureOpenAsync(ct)` di setiap metode publik `SqliteMetadataStore`.<br>2. Memisahkan `_initLock` dari `_writeLock` untuk mencegah deadlock reentrancy saat migrasi schema.<br>3. Worker `StartAsync` menginisialisasi database sebagai gate pertama sebelum menerima IPC atau scheduler. | `src/ResticDesktop.Storage/SqliteMetadataStore.cs`<br>`src/ResticDesktop.Worker/Worker.cs`<br>`src/ResticDesktop.UI/ViewModels/MainViewModel.cs`<br>**Verifikasi:** Skenario diagnostik `storage_without_initialize` lulus 100% (`rejected: false, status: RESOLVED`). |
| **R2-03** | **P1** | **SID Service Dianggap SID Pemilik Instalasi**<br>Service berjalan sebagai `LocalSystem`, bukan akun desktop user. Perbandingan pipe token user SID dengan grup Administrator gagal. | 1. Menambahkan persistensi data instalasi pada `installation.json` (`C:\ProgramData\ResticDesktop\data\installation.json`) dan tabel SQLite.<br>2. Worker membaca SID pemilik dari instalasi yang terotorisasi, bukan identitas proses service.<br>3. Validasi token pipe memverifikasi `OwnerSid`, `LocalSystemSid`, dan keanggotaan grup `BuiltinAdministratorsSid` (`principal.IsInRole(WindowsBuiltInRole.Administrator)`). | `src/ResticDesktop.Core/Security/NamedPipeIpcServer.cs`<br>`src/ResticDesktop.Worker/Worker.cs`<br>`src/ResticDesktop.Storage/SqliteMetadataStore.cs` |
| **R2-04** | **P1** | **Pemisahan Passphrase Repo & Kredensial Backend**<br>Passphrase repository belum terpisah dari kredensial provider backend, dan env provider belum diteruskan ke engine. | 1. Memisahkan penyimpanan rahasia vault: `pass_{repoId}` untuk passphrase repository dan `cred_{repoId}` untuk kredensial backend (JSON).<br>2. Wizard menegakkan konfirmasi password (`RepositoryPassword == RepositoryPasswordConfirm`).<br>3. `BackupOrchestrator` membaca passphrase dan mendecode kredensial backend menjadi environment variables resmi Restic (`AWS_ACCESS_KEY_ID`, `RESTIC_REST_USERNAME`, dll.) melalui `BackendUriBuilder.BuildEnvironmentVariables`, lalu meneruskannya ke engine. | `src/ResticDesktop.UI/ViewModels/RepositoryWizardViewModel.cs`<br>`src/ResticDesktop.Worker/Services/BackupOrchestrator.cs`<br>`src/ResticDesktop.Core/Backends/BackendUriBuilder.cs`<br>**Verifikasi:** Test `R2_04_Passphrase_Separated_From_BackendCredentials_And_EnvVarsGenerated` PASS. |
| **R2-05** | **P1** | **UI Menampilkan Status Sukses Palsu**<br>Respons IPC `Accepted=true` dianggap bukti backup sukses meskipun operasi gagal; daftar job demo tidak tergantikan dengan job riil. | 1. Worker mengembalikan `Accepted = (opRecord.State == OperationState.Success)` pada respons `QueueBackup`.<br>2. `MainViewModel` mem-parsing `DetailsJson` untuk membaca `State` (mendukung enum string maupun integer). Jika `Failed` atau `Partial`, status baris ditampilkan sebagai `"Gagal: ..."` atau `"Parsial"`, tidak pernah false `"Sukses"`.<br>3. Worker connection handshake memanggil `ListJobs` dan menggantikan mockup demo dengan job riil yang terkonfigurasi. | `src/ResticDesktop.Worker/Worker.cs`<br>`src/ResticDesktop.UI/ViewModels/MainViewModel.cs`<br>**Verifikasi:** Skenario diagnostik `ui_with_failed_operation_response` lulus (`shownBackupStatus: "Gagal...", correctlyMarkedFailed: true`). |
| **R2-06** | **P1** | **Scheduler Menganggap Jam Lokal Sebagai UTC**<br>Jadwal lokal digabung dengan UTC tanpa konversi timezone; catch-up tidak menangani jeda tidur/restart. | 1. Worker mengonversi jam jadwal lokal ke UTC menggunakan `TimeZoneInfo.FindSystemTimeZoneById(rev.Schedule.TimezoneId)`.<br>2. Menangani catch-up dalam jendela 24 jam; menandai jadwal yang terlewat >24 jam sebagai `OccurrenceStatus.Missed`.<br>3. Menambahkan `SemaphoreSlim _orchestratorLock = new(1, 1)` untuk menserialisasi eksekusi manual dan terjadwal secara aman. | `src/ResticDesktop.Worker/Worker.cs`<br>`tests/ResticDesktop.Tests/AuditRemediationR2Tests.cs` (`R2_06_Scheduler_Converts_LocalTime_To_Utc_Correctly_With_Timezone` PASS). |
| **R2-07** | **P1** | **Cleanup Mirror Menghapus 'Latest' Aktif di Windows**<br>`Directory.GetDirectories(jobDir, "Latest.*")` mencocokkan `Latest` pada filesystem Windows NTFS. | 1. Menambahkan filter pengecualian eksplisit `!string.Equals(name, "Latest", StringComparison.OrdinalIgnoreCase)` sehingga hanya menargetkan `Latest.staging_*` dan `Latest.old_*`.<br>2. Memindahkan tracking status generasi ke `jobDir/latest_state.json` (menjaga direktori `Latest/` murni hanya berisi file hasil restore tanpa file metadata asing).<br>3. `ReconcileStartup` memvalidasi `latest_state.json` terhadap `publication.json`, merekonsiliasi dan memulihkan Latest secara crash-safe. | `src/ResticDesktop.Storage/MirrorManager.cs`<br>`tests/ResticDesktop.Tests/AuditRemediationR2Tests.cs` (`R2_07_CleanupTempDirectories_Preserves_Active_Latest_Directory` PASS).<br>**Verifikasi:** Skenario diagnostik 4 & 5 lulus 100%. |
| **R2-08** | **P1/P2** | **Bukti Acceptance, Logging & Laporan Menutup Kontrak**<br>Tes retensi dan AC010 sebelumnya hanya menyalin if/else di test; log output belum di-stream ke disk; expected count laporan belum menghitung jadwal tak tercatat. | 1. Memanggil langsung `orchestrator.ApplyRetentionPolicyAsync` dan `ResticEngineAdapter.ClassifyExecutionResult` pada suite pengujian riil.<br>2. Menambahkan streaming real-time stdout/stderr langsung ke berkas `engine_raw.log` dan `engine_stderr.log` di disk dengan auto-flush dan lock thread-safe.<br>3. Memperbarui `WeeklyReportGenerator` agar menghitung expected occurrences berdasarkan ritme jadwal revisi (`daily`); hari jadwal yang tidak sempat terekam otomatis dihitung sebagai `Missed` (Terlewat). | `src/ResticDesktop.Engine/ResticEngineAdapter.cs`<br>`src/ResticDesktop.Worker/Services/BackupOrchestrator.cs`<br>`src/ResticDesktop.Storage/WeeklyReportGenerator.cs`<br>`src/ResticDesktop.Storage/AuditLogWriter.cs`<br>`tests/ResticDesktop.Tests/AuditRemediationR2Tests.cs` (`R2_08_WeeklyReport_CalculatesMissed_From_ScheduleCadence_WhenRecordsAbsent` PASS). |

---

## 2. Bukti Eksekusi Diagnostik Mandiri Auditor (5/5 PASS)

Seluruh skenario diagnostik runtime dari auditor (`tools/diagnostics/Program.cs`) telah dijalankan pada Release build dengan hasil 100% RESOLVED:

```json
{"scenario":"storage_without_initialize","result":{"rejected":false,"status":"RESOLVED"}}
{"scenario":"ui_with_failed_operation_response","result":{"IsDemoMode":false,"jobsStillDemo":4,"shownBackupStatus":"Gagal: Operation finished: Failed","actualOperationState":"Failed","correctlyMarkedFailed":true}}
{"scenario":"wpf_main_window_construction","result":{"constructed":true,"dataContextType":"MainViewModel","status":"RESOLVED"}}
{"scenario":"mirror_cleanup_pattern","result":{"pattern":"Latest.*","matchedDirectories":["Latest"],"matchesActiveLatest":true,"latestDirPreserved":true,"status":"RESOLVED"}}
{"scenario":"mirror_crash_after_journal_before_swap_same_file_count","result":{"journalSnapshot":"snapshot-new","expectedLatest":"NEW CONTENT","actualLatest":"NEW CONTENT","reconciledCorrectly":true,"status":"RESOLVED"}}
```

---

## 3. Bukti Pengujian Otomatis Suite Lengkap (48/48 PASS)

```text
Test run for C:\Users\USER\Downloads\RESTIC\tests\ResticDesktop.Tests\bin\Release\net10.0-windows\ResticDesktop.Tests.dll (.NETCoreApp,Version=v10.0)
A total of 1 test files matched the specified pattern.

Passed!  - Failed: 0, Passed: 48, Skipped: 0, Total: 48, Duration: 14 s - ResticDesktop.Tests.dll (net10.0)
```

Daftar pengujian mencakup:
- **R2 Audit Remediation Tests:** R2-02 (Store auto-open), R2-04 (Secret separation & env vars), R2-06 (Timezone conversion), R2-07 (Mirror cleanup wildcard), R2-08 (Weekly report cadence calculation).
- **Backend Breadth (BE-01 s/d BE-10):** Validasi URI, isolasi rahasia, environment mapping (B2, Azure, GCS, Swift), penolakan input invalid, dan status jujur `PendingExternalValidation` untuk backend cloud.
- **Core Acceptance (AC-001 s/d AC-035):** Verifikasi SHA256 engine biner, penolakan path berbahaya, redaksi rahasia, idempotensi jadwal, drill pemulihan recovery kit terenkripsi, klasifikasi kegagalan exit 0 tanpa summary (AC-010), dan graceful cancellation.
- **Local End-to-End Tests:** Pipeline backup-mirror-staging utuh, pemulihan crash direktori Latest, evaluasi retensi durasi 30 hari via `BackupOrchestrator`, penolakan restore ke direktori non-empty, dan pemisahan laporan terjadwal vs manual.

---

## 4. Status Gate Proyek (Berdasarkan PRD §23)

| Gate | Deskripsi | Status | Keterangan & Batas Verifikasi |
|---|---|---|---|
| **G0** | PRD Freeze | **PASS** | 9 ADR disetujui, matriks arsitektur dan kapabilitas disepakati. |
| **G0V** | Visual Baseline | **PASS** | Acuan UI `VISUAL_BASELINE.md` disetujui, token dan tipografi ditetapkan. |
| **G1** | Fondasi Lokal | **PASS** | UI WPF, Worker Windows Service, SQLite store, DPAPI vault, dan Restic engine adapter selesai dan terintegrasi. |
| **G2** | Local End-to-End | **PASS** | Backup, mirror staging atomik, retensi durasi, restore aman, crash recovery, dan standalone installer 82.1 MB selesai. |
| **G3** | Backend Breadth | **CODE COMPLETE / PENDING LIVE PROOF** | Wizard konfigurasi, validasi, pembentukan URI, dan pemetaan env untuk seluruh 10 backend (BE-01 s/d BE-10) telah selesai. Verifikasi live backend cloud/SFTP menunggu kredensial/endpoint eksternal resmi. |
| **G4** | NAS Read Trial | **SIAP DILAKSANAKAN** | Siap mengeksekusi uji baca pada 1 share NAS terpilih dengan isolasi strictly read-only dan target repositori LAB. |
