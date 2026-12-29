# ADR-009: Skema Data SQLite, Durabilitas Transaksi, Migrasi Versi, dan Retensi Bukti Audit

- **Status:** ACCEPTED / FROZEN (Disetujui Pengguna Gate G0)
- **Tanggal:** 2026-11-13
- **Pemilik Keputusan:** Pengguna / Product Owner
- **Kategori:** Database, Metadata, & Audit Trail
- **Requirement Terkait:** Â§4 ARCHITECTURE.md, Â§21 PRD.md, F-LOG-01 s/d F-LOG-14, AC-028, AC-029, AC-034

---

## 1. Konteks & Masalah
Restic Desktop mengelola riwayat penjadwalan, status snapshot, konfigurasi pekerjaan (*jobs*), bukti verifikasi restore, serta metrik analitik.

Tantangan integritas data yang wajib diselesaikan:
1. Menghindari kerusakan data (*data corruption*) akibat crash aplikasi atau pemadaman listrik mendadak.
2. Memastikan hanya ada satu proses penulis (*single writer*) ke database SQLite untuk mencegah database lock contention.
3. Mendukung evolusi struktur database (*schema migration*) yang aman dan dapat di-rollback saat pembaruan versi aplikasi.
4. Menjaga retensi log dan ringkasan eksekusi hingga 365 hari tanpa membebani kapasitas disk atau memperlambat performa UI.

## 2. Keputusan yang Diusulkan
1. **Pola Akses Database Tunggal (Single Writer):**
   - File database SQLite berlokasi di `<DataRoot>\metadata\restic_desktop.db`.
   - **Worker Windows Service adalah satu-satunya entitas yang memiliki koneksi tulis (Read/Write)** ke database.
   - Antarmuka pengguna (UI) membaca data melalui proyeksi memori yang disediakan Worker via IPC Named Pipe, atau membuka database dalam mode *Read-Only* (`Mode=ReadOnly`) dengan `PRAGMA query_only = ON;`.
2. **Konfigurasi Durabilitas SQLite:**
   - Mengaktifkan Write-Ahead Logging: `PRAGMA journal_mode = WAL;`
   - Sinkronisasi disk: `PRAGMA synchronous = NORMAL;` (memberikan performa I/O tinggi sekaligus aman dari kerusakan struktur database saat crash OS).
   - Foreign key constraints: `PRAGMA foreign_keys = ON;`
   - Batas waktu busy timeout: `PRAGMA busy_timeout = 5000;`
3. **Entitas & Tabel Data Utama (Schema v1):**
   - `installations`: ID instalasi, SID pemilik, versi protokol, environment (LAB/PROD).
   - `repositories`: ID repo, nama, jenis backend, URI aman (ter-redact), ref credential vault, kapabilitas, observasi kapasitas.
   - `jobs`: ID job immutable, nama tampilan, referensi repo, status aktif (*enabled*), timeout.
   - `job_revisions`: Riwayat revisi konfigurasi job (source roots, exclusions, schedule, retention, mirror policy, effective date). Memastikan perubahan konfigurasi hari ini tidak mendistorsi riwayat job masa lalu.
   - `schedule_occurrences`: Daftar jadwal jatuh tempo, tipe (SCHEDULED/MANUAL/CATCHUP), status terminal.
   - `operations` & `operation_phases`: Riwayat eksekusi operasi, attempt number, phase results (PREFLIGHT, BACKUP, MIRROR, RETENTION, CHECK), exit code, durasi.
   - `snapshots`: Inventaris snapshot lokal, snapshot ID Restic, mapping ownership job, ukuran logis, packed added, tags.
   - `mirror_generations`: Riwayat generasi staging dan publikasi folder mirror.
   - `cleanup_plans`: Jurnal rencana penghapusan snapshot (ID spesifik, status review, hasil eksekusi).
   - `analytics_observations`: Seri data titik observasi ukuran fisik repository dan durasi per fase.
   - `evidence_manifests`: Catatan hash SHA256 dari seluruh artefak log dan bukti pengujian per operasi.
4. **Mekanisme Migrasi Skema (Versioned Migration):**
   - Memanfaatkan pragma bawaan `PRAGMA user_version;`.
   - Setiap migrasi skema dieksekusi secara berurutan dalam satu transaksi database (`BEGIN TRANSACTION; ... COMMIT;`).
   - Sebelum migrasi dijalankan, file database otomatis dicadangkan ke `<DataRoot>\metadata\backups\restic_desktop_v{N}_{timestamp}.db`.
   - Jika migrasi gagal, transaksi dibatalkan (*rollback*) dan file cadangan dipulihkan.
5. **Kebijakan Penyimpanan & Retensi Log/Bukti:**
   - **Struktur Log per Operasi:** Disimpan di `<DataRoot>\logs\YYYY-MM\<operation-id>\`:
     - `events.jsonl`: Event terstruktur streaming dengan timestamp UTC dan severity.
     - `engine_raw.log`: Output streaming stdout/stderr langsung dari Restic (sudah tersensor rahasianya).
     - `summary.json` & `summary.txt`: Ringkasan hasil yang mudah dibuka di Notepad.
     - `manifest.sha256`: Checksum integritas seluruh file dalam folder operasi.
   - **Retensi Bukti:**
     - File ringkasan (`summary.txt`, `summary.json`) dan entri database dipertahankan selama **365 hari**.
     - Log mentah berukuran besar (`engine_raw.log`, `events.jsonl`) otomatis dikompresi menjadi format `.gz` setelah berusia **30 hari**.
     - Rutinitas pembersihan log lama tidak pernah menyentuh operasi yang sedang aktif berjalan.

## 3. Alternatif yang Dipertimbangkan
- **Menyimpan Metadata dalam Banyak File JSON Terpisah:**
  - *Alasan Ditolak:* Query agregasi analitik, pengurutan histori, dan pencarian snapshot menjadi sangat lambat dan rawan inkonsistensi saat crash.
- **Menggunakan Database Server Eksternal (PostgreSQL / SQL Server):**
  - *Alasan Ditolak:* Bertentangan dengan prinsip kesederhanaan aplikasi desktop mandiri (*self-contained*). Menambah beban operasional pengguna.

## 4. Konsekuensi & Risiko
- **Positif:**
  - Durabilitas data terjamin dengan proteksi crash consistency.
  - Performa baca-tulis tinggi berkat mode WAL SQLite.
  - Skema berversi memudahkan pembaruan aplikasi di masa depan tanpa kehilangan riwayat data.
- **Risiko & Mitigasi:**
  - *Risiko:* File database membesar seiring banyaknya file dan histori snapshot.
    - *Mitigasi:* Jalankan `PRAGMA optimize;` dan maintenance checkpoint WAL secara berkala di latar belakang saat worker idle.

## 5. Bukti & Kriteria Verifikasi
- Pengujian AC-016: Simulasi pemutusan listrik di tengah operasi; rekonsiliasi startup mendeteksi status interrupsi secara benar dan database tidak korup.
- Pengujian AC-028: Audit log membuktikan `events.jsonl`, `summary.txt`, dan `manifest.sha256` tersusun lengkap dan konsisten dengan database.
- Pengujian AC-034: Skenario upgrade skema dan migrasi database terverifikasi berhasil mempertahankan data masa lalu.
