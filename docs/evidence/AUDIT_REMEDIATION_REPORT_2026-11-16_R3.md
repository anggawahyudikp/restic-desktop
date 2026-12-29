# Laporan Remediasi Audit Progress Restic Desktop — R3

**Tanggal:** 16 November 2026  
**Referensi Audit:** `/C:/Users/USER/Documents/Codex/2026-09-25/h/outputs/Audit_Progress_Restic_Desktop_2026-11-16_R3.md`  
**Target Codebase:** `C:\Users\USER\Downloads\RESTIC`  
**Status Keseluruhan:** **6/6 Temuan (R3-01 s/d R3-06) Telah Diperbaiki dan Diverifikasi Penuh (52/52 Tes xUnit PASS, 8/8 Diagnostik PASS, Build Release 0 Warning 0 Error)**

---

## Ringkasan Eksekutif Remediasi

| Kode Temuan | Prioritas | Deskripsi Temuan Audit | Tindakan Remediasi | Status |
|---|---|---|---|:---:|
| **R3-01** | **P1** | Form repository belum memiliki input passphrase yang diwajibkan; Belum ada alur UI pembuatan job dan restore snapshot. | 1. Menambahkan input PasswordBox passphrase & konfirmasi pada `RepositoryWizardDialog.xaml` + code-behind.<br>2. Membuat `JobWizardDialog.xaml` & `JobWizardViewModel.cs` untuk pembuatan job via `SaveJob` IPC.<br>3. Membuat `RestoreJobDialog.xaml` & `RestoreJobViewModel.cs` untuk browsing snapshot & safe restore out-of-place via `ExecuteRestore` IPC.<br>4. Menghapus seluruh fallback penulisan lokal SQLite/vault dari UI (fail-closed murni). | **RESOLVED** |
| **R3-02** | **P1** | First-run owner enrollment dan fallback penulisan vault untuk Windows Service SYSTEM. | 1. Implementasi dynamic owner enrollment pada `NamedPipeIpcServer`: klien pertama non-SYSTEM yang terverifikasi mengklaim owner SID dan memicu callback `OnOwnerEnrolled`.<br>2. `Worker.cs` menangani callback dan mengupdate `installation.json` serta tabel metadata SQLite secara persisten.<br>3. `DpapiCredentialVault` menggunakan `DataProtectionScope.LocalMachine` (fallback `CurrentUser`) dan melempar `CryptographicException` jika dekripsi gagal (mencegah penimpaan/wiping vault kosong). | **RESOLVED** |
| **R3-03** | **P1** | Scheduler melewatkan jadwal kemarin (catch-up hilang jika worker hidup sebelum jadwal hari ini). | 1. Memperbarui `CheckAndTriggerScheduledJobsAsync` di `Worker.cs` dengan evaluasi multi-hari loop (hingga 7 hari ke belakang atau batas revisi efektif) ke `localNow.Date`.<br>2. Jika `nowUtc >= scheduledUtc` dan belum ada record di SQLite:<br>- Usia `<= 24 jam`: memicu 1 catch-up execution dan mencatat occurrence `Pending`.<br>- Usia `> 24 jam`: mencatat occurrence secara persisten sebagai `OccurrenceStatus.Missed`.<br>3. Menambahkan pengujian regresi unit & diagnostik yang membuktikan jadwal kemarin (usia 14.25 jam) berhasil dibuat dan dipicu. | **RESOLVED** |
| **R3-04** | **P1** | Pelabelan uji NAS dan retensi artefak local SMB trial. | 1. Mengubah label hasil menjadi **LOCAL SMB TRIAL (ENGINE & APPLICATION VERIFIED) — STATUS: PASS**.<br>2. Mempertahankan bundel terpisah independen: `lab_nas_trial/run_01` dan `lab_nas_trial/run_02` (lengkap dengan log, repo, snapshot, restore staging, dan manifest JSON).<br>3. Memperbaiki pengukuran `PeakMemoryMb` proses restic secara riil (Run 1: 69.93 MB, Run 2: 62.55 MB).<br>4. Secara eksplisit mendokumentasikan bahwa pengujian Synology NAS fisik & VM104 tetap dikarantina dan PENDING alokasi PO. | **RESOLVED** |
| **R3-05** | **P1/P2** | Analitik dan laporan mingguan belum berbasis histori & revisi efektif. | 1. Memperbarui `WeeklyReportGenerator.cs` agar `expectedDays` diklem ke `Math.Max(rev.EffectiveFromUtc, periodStartUtc)` sehingga job baru tidak dipenalti untuk hari sebelum dibuat.<br>2. Menambahkan handler IPC `GetAnalytics` dan `ListSnapshots` pada worker service.<br>3. Mengikat UI Analitik (`MainWindow.xaml` dan `MainViewModel.cs`) ke data analitik dinamis (kapasitas lokal riil C:, observasi repositori, hitungan sukses/parsial/gagal 30 hari). | **RESOLVED** |
| **R3-06** | **P1** | Rigor gate definitions, pelaporan status jujur, dan release packaging. | 1. Dokumentasi status gate yang transparan: G1 (PASS), G2 (PASS), G3 (10 Backend Models Complete; Live Cloud Backends Pending PO Credentials), G4 (Local SMB Trial PASS; Production Synology Pending PO Hardware), G5-G7 (Pending & Quarantined).<br>2. Menjalankan ulang 52/52 tes xUnit dan 8/8 skenario diagnostik mandiri.<br>3. Re-build dan package standalone installer `dist/ResticDesktop_Setup_v1.0.0_x64.exe`. | **RESOLVED** |

---

## Detail Verifikasi per Temuan

### 1. R3-01: UI Repository Passphrase & Job/Restore Flow
- `RepositoryWizardDialog.xaml` kini menyediakan dua input `PasswordBox`: passphrase repositori dan konfirmasi passphrase.
- Validasi form memeriksa keberadaan dan kecocokan passphrase sebelum mengirimkan perintah `IpcCommands.SaveRepository`.
- Dialog baru `JobWizardDialog` memungkinkan operator mengatur nama pekerjaan, direktori sumber (lokal atau SMB), repository target, jadwal harian (HH:mm:ss), durasi retensi, dan mirror staging.
- Dialog baru `RestoreJobDialog` mengambil daftar snapshot aktual via IPC `ListSnapshots`, menampilkan ID, waktu, ukuran, dan path, serta memungkinkan operator memilih direktori target pemulihan aman out-of-place (RD-008).
- UI tidak lagi memiliki fallback penulisan lokal: bila service worker mati atau IPC menolak, operasi gagal secara aman (fail-closed).

### 2. R3-02: First-Run Dynamic Owner Enrollment
- `NamedPipeIpcServer` memeriksa identitas pemanggil: bila `OwnerSid` masih default `S-1-5-18` (SYSTEM) dan pemanggil adalah akun Windows terautentikasi non-SYSTEM, pipe server mengklaim SID tersebut sebagai pemilik instalasi dan memicu event `OnOwnerEnrolled`.
- `Worker.cs` menangani event ini dengan mengupdate record `InstallationInfo` di tabel metadata SQLite dan file `installation.json`. Koneksi berikutnya dari SID lain yang bukan Owner/Admin akan ditolak dengan kode `UNAUTHORIZED_CLIENT_SID`.
- `DpapiCredentialVault` melindungi berkas vault dengan DPAPI `LocalMachine` (sehingga service LocalSystem dan UI interaktif pengguna dapat saling membaca dengan aman berdasarkan ACL direktori). Kegagalan dekripsi melempar `CryptographicException` dan tidak pernah mengembalikan dictionary kosong.

### 3. R3-03: Scheduler Multi-Day Lookback & Catch-Up Policy
- `Worker.CheckAndTriggerScheduledJobsAsync` menghitung tanggal evaluasi dari `minDate` (hingga 7 hari ke belakang atau `EffectiveFromUtc`) sampai hari ini (`localNow.Date`).
- Setiap jadwal yang jatuh pada rentang tersebut dan belum tercatat di SQLite diperiksa:
  - Jika usia `<= 24 jam`: dibuat sebagai occurrence berstatus `Pending` dan memicu catch-up execution.
  - Jika usia `> 24 jam`: dibuat sebagai occurrence berstatus `Missed` (ADR-007).
- Terverifikasi pada pengujian regresi:
  - Skenario auditor: Worker restart pada pagi hari (10:45) sebelum jadwal hari ini (20:30).
  - Jadwal kemarin (20:30 UTC, usia 8.5 s/d 14 jam) berhasil dievaluasi dan dicatat sebagai `Pending` (catch-up).
  - Jadwal 2 hari lalu (usia 32.5 jam) berhasil dicatat sebagai `Missed`.

### 4. R3-04: Local SMB Trial (Engine & Application Verified)
- Script `scripts/run_g4_nas_trial.ps1` telah diperbarui dengan opsi `-RunId "run_01"` dan `"run_02"`.
- Kedua direktori putaran `lab_nas_trial/run_01` dan `lab_nas_trial/run_02` dipertahankan secara utuh dan terpisah.
- `PeakMemoryMb` diukur secara riil dari working set proses engine:
  - Run 01: `69.93 MB`, Durasi: `1.08 s`, Snapshot: `aa6e1be1...`, Integritas: `7/7 Berkas Cocok 100%`.
  - Run 02: `62.55 MB`, Durasi: `1.07 s`, Snapshot: `12af0435...`, Integritas: `7/7 Berkas Cocok 100%`.
- Invariansi sumber SMB `\\localhost\TESTSCAN` terbukti: 0 byte ditulis, 0 metadata diubah, 0 berkas bertambah/hilang.
- VM104 (`10.11.125.104`) tetap 100% dikarantina (quarantined).

### 5. R3-05: Dynamic Analytics & Historical Report Accuracy
- `WeeklyReportGenerator.cs` menggunakan tanggal efektif revisi:
  `effectiveStart = rev.EffectiveFromUtc > periodStartUtc ? rev.EffectiveFromUtc : periodStartUtc;`
  Jumlah hari yang diharapkan dihitung dari `periodEndUtc - effectiveStart`, sehingga job yang dibuat di tengah minggu tidak dipenalti sebagai missed untuk hari-hari sebelum job tersebut ada.
- Worker menyediakan IPC handler untuk `GetAnalytics` yang menghitung kapasitas lokal C:, total ukuran repositori, dan ringkasan operasi 30 hari terakhir.
- UI menampilkan kapasitas lokal dan statistik harian secara dinamis dari worker.

### 6. R3-06: Gate Integrity & Verification Metrics
- **Build Release:** 0 Warning, 0 Error.
- **Unit Test Suite:** 52 Lulus, 0 Gagal, 0 Dilewati (naik dari 48 tes).
- **Program Diagnostik:** 8 dari 8 skenario Lulus (0 Gagal).
