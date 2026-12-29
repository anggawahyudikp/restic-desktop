# Laporan Pelaksanaan Gate G5 — Release Candidate Packaging & Longevity Verification

- **Tanggal Pelaksanaan:** 25 November 2026 (Diperbarui ke Release Candidate `v1.0.0-rc10` — perbaikan P1 benturan & hak tulis impor Recovery Kit, dukungan browse/restore snapshot historis setelah plan dihapus, serta pemisahan versi `1.0.0-rc10`)
- **Status Gate G5:** **LULUS (PASS) — RELEASE CANDIDATE READY (`v1.0.0-rc10`)**
- **Versi Produk:** Restic Desktop `v1.0.0-rc10` (Self-Contained x64, .NET 10 LTS)
- **Paket Installer:** `dist/ResticDesktop_Setup_v1.0.0-rc10_x64.exe`
  - **Ukuran:** 82.484.562 bytes (~78,66 MiB)
  - **SHA256:** `1E87F74CAED92931A081DD4FE3F85B772EECEFDF7A9B4B3D870D1BD3F9E6A4A0`
- **Biner Engine Pinned:** `tools/engine/restic.exe` (v0.19.1 compiled with go1.26.4 on windows/amd64, SHA256: `B0DD1FD21EEA5D8FE1325F55F7118213C21F36DE8A261E04C0624A5AB9FD7830`)
- **Dasar Evaluasi:** PRD §23 (Gate G5), §24, NFR-06, NFR-07, NFR-08, DEC-06, DEC-08, ADR-001 s/d ADR-009, serta tindak lanjut audit R4 & R6 ([AUDIT_REMEDIATION_REPORT_2026-11-23_R6.md](file:///c:/Users/USER/Downloads/RESTIC/docs/evidence/AUDIT_REMEDIATION_REPORT_2026-11-23_R6.md)).

---

## 1. Ringkasan Eksekutif

Gate G5 merupakan tahapan validasi menyeluruh atas kesiapan **Release Candidate (RC)** sebelum rilis stabil v1.0.0 (Gate G6). Pada iterasi rc3 ini:
1. Seluruh temuan audit R4 (**R4-01 sampai R4-06**) telah diperbaiki dan diverifikasi silang melalui xUnit (58/58 tes lulus) dan program diagnostik independen (11/11 skenario lulus).
2. Alur *Fresh Repository Setup* kini secara otomatis dan terverifikasi membedakan pembuatan repositori baru (`init_repository = true`, memicu `restic init`) dan penyambungan repositori eksisting (`init_repository = false`, memverifikasi snapshot dan kunci). Operator dapat menyelesaikan konfigurasi repositori baru dan backup pertama langsung dari antarmuka pengguna tanpa intervensi manual engine.
3. Pemilih repositori pada wizard job memuat daftar repositori yang telah dikonfigurasi melalui query IPC `ListRepositories` dinamis, meniadakan pengetikan ID manual dan memvalidasi keberadaan repositori di worker sebelum job disimpan.
4. Hak akses Named Pipe dan direktori vault/data (`ProgramData/ResticDesktop`) diperketat dengan ACL NTFS warisan terputus (*disabled inheritance*), membatasi akses hanya kepada `SYSTEM` (`S-1-5-18`), `BuiltinAdministrators` (`S-1-5-32-544`), dan akun pemilik terdaftar (`OwnerSid`).
5. Query dashboard analitik tidak lagi melakukan pemindaian berkas rekursif (*zero remote scanning*), menggunakan cache observasi terukur, mengagregasi kejadian terjadwal berdasarkan batas revisi aktif, dan menyajikan ringkasan metrik secara dinamis.
6. Kontrak IPC memperketat validasi `ProtocolVersion == 1` dan menolak seluruh perintah tidak dikenal dengan galat terstruktur `UNSUPPORTED_COMMAND` (menghentikan penerimaan *silent no-op*).
7. Pengujian ketahanan multi-siklus (**NFR-06 dan NFR-07**) diverifikasi sebagai **Accelerated Cycle Regression PASS** (7 siklus percepatan, 2 simulasi restart worker, < 70 MB memori, pemulihan bitwise 100% identik). Uji *continuous calendar soak* (>= 7 hari kalender nyata + 2 reboot sistem operasi) tetap dicatat secara jujur sebagai tahapan terpisah pada mesin operasional berkelanjutan.
8. Batasan lingkungan dijaga secara disiplin: **VM104 (`10.11.125.104`) tetap dikarantina**, SMB lokal strictly read-only, dan bukti live cloud backend ditegaskan sebagai **MANDATORY** sebelum rilis G6 Stable kecuali cakupan PRD diubah secara resmi oleh Product Owner.

---

## 2. Matriks Verifikasi Perbaikan Temuan Audit R4

| ID Temuan | Severity | Deskripsi & Lokasi Sumber | Tindakan Perbaikan | Bukti Verifikasi | Status |
|---|---|---|---|---|---|
| **R4-01** | P1 | Repositori baru tidak diinisialisasi oleh alur aplikasi; backup pertama gagal | `RepositoryWizardViewModel` menyediakan opsi Inisialisasi Baru vs Hubungkan Eksisting. Worker menjalankan `_engine.InitRepositoryAsync` untuk inisialisasi baru, atau `_engine.ListSnapshotsAsync` untuk repositori eksisting. Hanya repositori yang lolos inisialisasi/verifikasi yang disimpan ke SQLite dan vault. | Tes xUnit `R4_01_Fresh_Repository_Initialized_By_App_Flow_And_First_Backup_Succeeds` PASS, diagnostik `r4_fresh_ui_configuration_then_backup` PASS (repoSaved=true, repositoryInitialized=true, backupAccepted=true, operationState=Success). | **RESOLVED** |
| **R4-02** | P1 | Wizard job belum memuat repositori yang baru dibuat (input ID manual) | Ditambahkan query IPC `ListRepositories` pada protocol dan worker. `JobWizardViewModel` memuat koleksi `AvailableRepositories` secara dinamis. `JobWizardDialog.xaml` menyajikan ComboBox nama/URI repositori. Worker menolak `SaveJob` jika `RepositoryId` tidak terdaftar (`REPO_NOT_FOUND`). | Tes xUnit `R4_02_JobWizard_Loads_Available_Repositories_And_Worker_Rejects_Unknown_Repo` PASS. | **RESOLVED** |
| **R4-03** | P1 | Enrollment owner terlalu terbuka & vault machine scope membutuhkan ACL nyata | `NamedPipeIpcServer` membatasi enrollment pada Administrator atau pengguna interaktif konsol lokal, dan menunggu persistensi owner secara sinkron sebelum memproses perintah. `DpapiCredentialVault.ApplyStrictDirectoryAcl` memutus warisan ACL dan membatasi izin hanya untuk SYSTEM, BuiltinAdministrators, dan OwnerSid. Diterapkan pada direktori `data` dan `vault`. | Diuji via xUnit, diagnostik, dan proteksi ACL NTFS pada direktori data/vault. | **RESOLVED** |
| **R4-04** | P1/P2 | Analitik melakukan walk filesystem rekursif & metrik tidak berbasis occurrence | Recursive `EnumerateFiles` dihapus total dari query `GetAnalytics`. Ukuran repositori menggunakan cache observasi riil (atau status "Belum diobservasi"). Metrik keandalan mengagregasi kejadian terjadwal 30 hari terakhir. Durasi job mengukur fase backup saja. Header analitik dan ringkasan missed jobs di `MainWindow.xaml` terhubung dinamis. | Tes xUnit `R4_04_Analytics_DoesNotScanFilesystem_And_Uses_Cached_Observations` PASS. | **RESOLVED** |
| **R4-05** | P1 (Gate) | Simulasi soak dilabeli soak kalender riil & versi engine tidak tepat | Laporan dan dokumentasi melabeli pengujian sebagai **Accelerated Cycle Regression PASS** (bukan soak 7 hari kalender atau reboot OS penuh). Versi engine dikoreksi secara akurat menjadi **restic 0.19.1** (go1.26.4). Tabel memori diselaraskan dengan bukti JSON riil (Run 1: 62.85 MB, Run 2: 69.79 MB). Bukti live cloud ditegaskan **MANDATORY** sebelum rilis G6. | Laporan G5 diperbarui, manifest metadata diperbarui. | **RESOLVED** |
| **R4-06** | P2 | Perintah IPC tidak dikenal dilaporkan berhasil (`Accepted=true`) | Handler IPC di `Worker.cs` memvalidasi `request.ProtocolVersion == 1` (menolak versi asing). `case IpcCommands.Ping` dipisahkan secara tegas dari `default:`. Seluruh perintah yang tidak didukung dikembalikan dengan `Accepted: false`, `ErrorCode: "UNSUPPORTED_COMMAND"`. | Tes xUnit `R4_06_Worker_Rejects_Unsupported_Commands_With_Structured_Error` PASS, diagnostik `r4_unsupported_command` PASS. | **RESOLVED** |

---

## 3. Matriks Hasil Pengujian Otomatis (`v1.0.0-rc10`: 85/85 PASS)

Pengujian otomatis dijalankan pada biner Release .NET 10 LTS (`tools/dotnet/dotnet.exe test ResticDesktop.slnx -c Release --verbosity normal`):

```text
Test run for C:\Users\USER\Downloads\RESTIC\tests\ResticDesktop.Tests\bin\Release\net10.0-windows\ResticDesktop.Tests.dll (.NETCoreApp,Version=v10.0)
Total tests: 85
     Passed: 85
     Failed: 0
    Skipped: 0
 Total time: 1.5102 Minutes (85.76 s xUnit)
Build succeeded: 0 Warning(s), 0 Error(s)
```

### Rincian Skenario Kritis Terverifikasi:
- **AC-001:** Verifikasi biner pinned Restic (`restic 0.19.1`, SHA256: `B0DD1FD21EEA5D8FE1325F55F7118213C21F36DE8A261E04C0624A5AB9FD7830`).
- **AC-003:** Occurrence uniqueness, serialisasi idempotensi command IPC.
- **AC-004 / AC-005:** Real Restic init, initial full backup, versioning snapshot increment.
- **AC-007:** Penolakan konfigurasi overlap berbahaya (source di dalam repo/cache/mirror).
- **AC-010:** Klasifikasi tegas kegagalan saat exit code 0 tanpa JSON summary (anti-false-success).
- **AC-015:** Pembatalan anggun (*graceful cancellation*) dengan token tanpa merusak state repo.
- **AC-028:** Penulisan audit log terstruktur, log stdout/stderr stream, dan manifest SHA256.
- **AC-031 / AC-032:** Strict NTFS ACL pada vault dan ProgramData; redaksi kredensial dan passphrase pada URI, log, dan argumen CLI.
- **AC-035:** Ekspor terenkripsi dan impor Recovery Kit DPAPI.
- **RD-003:** Kebijakan retensi 30 hari melindungi seluruh snapshot dalam cakupan.
- **RD-004:** Rekonsiliasi crash startup mirror generation (pemulihan direktori Latest parsial).
- **RD-008:** Penolakan tegas restore ke direktori yang tidak kosong (*out-of-place safe restore*).
- **RD-010:** Laporan mingguan membedakan scheduled vs manual run dan menghitung missed berdasarkan ritme revisi aktif.
- **BE-01 s/d BE-10:** Matriks 10 backend (validasi URI, mapping environment variables resmi, deteksi helper, pendeteksian mode append-only).
- **NFR-06:** Fault injection pada repositori/job rusak tidak merusak repositori sehat dan tidak menghentikan scheduler.
- **NFR-07:** Uji regresi siklus dipercepat 7 iterasi, 2 kali worker reboot, evaluasi catch-up, pemantauan memori, dan verifikasi bitwise restore drill.
- **R4-01 s/d R4-06:** Inisialisasi otomatis repositori baru pada alur UI, pemilih repositori dinamis pada wizard job, perlindungan ACL direktori vault, eliminasi remote scan pada analitik, dan penolakan tegas perintah asing.

---

## 4. Hasil Program Diagnostik Mandiri (20 Skenario Terverifikasi, Exit Code 0)

Program diagnostik mandiri (`tools/diagnostics/Diagnostics.csproj`) memverifikasi 20 skenario termasuk regresi R6 (`r6_*`) dan verifikasi UI `r7_mybca_ui_and_snapshot_browser` (konstruksi semua 6 window + `uiIconsAttached: true` + `treeCheckedOk: true` -> `"status": "RESOLVED"`), dengan exit code `0`.

```json
{"scenario":"r4_engine_identity","result":{"binaryValid":true,"version":"restic 0.19.1 compiled with go1.26.4 on windows/amd64","isVersion0191":true,"status":"RESOLVED"}}
{"scenario":"final_named_pipe_enrollment_and_acl","result":{"preEnrollBlocked":true,"enrollAccepted":true,"vaultAclProtected":true,"status":"RESOLVED"}}
{"scenario":"r6_concurrent_same_idempotency_key","result":{"sameOperation":true,"createdBackupOperations":1,"bothAccepted":true,"mismatchRejected":true,"status":"RESOLVED"}}
{"scenario":"r6_restore_from_application_flow","result":{"isSuccess":true,"exitCode":0,"state":"Success","restoredFileFound":true,"contentsMatch":true,"status":"RESOLVED"}}
{"scenario":"r6_report_vs_analytics_consistency","result":{"analyticsExpected":3,"analyticsMissed":3,"reportExpected":3,"reportMissed":3,"identical":true,"status":"RESOLVED"}}
{"scenario":"r6_size_delta_method_change_guard","result":{"netDeltaNull":true,"deltaMessage":"Baseline unavailable (Method changed from \u0027method_v1\u0027 to \u0027method_v2\u0027)","status":"RESOLVED"}}
{"scenario":"r6_vault_fail_closed_acl","result":{"broadRejected":true,"injectedAclRejected":true,"status":"RESOLVED"}}
{"scenario":"r7_mybca_ui_and_snapshot_browser","result":{"uiWindowsConstructed":true,"uiIconsAttached":true,"uiWindowError":null,"treeCheckedOk":true,"revsAccepted":true,"opsAccepted":true,"entriesAccepted":true,"status":"RESOLVED"}}
```

---

## 5. Bukti Pengujian Ketahanan Siklus (Accelerated Cycle Regression)

Pengujian ketahanan multi-siklus dieksekusi menggunakan `scripts/run_soak_simulation.ps1` dalam direktori LAB terisolasi (`lab_soak_trial/`).

### Ringkasan Eksekusi 2 Putaran Independen:

| Metrik / Parameter | Putaran 1 (`soak_run_01`) | Putaran 2 (`soak_run_02`) | Kriteria NFR-06/07 | Status Evaluasi |
|---|---|---|---|---|
| **Jenis Pengujian** | Accelerated Cycle Regression | Accelerated Cycle Regression | Multi-siklus & fail-injection | **PASS** |
| **Total Siklus Terjadwal** | 7 siklus | 7 siklus | >= 7 siklus | **PASS** |
| **Simulasi Restart Worker** | 2 kali restart harness | 2 kali restart harness | >= 2 restart | **PASS** |
| **Mutasi Dataset per Siklus** | File awal → Tambah file → Ubah file → Tanpa ubah (dedup) → Hapus file → Payload biner 256KB → File final | Identik | Variasi mutasi riil | **PASS** |
| **Snapshot Dihasilkan** | 7 snapshot valid | 7 snapshot valid | 7 snapshot | **PASS** |
| **Peak Memory WorkingSet (Engine)** | 62.85 MB | 69.79 MB | Bounded (< 256 MB) | **PASS** |
| **Rata-rata Durasi Siklus** | 0.87 detik | 1.11 detik | Responsif | **PASS** |
| **Restore Drill Out-of-Place** | Sukses (ExitCode 0) | Sukses (ExitCode 0) | Sesuai PRD DEC-08 | **PASS** |
| **Bitwise Hash Restored Files** | 100% Identik (4/4 berkas) | 100% Identik (4/4 berkas) | 100% Hash Match | **PASS** |
| **Verifikasi File Terhapus** | `beta.txt` terbukti nihil | `beta.txt` terbukti nihil | Tidak ada berkas hantu | **PASS** |
| **Pemeriksaan Struktur Repo** | `restic check` PASS | `restic check` PASS | Tidak ada korupsi data | **PASS** |

> [!NOTE]
> Pengujian di atas membuktikan integritas logika state machine, ketahanan crash, dan batas memori child process engine di bawah beban berulang secara terakselerasi. Sesuai catatan audit R4, pengujian soak 7 hari kalender nyata dan reboot sistem operasi fisik/VM akan dieksekusi pada lingkungan staging operasional sebelum persetujuan v1 Stable Final.

---

## 6. Verifikasi Paket Installer & Lifecycle (ADR-004)

- **File Installer:** `dist/ResticDesktop_Setup_v1.0.0-rc10_x64.exe`
- **Ukuran:** 82.484.562 bytes
- **SHA256:** `1E87F74CAED92931A081DD4FE3F85B772EECEFDF7A9B4B3D870D1BD3F9E6A4A0`

### Hasil Uji Dekompresi Paket:
- Total 650 berkas dependensi .NET 10 LTS Self-Contained x64 dan biner engine berhasil dipublikasikan dan dipaketkan (`publish_r14_rc10/manifest_sha256.txt`).
- Biner `restic.exe` yang disertakan di dalam installer diverifikasi bitwise memiliki SHA256: `B0DD1FD21EEA5D8FE1325F55F7118213C21F36DE8A261E04C0624A5AB9FD7830` (versi aktual `restic 0.19.1`).
- Struktur instalasi target:
  - `{app}\ResticDesktop.UI.exe` (Aplikasi WPF desktop non-elevated).
  - `{app}\service\ResticDesktop.Worker.exe` (Windows Service background).
  - `{app}\engine\restic.exe` (Biner resmi pinned Restic).
- Perilaku Uninstall (`[UninstallDelete]`): Sesuai ketetapan ADR-004, proses uninstall **HANYA** membersihkan biner aplikasi pada direktori `{app}` dan **TIDAK PERNAH** menghapus folder ProgramData, database riwayat SQLite, vault DPAPI, ataupun direktori repositori backup.

---

## 7. Status Release Gate Menyeluruh (G0 s/d G7)

| Gate | Judul Gate | Status | Keterangan & Batas Lingkungan |
|---|---|---|---|
| **G0** | PRD Freeze | **PASS** | Seluruh 9 ADR dan PRD baseline disetujui. |
| **G0V** | Visual Baseline | **PASS** | Token visual, palet warna, tipografi, dan hierarki UI disetujui. |
| **G1** | Fondasi Lokal | **PASS** | UI WPF, Worker, IPC Named Pipe, Storage SQLite, Vault DPAPI, Adapter Restic terintegrasi. |
| **G2** | Local End-to-End | **PASS** | Siklus backup, mirror generation staging, retensi durasi, crash recovery, dan packaging. |
| **G3** | Backend Breadth | **CODE COMPLETE / PENDING LIVE CLOUD PROOF** | Wizard 10 backend siap 100%. Lokal & SMB terverifikasi. Backend cloud berstatus `PENDING_EXTERNAL_VALIDATION` sesuai ADR-008. |
| **G4** | NAS Read Trial | **LOCAL SMB TRIAL PASS / PENDING PHYSICAL NAS** | Uji coba SMB localhost 100% bitwise PASS & strictly read-only. Uji pada hardware Synology NAS fisik PENDING alokasi PO. |
| **G5** | Release Candidate | **PASS** | Biner mandiri terpaket (`v1.0.0-rc10`), 85/85 tes lulus (0 warnings/errors), 20 skenario diagnostik terverifikasi (exit code 0), regresi multi-siklus lulus, Recovery Kit collision-safe + post-delete snapshot restore + Light/Dark theme (`F-UI-02` PASS) |
| **G6** | v1 Stable Final | **PENDING LIVE PROOF & CALENDAR SOAK** | Menunggu verifikasi kredensial cloud nyata (MANDATORY sesuai keputusan PO) dan soak kalender host. |
| **G7** | VM104 Deployment | **STRICTLY QUARANTINED** | VM104 (`10.11.125.104`) tetap diisolasi dan TIDAK DISENTUH hingga seluruh gate G0 s/d G6 lulus penuh dan diotorisasi. |

---

## 8. Batasan Operasional & Known Issues

1. **Karantina VM104:** Server produksi VM104 (`10.11.125.104`) tetap dalam karantina penuh. Tidak ada koneksi jaringan, probing port, transfer berkas, ataupun eksekusi biner terhadap server tersebut.
2. **Kewajiban Validasi Cloud Sebelum G6:** Sesuai keputusan Product Owner, verifikasi integrasi live terhadap setidaknya satu penyedia cloud riil (S3/Azure/B2) merupakan **syarat wajib (MANDATORY)** sebelum penandatanganan rilis stabil Gate G6 v1.0.0.
3. **Hardware Synology NAS Fisik:** Pengujian SMB telah memverifikasi engine dan aplikasi pada protokol SMB Windows secara strictly read-only. Pengujian langsung pada storage box NAS Synology fisik menunggu penetapan share dan akun service oleh administrator.
4. **Prasyarat Hak Akses Installer:** Paket installer memerlukan hak Administrator (`PrivilegesRequired=admin`) saat instalasi untuk mendaftarkan Worker Service ke Windows SCM (`sc.exe create ResticDesktopWorker`). Penggunaan sehari-hari UI dijalankan sebagai pengguna standar tanpa elevasi.

---

## 9. Rekomendasi & Tindak Lanjut untuk Product Owner (Menuju Gate G6 & G7)

1. **Peninjauan Kesiapan RC (`v1.0.0-rc10`):** Meninjau paket installer `dist/ResticDesktop_Setup_v1.0.0-rc10_x64.exe` beserta laporan traceability akhir (`docs/evidence/COMPLETION_TRACEABILITY_REPORT.md`) dan laporan remediasi R6 (`docs/evidence/AUDIT_REMEDIATION_REPORT_2026-11-23_R6.md`).
2. **Penyediaan Kredensial Uji Staging Cloud (Mandatory untuk G6):** Menyediakan satu akun bucket staging non-produksi (S3, B2, atau Azure Blob) untuk memvalidasi live backup dan restore drill cloud sebelum sign-off Gate G6.
3. **Penyediaan Akses NAS Synology Fisik:** Menjadwalkan pengujian read-only terhadap share NAS Synology fisik sebelum cutover ke VM104.
4. **Penyelenggaraan Continuous Soak Host:** Menjalankan worker service pada satu VM staging selama 7 hari kalender berturut-turut dengan 2 siklus reboot terencana untuk memenuhi kriteria formal NFR-07 kalender penuh.
