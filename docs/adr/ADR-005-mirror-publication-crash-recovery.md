# ADR-005: Algoritme Publikasi Mirror Generasi, Pengelolaan Kapasitas Puncak, dan Pemulihan Crash

- **Status:** ACCEPTED / FROZEN (Disetujui Pengguna Gate G0)
- **Tanggal:** 2026-11-13
- **Pemilik Keputusan:** Pengguna / Product Owner
- **Kategori:** Arsitektur Penyimpanan & Durabilitas Data
- **Requirement Terkait:** F-MIR-01 s/d F-MIR-10, F-RES-03, F-RES-04, AC-020, AC-021, AC-022

---

## 1. Konteks & Masalah
Fitur Mirror berfungsi menyediakan salinan file biasa (*ordinary plain files*) yang dapat langsung dibuka pengguna tanpa perlu menjalankan proses restore Restic.
Tantangan teknis mirror pada sistem operasi Windows (NTFS):
1. Proses penulisan mirror tidak boleh menimpa salinan sukses sebelumnya secara langsung di tempat (*in-place overwrite*), karena jika proses terhenti di tengah jalan (misal: listrik padam atau kehabisan disk), salinan lama menjadi rusak/campur aduk.
2. Windows filesystem tidak memiliki transaksi atomic multi-rename bawaan. Klaim atomisitas tidak boleh dibuat tanpa algoritme jurnal yang teruji.
3. Selama proses pembuatan mirror baru, kapasitas disk puncak (*peak disk space*) membutuhkan ruang untuk salinan generasi lama ditambah generasi baru yang sedang di-staging.
4. Folder mirror harus dilindungi oleh marker kepemilikan agar proses cleanup tidak salah menghapus folder lain di luar kendali aplikasi.

## 2. Keputusan yang Diusulkan
1. **Model Generasi Staging (Generation Staging):**
   - Struktur folder mirror pada volume NTFS lokal:
     ```text
     <MirrorRoot>\<job-id>\
       ownership.json               # Marker kepemilikan aplikasi & job ID
       publication.json             # Jurnal status generasi terpublikasi
       generations\<generation-id>\ # Direktori staging hasil restore snapshot
         <source-alias>\...
       Latest                       # Titik akses generasi sukses aktif
     ```
   - Setiap generasi baru diekstrak ke dalam folder unik: `generations\<generation-id>\`.
   - Proses ekstraksi dilakukan melalui engine restore Restic yang menargetkan folder staging baru tersebut secara eksklusif.
2. **Jurnal Publikasi & Algoritme Transisi:**
   - **Langkah 1 (Validasi Staging):** Restore snapshot selesai dengan exit code 0, bukti summary lengkap, dan pemeriksaan struktur folder valid.
   - **Langkah 2 (Commit Journal):** Worker menulis state publikasi baru ke `publication.json.tmp`, melakukan *flush*, lalu mengganti `publication.json` secara atomik (`File.Replace`). Jurnal ini mencatat: `committed_generation_id`, `snapshot_id`, dan timestamp.
   - **Langkah 3 (Pembaruan Pointer `Latest`):**
     - Pada NTFS Windows, folder `Latest` diimplementasikan sebagai **NTFS Directory Junction** (`DeviceIoControl` dengan kode kontrol `FSCTL_SET_REPARSE_POINT`) yang menunjuk ke target generasi ter-commit.
     - Pembaruan junction dilakukan dengan membuat pointer temporer `Latest.tmp` lalu menggantikan pointer aktif, atau menghapus dan membuat ulang junction dalam operasi mikro terkontrol.
     - Jika junction tidak dapat dibuat (misal kebijakan sistem terbatas), fallback menggunakan folder link yang divalidasi dengan status jurnal.
3. **Penanganan Crash & Rekonsiliasi Saat Startup:**
   - Saat Worker menyala, Worker membaca `publication.json`:
     - Jika folder `Latest` menunjuk ke generasi yang belum tercatat sebagai committed di jurnal, pointer `Latest` diarahkan kembali ke generasi valid terakhir (*last known good*).
     - Folder generasi yang berstatus `INCOMPLETE` atau *orphan* ditandai untuk dibersihkan setelah batas waktu aman (retensi staging).
4. **Perhitungan Kapasitas Puncak (Peak Disk Preflight):**
   - Sebelum fase mirror dimulai, preflight menghitung:
     $$\text{Ruang Dibutuhkan} = \text{Ukuran Logis Snapshot} + \text{Cadangan Minimum (10-20\%)} + \text{Ukuran Generasi Aktif}$$
   - Jika sisa ruang disk pada volume mirror kurang dari kebutuhan tersebut, Worker **membatalkan fase mirror** dengan status `FAILED/BLOCKED` disertai notifikasi kapasitas, sementara hasil fase **BACKUP snapshot utama tetap berstatus SUCCESS**.
5. **Proteksi Marker Kepemilikan (`ownership.json`):**
   - Setiap root job mirror memiliki file `ownership.json` yang memuat UUID instalasi, ID repo, dan ID job.
   - Rutinitas pembersihan generasi lawas (*garbage collection*) wajib memverifikasi keberadaan marker ini sebelum menghapus subfolder mana pun. Penghapusan berbasis nama share atau wildcard tanpa validasi reparse-point dilarang keras.

## 3. Alternatif yang Dipertimbangkan
- **Restore Langsung Menimpa Folder Tunggal:**
  - *Alasan Ditolak:* Sangat berbahaya. Jika restore gagal di 50%, pengguna kehilangan salinan lengkap sebelumnya dan ditinggalkan dengan folder berstatus korup/parsial.
- **Hardlink / Reflink Optimization untuk v1:**
  - *Alasan Ditolak:* Membutuhkan penanganan kompleks terhadap atribut NTFS dan berisiko merusak generasi lama bila file termodifikasi. Sesuai F-MIR-06, optimasi ini ditunda ke P1 setelah baseline terbukti stabil.

## 4. Konsekuensi & Risiko
- **Positif:**
  - Folder `Latest` selalu menyajikan data yang 100% konsisten dan lengkap.
  - Salinan sebelumnya tetap aman jika terjadi kegagalan backup/mirror baru.
- **Risiko & Mitigasi:**
  - *Risiko:* Kebutuhan kapasitas disk lokal menjadi dua kali lipat ukuran dataset saat staging berjalan.
    - *Mitigasi:* Estimasi kebutuhan ruang ditampilkan secara transparan di UI, dan preflight mencegah volume disk terisi hingga 100%.

## 5. Bukti & Kriteria Verifikasi
- Pengujian AC-020: Mirror pertama dan kedua berhasil dipublikasikan, folder `Latest` selalu menunjuk ke snapshot paling mutakhir.
- Pengujian AC-021: Simulasi crash/disk penuh saat staging mirror; folder lama tetap utuh, status agregat mencatat PARTIAL (bila required), dan rekonsiliasi startup berhasil memulihkan pointer `Latest`.
- Pengujian AC-022: Upaya penghapusan pada folder tanpa `ownership.json` ditolak keras oleh Worker.
