# ADR-007: Keunikan Kejadian Penjadwalan, Strategi Catch-up, Retry, dan Pembatalan Graceful

- **Status:** ACCEPTED / FROZEN (Disetujui Pengguna Gate G0)
- **Tanggal:** 2026-11-13
- **Pemilik Keputusan:** Pengguna / Product Owner
- **Kategori:** Penjadwalan & Manajemen Proses
- **Requirement Terkait:** F-SCH-01 s/d F-SCH-08, F-BKP-11, F-BKP-12, AC-003, AC-012, AC-013, AC-015, AC-016

---

## 1. Konteks & Masalah
Perilaku penjadwal (*scheduler*) pada laptop dan desktop memiliki karakteristik khusus:
1. Komputer sering berada dalam kondisi tidur (*sleep*), hibernasi, atau dimatikan saat jam jadwal tiba.
2. Ketika laptop dinyalakan kembali, penjadwal tidak boleh memicu banjir eksekusi (*avalanche effect*) yang menjalankan semua jadwal lama yang terlewat sekaligus.
3. Permintaan manual *Run Now* atau retry jaringan tidak boleh menggandakan atau menghapus identitas jadwal resmi, agar data kepatuhan (*SLA compliance*) pada laporan mingguan dan grafik Analitik tetap akurat.
4. Penghentian paksa (*cancel*) harus dilakukan secara elegan (*graceful cancellation*) tanpa meninggalkan proses yatim (*orphan processes*) atau repository lock yang menggantung.

## 2. Keputusan yang Diusulkan
1. **Model Keunikan Kejadian (Schedule Occurrence Uniqueness):**
   - Setiap jadwal yang jatuh tempo diidentifikasi secara unik dan abadi:
     $$\text{Occurrence ID} = \text{Hash}(\text{job\_id}, \text{scheduled\_time\_utc})$$
   - Disimpan secara persisten dalam tabel database SQLite `schedule_occurrences`.
   - Satu occurrence dapat memiliki satu atau beberapa **Attempt** (percobaan):
     - `Attempt 1`: Gagal karena jaringan SMB terputus.
     - `Attempt 2`: Sukses setelah koneksi pulih via auto-retry.
   - Status occurrence ditentukan oleh attempt terminal yang sah. Retry tidak menambah baris occurrence baru.
   - Eksekusi manual *Run Now* menghasilkan record occurrence bertipe `MANUAL`, sehingga tidak menutupi status `MISSED` dari jadwal otomatis yang sempat terlewat.
2. **Kebijakan Catch-up Setelah Sleep / Reboot:**
   - Default kebijakan catch-up adalah **satu kali eksekusi catch-up per job** yang terlewat.
   - Jika laptop mati selama 4 hari (melewati 4 jadwal harian), sistem menandai 3 jadwal awal sebagai `MISSED`, dan hanya mengantrekan 1 jadwal catch-up terbaru untuk hari ini.
   - Penundaan akibat baterai lemah (*on battery*) atau jaringan bertarif (*metered connection*) dicatat sebagai status `DEFERRED`, bukan sukses palsu.
3. **Strategi Retry Terbatas (Bounded Retry with Backoff):**
   - Kegagalan akibat network down, NAS unreachable, atau backend timeout mendapatkan batas retry maksimal (default: 3 kali) dengan jeda bertingkat (*exponential backoff*: 2m, 5m, 15m).
   - Setiap retry adalah attempt terpisah dengan log dan error message yang tercatat utuh.
4. **Pembatalan Graceful (Graceful Cancellation) & Manajemen Job Object:**
   - Worker membungkus seluruh child process Restic dalam **Windows Job Object** (`CreateJobObjectW`).
   - Ketika pengguna menekan tombol **Cancel** di UI:
     - Worker mengirimkan sinyal pembatalan graceful (Ctrl+C / break event melalui `GenerateConsoleCtrlEvent` ke process group).
     - Status operasi beralih ke `CANCELLING`. Restic diberi waktu (grace period 30 detik) untuk menutup koneksi packfile, membersihkan lock internal, dan menulis summary partial.
     - Jika proses tidak berhenti setelah 30 detik, Worker mematikan process tree secara spesifik melalui Job Object (`TerminateJobObject`).
     - **Dilarang keras mengeksekusi `kill` ke seluruh proses bernama `restic.exe`** di sistem, agar tidak mematikan proses backup lain milik pengguna di luar aplikasi.
5. **Rekonsiliasi Crash & Interrupsi:**
   - Jika service terhenti mendadak (misal: listrik padam):
     - Saat startup berikutnya, Worker mendeteksi operasi dengan state `RUNNING` tanpa terminal event dan mengubah statusnya menjadi `INTERRUPTED`.
     - Worker memeriksa integritas repository (*lock reconciliation*) untuk membersihkan lock yang tertinggal milik instance aplikasi sendiri.

## 3. Alternatif yang Dipertimbangkan
- **Mengandalkan Windows Task Scheduler Bawaan Saja:**
  - *Alasan Ditolak:* Kurang memiliki visibilitas event real-time, sulit mengimplementasikan isolasi IPC token, dan tidak dapat membedakan percobaan attempt bertingkat di dalam satu pipeline mutasi aplikasi.
- **Replay Seluruh Jadwal yang Tertinggal:**
  - *Alasan Ditolak:* Membebani I/O mesin secara drastis saat laptop baru menyala dan memicu pemborosan kuota upload remote.

## 4. Konsekuensi & Risiko
- **Positif:**
  - Integritas data analitik dan laporan mingguan 100% konsisten.
  - Pembatalan proses tidak merusak repository lock.
- **Risiko & Mitigasi:**
  - *Risiko:* Restic membutuhkan waktu hingga beberapa puluh detik untuk menghentikan upload chunk besar saat dibatalkan.
    - *Mitigasi:* UI menampilkan status `Membatalkan pekerjaan (CANCELLING)...` dan progress bar yang responsif agar pengguna mengetahui proses penutupan aman sedang berjalan.

## 5. Bukti & Kriteria Verifikasi
- Pengujian AC-003: Klik tombol Run ganda menghasilkan 1 operasi (idempotency tervalidasi).
- Pengujian AC-012: Laptop sleep melewati jadwal, saat bangun hanya 1 catch-up yang berjalan.
- Pengujian AC-015: Pembatalan saat backup sedang mengunggah data; proses berhenti aman, status `CANCELLED`, tidak ada proses liar tertinggal.
