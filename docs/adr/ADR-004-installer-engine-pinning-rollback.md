# ADR-004: Struktur Installer, Pinning Binary Engine/Helper, Update, dan Kebijakan Uninstall

- **Status:** ACCEPTED / FROZEN (Disetujui Pengguna Gate G0)
- **Tanggal:** 2026-11-13
- **Pemilik Keputusan:** Pengguna / Product Owner
- **Kategori:** Deployment & Packaging
- **Requirement Terkait:** F-INS-01, F-INS-02, F-INS-03, F-INS-04, F-INS-05, F-INS-08, F-BE-10, AC-001, AC-034, AC-040

---

## 1. Konteks & Masalah
Restic Desktop mengandalkan binary Restic resmi sebagai mesin deduplikasi dan kriptografi backup, serta helper pendukung (misal: rclone untuk transport backend tertentu).

Diperlukan kepastian:
1. Binary engine resmi dipin ke versi dan digest SHA256 yang tervalidasi agar perilaku backup deterministik dan tidak berubah diam-diam akibat update eksternal.
2. Pengguna tidak memerlukan instalasi SDK atau compiler manual untuk mengoperasikan produk.
3. Struktur instalasi memisahkan biner sistem, direktori data aplikasi, dan repository backup.
4. Pembaruan (*upgrade*) memiliki mekanisme cadangan metadata otomatis dan rollback.
5. Proses uninstall secara default menjaga (*preserve*) data backup, mirror, recovery kit, dan riwayat operasional, bukan menghapusnya tanpa izin.

## 2. Keputusan yang Diusulkan
1. **Format Paket Installer:**
   - Paket installer Windows x64 mandiri (*offline bundle*) menggunakan **Inno Setup** atau **WiX Toolset (MSI)**.
   - Installer memuat biner aplikasi UI (WPF), biner Windows Service, binary engine Restic resmi, dan helper rclone yang telah dipin.
   - Pendaftaran Windows Service (`ResticDesktopWorker`) dilakukan secara otomatis saat instalasi dengan hak Administrator (UAC elevation).
   - Status penandatanganan kode (*code-signing*) dicatat secara jujur dalam metadata: build pengembangan berstatus *development unsigned* dan tidak dipasarkan sebagai *trusted signed release* sebelum sertifikat resmi disematkan.
2. **Pinning Engine & Helper:**
   - **Restic Engine:** Dipin pada versi rilis stabil resmi (misal: Restic v0.17.3 x64 Windows). Checksum SHA256 diverifikasi keras sebelum pembungkusan paket dan divalidasi oleh Worker sebelum eksekusi pertama.
   - **Helper rclone:** Versi stabil resmi (x64 Windows) dipin dengan checksum SHA256 untuk transport BE-10.
   - **OpenSSH:** Memanfaatkan klien Windows OpenSSH bawaan (`C:\Windows\System32\OpenSSH\ssh.exe`) yang terverifikasi, atau biner OpenSSH terisolasi dengan checksum tetap.
   - Engine tidak melakukan self-update di latar belakang saat aplikasi berjalan.
3. **Pemisahan Tata Letak Direktori (Directory Separation):**
   - **Lokasi Biner Aplikasi:** `C:\Program Files\ResticDesktop\` (hanya dapat dimodifikasi oleh Administrator).
   - **Lokasi Data Root Aplikasi:** Default ke `C:\ProgramData\ResticDesktop\` (dapat dikonfigurasi saat First Run Setup untuk kebutuhan LAB).
     ```text
     <DataRoot>\
       metadata\    # SQLite database, journal WAL, backup metadata
       vault\       # DPAPI protected credential vault
       logs\        # Log per-operation, raw engine output, weekly reports
       temp\        # Direktori per-operation isolasi
       cache\       # Cache restic yang dibatasi ukurannya
       diagnostics\ # Sanitized export bundle
     ```
   - **Lokasi Repository, Source, dan Mirror:** Disimpan di luar Data Root aplikasi pada volume yang ditentukan pengguna. Tidak pernah bercampur dalam folder Program Files atau subdirektori sumber.
4. **Kebijakan Upgrade & Rollback:**
   - Sebelum installer memperbarui biner dan skema database, Worker memvalidasi bahwa tidak ada proses backup/restore yang sedang aktif.
   - Snapshot cadangan database metadata SQLite dibuat otomatis (`metadata_backup_vX.db`) sebelum migrasi skema diterapkan.
   - Jika proses migrasi gagal, installer memulihkan file database ke kondisi semula (*rollback*).
5. **Kebijakan Uninstall (Preserve by Default):**
   - Prosedur *Uninstall* standar hanya menghapus:
     - Biner di `Program Files`.
     - Registrasi Windows Service dan Shortcut menu.
   - Prosedur *Uninstall* secara eksplisit **mempertahankan**:
     - Database metadata SQLite, riwayat pekerjaan, dan log.
     - Kredensial vault dan file Recovery Kit.
     - Direktori repository backup dan direktori mirror.
   - Opsi penghapusan menyeluruh (*data purge*) hanya tersedia melalui tindakan konfirmasi terpisah dengan peringatan risiko kehilangan data secara tegas.

## 3. Alternatif yang Dipertimbangkan
- **Mengunduh Restic Saat Runtime (Dynamic Download):**
  - *Alasan Ditolak:* Menghalangi instalasi offline, rentan terhadap kegagalan jaringan, dan berisiko terjadinya *supply chain attack* jika biner yang diunduh berbeda hash.
- **Menghapus Seluruh Folder Data Saat Uninstall:**
  - *Alasan Ditolak:* Pelanggaran terhadap DEC-05 dan F-INS-05. Tindakan ini berisiko menghapus riwayat audit atau recovery material yang krusial bagi kelangsungan data pengguna.

## 4. Konsekuensi & Risiko
- **Positif:**
  - Instalasi deterministik dan dapat direproduksi (*reproducible build*).
  - Keamanan data terjamin karena repository dan kredensial terlindungi saat siklus hidup instalasi/uninstalasi.
- **Risiko & Mitigasi:**
  - *Risiko:* Ukuran installer lebih besar karena menyertakan biner engine Restic dan helper rclone (~50-80 MB).
    - *Mitigasi:* Ukuran ini sangat wajar untuk aplikasi desktop modern dan menjamin kesiapan offline tanpa ketergantungan koneksi internet saat instalasi.

## 5. Bukti & Kriteria Verifikasi
- Pengujian AC-001: Instalasi bersih pada Windows 11 berhasil tanpa membutuhkan .NET SDK manual di pihak pengguna.
- Pengujian AC-034: Skenario upgrade skema dan pengujian uninstall default membuktikan repository, file mirror, dan riwayat operasi tetap utuh.
- Pengujian AC-040: Pengecekan manifest membuktikan biner Restic dan helper memiliki SHA256 yang cocok dengan sumber resmi.
