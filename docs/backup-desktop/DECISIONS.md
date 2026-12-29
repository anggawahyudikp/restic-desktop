# Decision log — Restic Desktop

Status: draft 0.4, 12 November 2026. Ini catatan keputusan produk; bukan izin menjalankan implementasi.

## Disepakati pengguna

| ID | Keputusan |
|---|---|
| D-001 | UI native Windows. |
| D-002 | Produk umum untuk berbagai pengguna dan penyimpanan. |
| D-003 | Pemasangan dan stabilisasi pertama pada laptop ini. |
| D-004 | Mulai dengan data contoh lokal, kemudian satu share NAS terpilih dengan akses baca. |
| D-005 | Setelah stabil, pemasangan aplikasi dan backup baru pada VM104. |
| D-006 | Semua backend resmi Restic tersedia melalui UI pada versi stabil pertama. |
| D-007 | Satu pemilik instalasi melalui akun Windows; tanpa akun dan role aplikasi terpisah. |
| D-008 | Restore v1 ke folder baru. Tidak ada restore in-place. |
| D-009 | Agent lain mengimplementasikan; agent percakapan ini mengaudit. |
| D-010 | Pengguna menyukai UI myBCA dan menolak font/ikon/layout yang terasa template AI. Riset referensi diminta dilakukan melalui internet. |
| D-011 | Pengguna menyetujui menu Analitik dengan tiga grafik: hasil backup harian, pertumbuhan repository, durasi pekerjaan; filter 7/30 hari atau custom; tabel detail dan tampilan ringkas. |

| D-012 | Nama aplikasi: Restic Desktop. |
| D-013 | Tetap menggunakan C# WPF setelah mempertimbangkan Rust; detail runtime, worker, database dan IPC tetap memerlukan ADR. |

## Baseline usulan yang belum dibekukan

| ID | Usulan | Alasan / dampak |
|---|---|---|
| P-001 | Ditutup oleh D-012 | Nama aplikasi telah dipilih: Restic Desktop; tidak mengklaim sebagai produk resmi proyek restic. |
| P-002 | C# WPF disepakati melalui D-013; .NET 10 LTS, worker Windows Service, SQLite, IPC lokal masih baseline teknis usulan | Detail implementasi memerlukan ADR dan platform gate. |
| P-003 | Indonesia default + English | Produk umum dan penggunaan operator saat ini. |
| P-004 | Mirror optional; staging generation pada lokal NTFS | Menjaga salinan sebelumnya ketika restore gagal; overhead disk lebih besar. |
| P-005 | Default retensi 30d, arsip bukti 365 hari, kompres raw setelah 30 hari | Mengambil kebutuhan historis sebagai nilai awal yang dapat diubah. |
| P-006 | Default concurrency satu pipeline; source lokal/USB/SMB | Membatasi resource dan kompleksitas konflik operasi. |
| P-007 | Target soak 7 hari, >=7 scheduled runs, >=2 reboot, semua P0 dan backend evidence PASS | Definisi konkret kandidat stabil; bukan hasil uji saat ini. |
| P-008 | Notifikasi lokal + laporan persisten v1; integrasi notifikasi eksternal P1 | Akses user saat logout tidak dijanjikan oleh toast. |
| P-009 | Tidak ada arbitrary command/hook editor pada v1 | Menjaga input source/error tidak menjadi shell; fitur core tetap tersedia melalui typed actions. |
| P-010 | Visual baseline merujuk UI_DESIGN_BRIEF; kandidat Nunito Sans dan token biru masih usulan | Nama font asli myBCA tidak terverifikasi; font, ikon dan empat layar termasuk Analitik perlu review pemilik produk. |

## Keputusan teknis yang memerlukan ADR

1. Worker identity dan isolasi credential pada local owner, SMB, SFTP dan provider cloud.
2. Installer format, signing, versi Restic dan helper yang dipin.
3. Batas warning/stop kapasitas dan ambang cleanup yang perlu review.
4. Algoritme mirror publication yang crash-recoverable.
5. Endpoint/account/namespace uji nyata tiap backend dan biaya trial.
6. OS VM104 saat deployment baru. Windows 10 Pro historis belum dapat diasumsikan sebagai target vendor-supported untuk runtime usulan.

## Batas otorisasi

PRD tidak mengotorisasi perubahan server/NAS, memulai backup produksi, menghapus repo lama, memformat disk, mengganti OS, memasang helper global, membuat cloud resources berbayar, atau mengirim notifikasi kepada pihak lain. Semua ini diselesaikan sebagai rencana konkret dan tindakan tahap pelaksanaan yang disetujui kemudian.

## Cara merevisi

- Semua perubahan status disertai tanggal dan sumber keputusan pengguna.
- Requirement ID yang berubah dicatat, tidak dihapus untuk membuat acceptance seolah lulus.
- Scope yang diturunkan dari wajib menjadi deferred memerlukan persetujuan eksplisit pemilik produk.
- Saat baseline disetujui, freeze versi 1.0 PRD; revisi berikutnya menaikkan versi dokumen dan menjelaskan dampak gate.
