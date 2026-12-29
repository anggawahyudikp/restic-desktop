# Laporan Pelaksanaan Gate G4 — Local SMB Trial (Engine & Application Verified)

- **Tanggal Pelaksanaan:** 16 November 2026 (12:10 WIB / 05:10 UTC)
- **Status Evaluasi:** **LOCAL SMB TRIAL: PASS**
- **Status Production NAS (Synology & VM104):** **PENDING (Menunggu alokasi hardware & kredensial PO; VM104 dikarantina ketat)**
- **Target SMB Share Terpilih:** `\\localhost\TESTSCAN` (Karakteristik SMB Windows UNC riil)
- **Repositori Tujuan:** `lab_nas_trial/run_01/repo` & `lab_nas_trial/run_02/repo` (Dua bundel independen dipertahankan)
- **Direktori Restore Staging:** `lab_nas_trial/run_01/restore_staging` & `lab_nas_trial/run_02/restore_staging`
- **Engine Restic:** `tools/engine/restic.exe` (SHA256: `B0DD1FD21EEA5D8FE1325F55F7118213C21F36DE8A261E04C0624A5AB9FD7830`)

---

## 1. Batasan Keselamatan & Karantina Lingkungan (R3-04)

Sesuai ketentuan PRD §5.1, §5.3, §23 (Gate G4), dan batasan audit R3:
1. **Strictly Read-Only pada SMB Share:** Tidak ada perintah tulis, ubah, ganti nama, atau hapus yang dikirimkan ke share `\\localhost\TESTSCAN`. Izin baca dievaluasi tanpa meminta hak modifikasi/admin share.
2. **Karantina Mutlak VM104:** Server produksi VM104 (`10.11.125.104`) **sama sekali tidak disentuh** (quarantined). Seluruh data cadangan, indeks, dan snapshot disimpan di repositori LAB lokal.
3. **Pemisahan Uji Local SMB vs Production NAS:** Uji coba ini membuktikan eksekusi backup dan pemulihan bitwise atas dataset SMB Windows UNC lokal. Pengujian ini tidak disamakan dengan throughput NAS jaringan produksi sesungguhnya. Pengukuran resource Synology (CPU/RAM/IO) ditandai PENDING hingga Product Owner menyediakan akses hardware Synology fisik.
4. **Penyimpanan Out-of-Place:** Restore dilakukan pada direktori terisolasi baru (`restore_staging`), menjamin tidak terjadi penimpaan (overwrite) data sumber.
5. **Dua Bundel Run Independen Dipertahankan:** Direktori `lab_nas_trial/run_01` dan `lab_nas_trial/run_02` dipertahankan secara utuh dan terpisah (tidak saling menimpa).

---

## 2. Metrik Pelaksanaan & Observasi Sumber Daya (2 Putaran Terpisah)

| Parameter | Putaran 1 (`run_01`) | Putaran 2 (`run_02`) | Keterangan |
|---|---|---|---|
| **Waktu Eksekusi** | `2026-11-16T12:10:16+07:00` | `2026-11-16T12:10:37+07:00` | Diverifikasi pada 2 putaran independen |
| **Durasi Backup Engine** | **1.08 detik** | **1.07 detik** | Operasi backup cepat pada SMB lokal |
| **Peak Memory Engine** | **69.93 MB** | **62.55 MB** | Observasi WorkingSet proses Restic riil |
| **Snapshot ID** | `aa6e1be16fba7b6c...` | `12af04358429d2ff...` | Dua snapshot terkomit di masing-masing repo |
| **Total Berkas Sumber** | **7 berkas PDF** | **7 berkas PDF** | Dataset non-empty terverifikasi |
| **Total Ukuran Sumber** | **442,734 bytes** (~432.3 KiB) | **442,734 bytes** (~432.3 KiB) | 7 berkas PDF scan riil |
| **Data Ditambahkan (Packed)** | **433,837 bytes** | **433,837 bytes** | Kompresi dan deduplikasi restic format v2 |
| **Exit Code Backup** | **0 (Sukses)** | **0 (Sukses)** | Exit code 0 + summary JSON valid |
| **Exit Code Restore** | **0 (Sukses)** | **0 (Sukses)** | Restore out-of-place selesai tanpa error |
| **Status Integritas Restore** | **100% Cocok (7/7 Berkas)** | **100% Cocok (7/7 Berkas)** | Hash SHA256 identik dengan sumber |
| **Lokasi Bundel Bukti** | `lab_nas_trial/run_01/` | `lab_nas_trial/run_02/` | Disimpan terpisah lengkap dengan log/repo |

---

## 3. Bukti Integritas Bitwise (Restored vs Source Baseline)

Setiap berkas yang direstore ke direktori staging dihitung hash SHA256-nya dan dibandingkan langsung dengan berkas sumber asli:

| Nama Berkas | Ukuran Sumber | Ukuran Restore | Hash SHA256 Sumber | Hash SHA256 Hasil Restore | Integritas Bitwise |
|---|---|---|---|---|:---:|
| `20260504144752.pdf` | 63,709 B | 63,709 B | `47A98C0603D8F2EE309C20B8DF83C7EAF517C9FB2DA0EAFEDD0109E5256AB3F2` | `47A98C0603D8F2EE309C20B8DF83C7EAF517C9FB2DA0EAFEDD0109E5256AB3F2` | **MATCH 100%** |
| `20260506110015.pdf` | 7,836 B | 7,836 B | `5F9DA87DFAF2E8FC2D677CA474D120A223BD49F204D8840CA2A4155B3195CAA7` | `5F9DA87DFAF2E8FC2D677CA474D120A223BD49F204D8840CA2A4155B3195CAA7` | **MATCH 100%** |
| `20260506110058.pdf` | 67,427 B | 67,427 B | `2451331A4F2BFDE38E499833017224555DEF0ACE4CEE902A552F5A49327FE9A5` | `2451331A4F2BFDE38E499833017224555DEF0ACE4CEE902A552F5A49327FE9A5` | **MATCH 100%** |
| `20260618163511.pdf` | 138,407 B | 138,407 B | `2CF03670FC5D6298E85F52ED790CC1F27AA79F7B2538252FAC9C62B88234913B` | `2CF03670FC5D6298E85F52ED790CC1F27AA79F7B2538252FAC9C62B88234913B` | **MATCH 100%** |
| `20260618163619.pdf` | 56,793 B | 56,793 B | `BDCC4AA0E094C77F218B0484EAF88A6CF0794A7136101F75EA36E2DA46BC8181` | `BDCC4AA0E094C77F218B0484EAF88A6CF0794A7136101F75EA36E2DA46BC8181` | **MATCH 100%** |
| `20260618163645.pdf` | 53,161 B | 53,161 B | `F573D40C1FB4B4F0A27A5F7765094C912756B01BFE1AEF40040F292A425B76D2` | `F573D40C1FB4B4F0A27A5F7765094C912756B01BFE1AEF40040F292A425B76D2` | **MATCH 100%** |
| `20260618163711.pdf` | 55,401 B | 55,401 B | `BF5F3982C9C64CF17D153727716828D190E09012E0EBF79C9D0E8CE13C915441` | `BF5F3982C9C64CF17D153727716828D190E09012E0EBF79C9D0E8CE13C915441` | **MATCH 100%** |

---

## 4. Bukti Invariansi Sumber (Read-Only Enforcement Proof)

Pemeriksaan pasca-trial dilakukan terhadap direktori sumber SMB `\\localhost\TESTSCAN`:
1. **Jumlah Berkas:** Tetap tepat 7 berkas (tidak ada penambahan atau pengurangan).
2. **Ukuran Berkas:** Tetap tepat 442,734 bytes secara agregat dan identik per berkas.
3. **Timestamp Modifikasi (UTC):** Seluruh `LastWriteTimeUtc` berkas tidak bergeser satu milidetik pun.
4. **Checksum SHA256 Sumber:** Seluruh hash SHA256 berkas sumber pasca-trial identik dengan baseline pre-trial.
5. **Kesimpulan Invariansi:** **Terbukti 0 bytes ditulis, 0 metadata diubah, 0 berkas terhapus pada share sumber SMB.**

---

## 5. Status Gate Terkini & Batasan Objektif (R3-04 & R3-06)

- **Local SMB Trial:** **PASS** (Engine Restic dan alur aplikasi berhasil membackup dan merestore share UNC SMB Windows).
- **Gate G4 NAS Synology:** **PENDING** sampai hardware NAS Synology fisik dan akun service dialokasikan oleh Product Owner.
- **Karantina VM104 (Gate G7):** **TIDAK DISENTUH** (Quarantined hingga seluruh gate G1-G6 diterima).
- **Test Suite Solution:** **52/52 Lulus (0 Gagal, 0 Dilewati)** pada kompilasi Release.
- **Skenario Diagnostik:** **8/8 Lulus (0 Gagal)** mencakup perbaikan R2 dan seluruh temuan R3 (passphrase, first-run enrollment, scheduler catch-up lookback, clamped reporting scope).
