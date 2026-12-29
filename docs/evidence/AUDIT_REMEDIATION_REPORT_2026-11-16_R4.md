# Laporan Remediasi Audit R4 — Restic Desktop

- **Tanggal Remediasi:** 16 November 2026
- **Dokumen Sumber Audit:** `C:/Users/USER/Documents/Codex/2026-09-25/h/outputs/Audit_Progress_Restic_Desktop_2026-11-16_R4.md`
- **Target Solusi:** `C:\Users\USER\Downloads\RESTIC\ResticDesktop.slnx`
- **Hasil Pengujian Otomatis:** **58/58 Passed (0 Failed, 0 Skipped)**
- **Hasil Pengujian Diagnostik:** **11/11 Passed (0 Failed)**
- **Paket Release Candidate:** `dist/ResticDesktop_Setup_v1.0.0_x64.exe` (v1.0.0-rc3, SHA256: `5F4F9D4E0AA0F7AE3814980464939369F1A6763C1C493394F7A6BC87A2527798`)

---

## 1. Ringkasan Eksekutif

Audit R4 mengidentifikasi 6 temuan (R4-01 sampai R4-06) yang berpusat pada:
1. Alur *Fresh Installation* di mana repositori baru disimpan tanpa inisialisasi engine sehingga backup pertama gagal.
2. Pemilih repositori pada wizard pembuatan job yang masih mengandalkan ID hardcoded/manual.
3. Hak akses Dynamic Owner Enrollment dan izin direktori vault DPAPI machine-scope.
4. Analitik yang melakukan recursive filesystem walking pada query UI serta definisi metrik durasi dan coverage.
5. Transparansi labeling pengujian soak (simulasi accelerated cycle vs kalender 7 hari) dan koreksi versi engine pinned (restic 0.19.1).
6. Penanganan perintah IPC tidak dikenal yang sebelumnya dilaporkan berhasil (`Accepted=true`).

Seluruh 6 temuan telah diselesaikan secara tuntas dan diverifikasi langsung melalui penambahan unit test dan skenario diagnostik independen yang mereplikasi tepat prosedur uji auditor.

---

## 2. Rincian Remediasi per Temuan

### R4-01 — P1 — Repository Baru Diinisialisasi Otomatis oleh Alur Aplikasi

- **Temuan Asal:** `RepositoryWizardViewModel` mengirim `SaveRepository`, dan worker menyimpan konfigurasi ke vault serta database SQLite tanpa memicu `restic init`. Akibatnya, backup pertama pada instalasi baru gagal karena repositori belum diinisialisasi di disk.
- **Tindakan Remediasi:**
  1. Pada [RepositoryWizardViewModel.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.UI/ViewModels/RepositoryWizardViewModel.cs), ditambahkan opsi radio button `InitializeNewRepository` (default: `true`) dan `AttachExistingRepository`. Flag `init_repository` dikirimkan dalam payload `IpcCommands.SaveRepository`.
  2. Pada [RepositoryWizardDialog.xaml](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.UI/Views/RepositoryWizardDialog.xaml), ditambahkan kontrol pemilihan mode repositori ("Inisialisasi Baru" vs "Hubungkan Repositori yang Sudah Ada").
  3. Pada [Worker.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Worker/Worker.cs), ditambahkan logika percabangan:
     - Jika `init_repository == true`: membuat direktori target (untuk backend lokal) dan memanggil `_engine.InitRepositoryAsync(endpointUri, password, resolvedEnvVars)`. Jika inisialisasi gagal, secret vault di-rollback dan worker mengembalikan `Accepted: false, ErrorCode: "REPO_INIT_FAILED"`.
     - Jika `init_repository == false`: memverifikasi repositori dengan memanggil `_engine.ListSnapshotsAsync(endpointUri, password, resolvedEnvVars)`. Jika verifikasi gagal, secret di-rollback dan mengembalikan `Accepted: false, ErrorCode: "REPO_ATTACH_FAILED"`.
     - Konfigurasi repositori hanya disimpan ke metadata store SQLite setelah inisialisasi atau verifikasi engine berhasil 100%.
- **Verifikasi:**
  - Ditambahkan tes unit xUnit `R4_01_Fresh_Repository_Initialized_By_App_Flow_And_First_Backup_Succeeds` pada [AuditRemediationR4Tests.cs](file:///c:/Users/USER/Downloads/RESTIC/tests/ResticDesktop.Tests/AuditRemediationR4Tests.cs).
  - Diagnostik `r4_fresh_ui_configuration_then_backup` menghasilkan: `repoSaved: true`, `repositoryInitialized: true` (berkas `config` tercipta di disk), `backupAccepted: true`, dan `operationState: "Success"`.

---

### R4-02 — P1 — Wizard Job Memuat Repositori yang Tersedia Secara Dinamis

- **Temuan Asal:** `JobWizardViewModel` mengasumsikan default `repo-lokal-01` dan meminta pengguna mengetik GUID ID target secara manual tanpa menampilkan repositori yang telah dibuat sebelumnya.
- **Tindakan Remediasi:**
  1. Ditambahkan perintah IPC baru `IpcCommands.ListRepositories = "ListRepositories"` pada [IpcProtocol.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Core/Ipc/IpcProtocol.cs).
  2. Pada [Worker.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Worker/Worker.cs), ditambahkan handler `case IpcCommands.ListRepositories:` yang mengembalikan seluruh repositori aktif dari `_store.ListRepositoriesAsync()`.
  3. Pada [JobWizardViewModel.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.UI/ViewModels/JobWizardViewModel.cs), ditambahkan koleksi `AvailableRepositories` berbasis model `RepositoryChoiceItem`. Saat inisialisasi atau pemilihan repositori, `LoadRepositoriesAsync()` memanggil `ListRepositories` via IPC dan secara otomatis memilih repositori pertama jika tersedia.
  4. Pada [JobWizardDialog.xaml](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.UI/Views/JobWizardDialog.xaml), kotak teks input ID digantikan dengan `ComboBox` yang menampilkan nama repositori, jenis backend, dan URI tujuan yang ramah pengguna.
  5. Pada [Worker.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Worker/Worker.cs) handler `SaveJob`, ditambahkan validasi integritas repositori: jika `job.RepositoryId` tidak ditemukan di database store, operasi ditolak dengan `Accepted: false, ErrorCode: "REPO_NOT_FOUND"`.
- **Verifikasi:**
  - Tes unit `R4_02_JobWizard_Loads_Available_Repositories_And_Worker_Rejects_Unknown_Repo` PASS.

---

### R4-03 — P1 — Otorisasi Enrollment & Strict NTFS ACL Direktori Vault/Data

- **Temuan Asal:** Named Pipe mengizinkan klien pertama melakukan enrollment owner tanpa pembatasan identitas proses, dan penyimpanan vault berlingkup `LocalMachine` memerlukan ACL NTFS yang ketat agar tidak dapat dibaca oleh pengguna non-privilese lain pada mesin yang sama.
- **Tindakan Remediasi:**
  1. Pada [NamedPipeIpcServer.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Worker/Ipc/NamedPipeIpcServer.cs), enrollment klien dibatasi hanya pada token Windows dengan privilese Administrator atau Local Interactive Console User (`InteractiveSid`).
  2. Callback persistensi enrollment `await OnOwnerEnrolled(clientUserSid)` dipanggil secara sinkron dan ditunggu penyelesaiannya sebelum perintah mutasi apa pun diterima.
  3. Pada [DpapiCredentialVault.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Storage/DpapiCredentialVault.cs), diimplementasikan method `ApplyStrictDirectoryAcl(directoryPath, ownerSid)` menggunakan `System.Security.AccessControl.DirectorySecurity`:
     - Memutus pewarisan dan membersihkan aturan warisan (`SetAccessRuleProtection(isProtected: true, preserveInheritance: false)`).
     - Memberikan hak `FullControl` eksplisit kepada `SYSTEM` (`S-1-5-18`) dan `BuiltinAdministrators` (`S-1-5-32-544`).
     - Memberikan hak `FullControl` kepada identitas proses lokal saat ini (memastikan proses worker/test dapat mengakses foldernya sendiri).
     - Memberikan hak `Modify` kepada akun pemilik (`OwnerSid`) yang terdaftar jika berbeda dari SYSTEM.
  4. Proteksi ACL ketat ini diterapkan pada direktori data `ProgramData/ResticDesktop/data` dan direktori vault `ProgramData/ResticDesktop/vault` saat inisialisasi worker dan saat pendaftaran owner baru.
- **Verifikasi:**
  - Seluruh operasi vault terproteksi ACL berhasil diuji tanpa regresi pada tes unit xUnit dan program diagnostik mandiri.

---

### R4-04 — P1/P2 — Eliminasi Remote Scan pada Analitik & Agregasi Berbasis Kejadian

- **Temuan Asal:** Handler `GetAnalytics` pada worker melakukan recursive `Directory.EnumerateFiles` saat observasi ukuran belum tersedia, yang dapat memicu full filesystem walk pada share remote UNC. Selain itu, agregasi metrik belum sepenuhnya berbasis occurrence dan durasi mencakup seluruh lifecycle operasi.
- **Tindakan Remediasi:**
  1. Pada [Worker.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Worker/Worker.cs), kode `Directory.EnumerateFiles("*", SearchOption.AllDirectories)` dihapus total.
  2. Ukuran repositori menggunakan nilai cache `ObservedSizeBytes` yang tersimpan pada `RepositoryConfig` atau observasi analitik terakhir. Jika belum pernah diobservasi, worker secara jujur mengembalikan `HasObservedSize = false`, `FormattedRepositorySize = "Belum diobservasi"`, dan `NetDeltaFormatted = "Baseline belum tersedia"`.
  3. Metrik keandalan pada periode 30 hari dihitung dari kejadian terjadwal (`OccurrenceType.Scheduled`) melalui `_store.ListOccurrencesAsync`, mengelompokkan secara terpisah `SuccessCount`, `PartialCount`, `FailedCount`, dan `MissedCount`.
  4. Rata-rata durasi backup secara spesifik menyaring operasi dengan `OperationType.Backup` dan `State == OperationState.Success`.
  5. Pada [MainViewModel.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.UI/ViewModels/MainViewModel.cs) dan [MainWindow.xaml](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.UI/MainWindow.xaml), header kartu diikat ke ringkasan dinamis (`RepositoryAnalyticsHeader` dan `DailyMissedSummary`).
- **Verifikasi:**
  - Tes unit `R4_04_Analytics_DoesNotScanFilesystem_And_Uses_Cached_Observations` PASS.

---

### R4-05 — P1 (Gate) — Transparansi Labeling Longevity, Versi Engine & Kewajiban Cloud Proof

- **Temuan Asal:** Laporan G5 menyebutkan simulasi 7 siklus singkat sebagai soak penuh, menuliskan versi engine 0.17.3 padahal biner aktual adalah 0.19.1, memiliki selisih angka peak memory pada tabel vs JSON, serta menyebut validasi cloud "opsional untuk G6".
- **Tindakan Remediasi:**
  1. Pada [G5_RELEASE_CANDIDATE_REPORT.md](file:///c:/Users/USER/Downloads/RESTIC/docs/evidence/G5_RELEASE_CANDIDATE_REPORT.md), label pengujian dikoreksi menjadi **Accelerated Cycle Regression PASS**. Diberikan penegasan transparan bahwa uji soak kalender 7 hari dan reboot OS fisik tetap berstatus terpisah pada staging environment.
  2. Versi engine pinned dikoreksi menjadi **restic 0.19.1** (compiled with go1.26.4 on windows/amd64), sesuai dengan biner resmi di `tools/engine/restic.exe`.
  3. Tabel memori diselaraskan dengan berkas bukti `lab_soak_trial/soak_results.json`: Run 1: 62.85 MB, Run 2: 69.79 MB.
  4. Status pembuktian cloud sebelum Gate G6 diperjelas: **MANDATORY** sebelum penandatanganan rilis stabil G6 v1.0.0, kecuali Product Owner secara formal mengubah cakupan PRD.
- **Verifikasi:**
  - Diagnostik `r4_engine_identity` memverifikasi integritas hash dan versi 0.19.1: PASS. Laporan diperbarui.

---

### R4-06 — P2 — Penolakan Perintah IPC Tidak Dikenal dengan Galat Terstruktur

- **Temuan Asal:** Default case pada handler IPC mengembalikan `Accepted=true` dan pesan sukses, sehingga perintah tidak dikenal tampak berhasil diterima.
- **Tindakan Remediasi:**
  1. Pada [Worker.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Worker/Worker.cs), ditambahkan validasi versi protokol pada awal pemrosesan `HandleIpcCommandAsync`:
     - Jika `request.ProtocolVersion != 1`, mengembalikan `Accepted: false, ErrorCode: "INVALID_PROTOCOL_VERSION"`.
  2. Kasus `case IpcCommands.Ping:` dipisahkan secara independen dari penanganan perintah lain.
  3. Blok `default:` diubah untuk menolak seluruh perintah yang tidak dikenali:
     - Mengembalikan `Accepted: false, ErrorCode: "UNSUPPORTED_COMMAND", Message: $"Perintah '{request.Command}' tidak didukung oleh worker service."`.
- **Verifikasi:**
  - Tes unit `R4_06_Worker_Rejects_Unsupported_Commands_With_Structured_Error` PASS.
  - Skenario diagnostik `r4_unsupported_command` menguji pengiriman perintah sintetis `"AuditUnsupportedCommand"` dan memverifikasi balasan `Accepted: false` serta `ErrorCode: "UNSUPPORTED_COMMAND"`.

---

## 3. Matriks Hasil Pengujian Komprehensif

| Kategori Pengujian | Target | Total Skenario | Hasil | Durasi |
|---|---|---|---|---|
| **Unit & Integration Suite (xUnit)** | `tests/ResticDesktop.Tests` | 58 | **58 PASS, 0 FAIL, 0 SKIPPED** | ~47 detik |
| **Independent Diagnostic Suite** | `tools/diagnostics/Program.cs` | 11 | **11 RESOLVED, 0 FAIL** | ~12 detik |
| **Installer Compilation (Inno Setup 6)** | `dist/ResticDesktop_Setup_v1.0.0_x64.exe` | 650 berkas | **PASS (ExitCode 0)** | 185 detik |
| **Release Binaries Build** | `ResticDesktop.slnx` (Release Mode) | 6 proyek | **0 Warning, 0 Error** | ~15 detik |

---

## 4. Status Menuju Gate G6 & Komitmen Keamanan

1. **Karantina Server VM104:** VM104 (`10.11.125.104`) tetap dalam status karantina absolut. Tidak ada lalu lintas jaringan atau sentuhan biner apa pun.
2. **Kesiapan Rilis v1.0.0-rc3:** Seluruh komponen fungsional (UI wizard, worker orchestration, named pipe security, DPAPI vault ACL, crash reconciliation mirror, catch-up scheduling, dan redaksi rahasia) telah lengkap dan teruji secara bitwise.
3. **Langkah Berikutnya:**
   - Menyediakan akses kredensial uji cloud non-produksi untuk eksekusi mandatory live proof G6.
   - Menjalankan continuous soak kalender pada VM staging mandiri.
   - Penandatanganan rilis stabil Gate G6 v1.0.0.
