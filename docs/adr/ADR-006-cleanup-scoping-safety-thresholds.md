# ADR-006: Batasan Lingkup Cleanup, Ambang Batas Persetujuan (Safety Thresholds), dan Proteksi Snapshot

- **Status:** ACCEPTED / FROZEN (Disetujui Pengguna Gate G0)
- **Tanggal:** 2026-11-13
- **Pemilik Keputusan:** Pengguna / Product Owner
- **Kategori:** Manajemen Retensi & Perlindungan Data
- **Requirement Terkait:** F-RET-01 s/d F-RET-11, F-JOB-07, AC-023, AC-024, AC-025, AC-026, AC-027

---

## 1. Konteks & Masalah
Operasi pembersihan (*forget* dan *prune*) adalah jalur destruktif yang menghapus titik pemulihan (*snapshots*) dan data fisik repository. Kesalahan dalam filtering, bug konfigurasi, atau anomali jam sistem dapat menyebabkan terhapusnya data penting secara permanen.

Tantangan kritis yang harus diselesaikan:
1. Satu repository dapat digunakan bersama oleh beberapa job atau bahkan aplikasi lain. Pembersihan otomatis tidak boleh menyentuh snapshot milik job lain atau snapshot *unmanaged* (dibuat manual via CLI).
2. Perubahan kebijakan retensi atau kesalahan jam sistem (jam melompat ke masa depan) tidak boleh menghapus seluruh riwayat backup dalam sekejap.
3. Snapshot terakhir yang sukses (*last known successful snapshot*) tidak boleh terhapus dalam kondisi apa pun jika backup terbaru sedang gagal.
4. Pemisahan antara *forget* (penghapusan indeks snapshot) dan *prune* (repack dan pembersihan fisik data pack).

## 2. Keputusan yang Diusulkan
1. **Identitas Kepemilikan & Tagging Snapshot:**
   - Setiap snapshot yang dibuat oleh Restic Desktop wajib disematkan tag standar:
     - `app:<installation-id>`
     - `job:<job-id>`
     - `policy-rev:<revision-id>`
   - Kebijakan retensi otomatis (`keep-within 30d`) **hanya mengevaluasi snapshot yang memiliki tag `job:<job-id>` yang cocok**. Snapshot tanpa tag aplikasi (*unmanaged*) diabaikan secara total dari pembersihan otomatis.
2. **Proses Dua Tahap: Preview (Plan) & Commit:**
   - Operasi cleanup tidak mengeksekusi penghapusan dinamis langsung ke engine Restic.
   - **Tahap Plan:** Worker menganalisis snapshot yang ada terhadap kebijakan retensi, menyusun daftar ID snapshot spesifik yang diusulkan untuk dihapus, dan menyimpannya sebagai `cleanup_plan_id` di database SQLite.
   - **Tahap Commit:** Eksekusi Restic forget memanggil penghapusan hanya untuk daftar `snapshot-id` eksplisit yang tertera di plan. Engine tidak dipanggil dengan argumen filter luas yang tidak terkendali.
3. **Aturan Proteksi Mutlak (Inviolable Rules):**
   - **Proteksi Snapshot Terakhir:** Snapshot sukses paling mutakhir milik suatu job tidak boleh dihapus, bahkan jika usianya sudah melewati batas waktu retensi (misal: mesin tidak pernah dibackup selama 40 hari).
   - **Proteksi Anomali Waktu:** Snapshot dengan timestamp di masa depan (*future timestamp*) menahan proses cleanup dan memicu peringatan error waktu sistem.
   - **Penahanan Saat Backup Gagal:** Jika eksekusi backup hari ini gagal atau berstatus parsial, snapshot lama tidak dibersihkan sampai ada snapshot pengganti yang sukses penuh.
4. **Ambang Batas Keamanan (Safety Thresholds) yang Memerlukan Konfirmasi:**
   - **First Cleanup Execution:** Eksekusi cleanup pertama kali pada suatu job selalu berstatus `REQUIRES_USER_REVIEW` di UI; tidak berjalan otomatis di latar belakang tanpa konfirmasi awal.
   - **Ambang Penghapusan Massal:** Jika suatu rencana cleanup mengusulkan penghapusan lebih dari **50% dari total snapshot job yang ada**, atau lebih dari **10 snapshot sekaligus**, status otomatis ditahan (*HELD_FOR_REVIEW*). UI menampilkan daftar snapshot dan meminta konfirmasi manual pengguna sebelum penghapusan diizinkan.
   - **Perubahan Kebijakan Retensi:** Setiap pengubahan durasi retensi yang mempersempit jangka simpan mewajibkan peninjauan plan di UI.
5. **Pemisahan Operasi Forget dan Prune:**
   - *Forget* hanya menghapus referensi snapshot. Status kapasitas disk belum berkurang.
   - *Prune* (repack data pack) dijalankan sebagai operasi terpisah dengan frekuensi lebih jarang (misal: mingguan atau bulanan) karena memakan I/O tinggi.
   - Prune ditolak jika backend berstatus *append-only* atau memiliki lock eksternal yang aktif.
   - Tidak pernah melakukan `--force unlock` otomatis.

## 3. Alternatif yang Dipertimbangkan
- **Menjalankan `restic forget --prune --keep-daily 30` Langsung:**
  - *Alasan Ditolak:* Berisiko tinggi. Jika ada anomali argumen atau jam sistem salah, Restic dapat menghapus snapshot tanpa ada catatan audit sebelum aksi terjadi.
- **Mengizinkan Cleanup Menghapus Snapshot Unmanaged:**
  - *Alasan Ditolak:* Melanggar F-RET-02. Pengguna mungkin memiliki snapshot cadangan manual yang dibuat sebelum migrasi sistem.

## 4. Konsekuensi & Risiko
- **Positif:**
  - Risiko kehilangan data akibat kesalahan retensi ditekan hingga mendekati nol.
  - Setiap penghapusan snapshot memiliki catatan audit rencana (`plan`) dan hasil eksekusi (`result`) yang dapat ditelusuri di log.
- **Risiko & Mitigasi:**
  - *Risiko:* Snapshot dapat menumpuk jika ambang batas terpicu dan pengguna tidak membuka UI untuk konfirmasi.
    - *Mitigasi:* Notifikasi sistem dan badge status pada Overview menandai `Cleanup Blocked / Review Needed` secara jelas.

## 5. Bukti & Kriteria Verifikasi
- Pengujian AC-023: Snapshot job lain dan snapshot unmanaged tetap utuh saat cleanup job tertentu dieksekusi.
- Pengujian AC-024: Simulasi jam sistem melompat 2 bulan ke depan; sistem menahan cleanup massal dan membunyikan alarm audit.
- Pengujian AC-027: Pada backend append-only atau saat ada lock aktif, tombol/operasi prune diblokir secara terhormat tanpa merusak repository.
