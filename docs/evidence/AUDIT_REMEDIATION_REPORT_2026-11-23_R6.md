# Laporan Remediasi Temuan Audit R6 — Restic Desktop v1.0.0-rc5

- **Tanggal Penyelesaian:** 24 November 2026
- **Basis Audit:** `Audit_Progress_Restic_Desktop_2026-11-23_R6.md`
- **Versi Target:** Restic Desktop `1.0.0-rc5` (.NET 10 LTS Self-Contained x64)
- **Biner Engine Pinned:** `tools/engine/restic.exe` (`restic 0.19.1 compiled with go1.26.4 on windows/amd64`, SHA256: `B0DD1FD21EEA5D8FE1325F55F7118213C21F36DE8A261E04C0624A5AB9FD7830`)
- **Paket Installer Terbangun:** [ResticDesktop_Setup_v1.0.0_x64.exe](file:///c:/Users/USER/Downloads/RESTIC/dist/ResticDesktop_Setup_v1.0.0_x64.exe)
  - **Ukuran:** 82.262.035 bytes (~78,45 MiB)
  - **SHA256:** `895404B58025A9841D386B928D4B25B7DA02E7E805CB0787B513BC09C4B28753`

---

## 1. Ringkasan Perbaikan per Temuan Audit R6

| ID | Severity | Akar Masalah | Tindakan Perbaikan Aktual | Bukti Verifikasi | Status |
|---|---|---|---|---|---|
| **R6-01** | P1 | `BackupOrchestrator.ExecuteRestoreJobAsync` mengeksekusi `restic restore <snapshotId>` pada tree root `/` sehingga restic berupaya mengatur timestamp/metadata direktori ancestor sistem OS (`C\Users`: `Access is denied`, exit 1). | Menambahkan helper pemetaan subtree `MapHostPathToResticTreePath`, ekstraksi `snapshotId:<treeSubpath>` per source root (`targetDirectory` untuk 1 root, `targetDirectory\<alias>` tersanitasi untuk multi-root), dukungan pilihan subset (`selected_paths` / `include_paths` di `RestoreJobViewModel`, `RestoreJobDialog.xaml`, `Worker.cs`, dan `ResolveIncludesForRoot`), serta kebijakan eksplisit mempertahankan seluruh exit code non-zero secara jujur sebagai `Failed`/`Cancelled`. | `R6_01_FullRestore_Through_ViewModel_And_Worker_Succeeds_Under_Users_Path`, `R6_01_MultiRoot_And_Subset_Selection_Restore_Maps_Correctly`, `R6_01_Genuine_Restore_Failure_Never_Masked_As_Success`, Diagnostik #16 (`r6_restore_from_application_flow`: `isSuccess=true, exitCode=0, contentsMatch=true`). | **RESOLVED_IN_CODE** |
| **R6-02** | P1 | `Worker.HandleIpcCommandAsync` sebelumnya memakai check-then-act non-atomik (`GetIdempotencyResponseAsync` -> dispatch -> `SaveIdempotencyResponseAsync`), sehingga request konkuren dengan key sama melewati cache dan memicu eksekusi ganda. | Migrasi skema DB `v2 -> v3` pada [SqliteMetadataStore.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Storage/SqliteMetadataStore.cs) (`payload_hash`, `status`, `operation_id`), klaim transaksional atomik `TryClaimIdempotencyKeyAsync` di bawah `_writeLock`, koordinasi waiter in-flight via `_inFlightIdempotencyTasks` + `ComputeCanonicalPayloadHash` di [Worker.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Worker/Worker.cs), penolakan `IDEMPOTENCY_PAYLOAD_MISMATCH`, parameter `overrideOperationId` pada [BackupOrchestrator.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Worker/Services/BackupOrchestrator.cs), dan rekonsiliasi klaim `IN_PROGRESS` saat startup pasca-crash. | `R6_02_Concurrent_SameIdempotencyKey_Creates_Single_Backup_And_Rejects_Mismatched_Payload` (3 request `Task.WhenAll` -> 1 operasi & 1 snapshot; mismatch -> `IDEMPOTENCY_PAYLOAD_MISMATCH`), `R6_02_InProgress_Retry_And_CrashRecovery_Scenarios` (in-flight join + crash before/mid/after snapshot), Diagnostik #15 (`r6_concurrent_same_idempotency_key`). | **RESOLVED** |
| **R6-03** | P1 | `WeeklyReportGenerator` menghitung sendiri hari efektif dan missing occurrences, sedangkan `AnalyticsAggregator` hanya menghitung row DB `schedule_occurrences` sehingga laporan & analitik UI menghasilkan angka berbeda (`3 vs 0`). | Menyatukan logika evaluasi jadwal & riwayat revisi efektif (`ListJobRevisionsAsync`, jadwal `daily`/`weekly`, status `paused`/`disabled`, perubahan schedule tengah periode, retry berbasis `AttemptNumber`, dan klasifikasi fase BACKUP pada kejadian `Mirror` gagal) ke dalam [AnalyticsAggregator.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Storage/AnalyticsAggregator.cs) (`JobPeriodEntries` + `BuildUnifiedScheduledItemsForJob`). [WeeklyReportGenerator.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Storage/WeeklyReportGenerator.cs) kini sepenuhnya menjadi proyeksi dari `AnalyticsResultBundle`. | `R6_03_Report_And_Analytics_Match_Across_All_Schedule_And_Outcome_Cases`, `R2_08`, `R3_05`, Diagnostik #17 (`r6_report_vs_analytics_consistency`: `analyticsExpected=3, reportExpected=3, analyticsMissed=3, reportMissed=3`). | **RESOLVED** |
| **R6-04** | P1 | `DpapiCredentialVault.ApplyStrictDirectoryAcl` masih menelan exception melalui `catch { }` senyap dan memberi kesan fallback tanpa pembuktian fail-closed. | Menghapus seluruh blok `catch { }` senyap di [DpapiCredentialVault.cs](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.Storage/DpapiCredentialVault.cs), menambahkan penolakan SID permisif luas (`S-1-1-0`, `S-1-5-32-545`, `S-1-5-11`, SID tidak valid), verifikasi ACL pasca-penerapan `VerifyStrictDirectoryAcl` sebelum menyimpan secret di `StoreSecret`, serta propagasi terstruktur `ACL_ENFORCEMENT_FAILED` di `Worker.cs`. | `R6_04_DpapiCredentialVault_FailClosed_On_AclFailure_InvalidSid_And_NonOwnerSid`, Diagnostik #19 (`r6_vault_fail_closed_acl`). | **RESOLVED** |
| **R6-05** | P2 | `AnalyticsAggregator` hanya membandingkan `QuantityType` saat memilih observasi baseline delta tanpa memeriksa kompatibilitas `Method`. | Menambahkan syarat kesesuaian `Method` (`string.Equals(o.Method, endObs.Method, StringComparison.OrdinalIgnoreCase)`) pada pemilihan `baselineObs` di `AnalyticsAggregator.cs`. Jika metode berubah tanpa konversi sah, `NetDeltaBytes = null` dan `NetDeltaFormatted` melaporkan `"Baseline belum tersedia (Metode berubah...)"`; delta negatif dari metode yang sama tetap dipertahankan. | `R6_05_AnalyticsAggregator_Rejects_Delta_Across_Incompatible_Methods_And_Keeps_Negative_SameMethod`, `AC042`, Diagnostik #18 (`r6_size_delta_method_change_guard`). | **RESOLVED** |

---

## 2. Verifikasi Suite Pengujian & Diagnostik Pasca-Perbaikan

- **xUnit Test Suite (Release `.NET 10 LTS`):** **72 Passed, 0 Failed, 0 Skipped** (durasi 1 m 42 s — mencakup 64 tes eksisting + 8 tes regresi baru [AuditRemediationR6Tests.cs](file:///c:/Users/USER/Downloads/RESTIC/tests/ResticDesktop.Tests/AuditRemediationR6Tests.cs)).
  - Catatan penyesuaian fixture: `AC042_AC043_AC044_AnalyticsAggregator_Adversarial_Contract_Test` pada [FinalAcceptanceTests.cs](file:///c:/Users/USER/Downloads/RESTIC/tests/ResticDesktop.Tests/FinalAcceptanceTests.cs) disesuaikan agar memakai `ScheduleConfig("manual", ...)` guna menguji kontrak fase backup vs mirror/cancel secara bersih tanpa bergantung pada bug pra-R6.
- **Program Diagnostik Mandiri (`tools/diagnostics/Diagnostics.csproj`):** **19/19 skenario RESOLVED, 0 FAIL**.
- **Pemeriksaan Statis Portabilitas & Karantina:** **0** path pengembang ter-hardcode dan **0** referensi IP karantina `10.11.125.104` di `src/`, `tests/`, dan `tools/diagnostics/`.

---

## 3. Batasan Lingkungan yang Tetap Dinyatakan Jujur (Gate G6 / Operasional)

Sesuai komitmen pelaporan faktual tanpa fabrikasi:
1. **Service `LocalSystem` & Elevated Staging Host:** Verifikasi R6-01 dan ACL vault dijalankan pada identitas pengguna akun penguji dan harness in-process/named-pipe lokal; uji instalasi elevated Windows Service `ResticDesktopWorker` berjalan penuh sebagai `LocalSystem` di host staging tetap menunggu jadwal staging administrator.
2. **Backend Cloud & NAS Fisik:** Pengujian live endpoint cloud (`S3/B2/Azure/GCS/Swift/SFTP/REST`) dan hardware Synology NAS fisik tetap berstatus menunggu kredensial & perangkat dari Product Owner.
3. **Soak Kalender 7 Hari & VM104:** Soak 7 hari kalender riil + 2 reboot OS penuh tetap menunggu host staging; VM104 (`10.11.125.104`) tetap dikarantina total.
