# Arah visual UI — acuan myBCA

Versi 0.4, 12 November 2026. Arahan pengguna: tampilan tidak terasa sebagai template AI; pengguna menyukai UI myBCA, termasuk perhatian pada font dan ikon. Riset menggunakan internet sesuai permintaan pengguna; tidak memakai akun atau data perbankan pengguna.

**Status:** myBCA disepakati sebagai referensi selera. Pilihan font final, ikon final, token warna, dan mockup desktop masih usulan untuk review visual. Tidak ada aplikasi atau mockup final yang dibuat oleh pembaruan dokumen ini.

## 1. Referensi yang benar-benar ditelaah

Sumber utama adalah artikel resmi BCA tanggal **20 Februari 2025** dan tiga gambar antarmuka yang ditautkan di artikel. Ini referensi publik bertanggal, bukan klaim bahwa seluruh versi aplikasi per November 2026 identik.

- [Artikel tampilan myBCA](https://www.bca.co.id/id/informasi/news-and-features/2025/02/20/03/57/mybca-hadir-dengan-tampilan-baru-yang-lebih-modern-dan-intuitif)
- [Gambar resmi: menu Produk Perbankan](https://pustaka.bca.co.id/News/news-and-features/detail/20250220-new-mybca-1.png)
- [Gambar resmi: Akun Saya](https://pustaka.bca.co.id/News/news-and-features/detail/20250220-new-mybca-2.png)
- [Gambar resmi: Aktivitas](https://pustaka.bca.co.id/News/news-and-features/detail/20250220-new-mybca-3.png)
- [Artikel resmi pengaturan menu utama, 30 Juli 2025](https://www.bca.co.id/id/informasi/edukatips/2025/07/30/08/21/transaksi-lebih-sat-set-akses-instan-dan-menu-utama-mybca-bisa-diatur-sesukamu)

Ketiga gambar antarmuka dibuka dan ditelaah secara visual. Gambar adalah materi ilustrasi pada perangkat dengan perspektif; jangan mengambil kemiringan teks atau bayangan mockup ponsel sebagai spesifikasi font/shadow aplikasi desktop.

## 2. Observasi referensi dan penerjemahan desain

| Terlihat pada gambar resmi | Arah untuk Restic Desktop — usulan desain kita |
|---|---|
| Header biru, konten dominan putih | Header berwarna terkendali; area kerja terang dan mudah dibaca |
| Panel konten bersudut membulat | Panel utama lembut, bukan kotak dashboard yang seluruhnya terpisah |
| Ikon fitur berwarna pada bidang biru muda | Piktogram khusus untuk aksi utama; satu sistem visual konsisten |
| Ikon utilitas lebih sederhana | Ikon kecil untuk filter, detail, pengaturan, dan navigasi |
| Teks judul jelas dan bentuk huruf terasa lunak | Sans-serif yang terbuka dan sedikit rounded; hierarki ukuran/weight terbatas |
| Aktivitas berbentuk baris dengan tanggal, uraian, status | History backup berkelompok tanggal, row ringkas, status dan detail dapat dibuka |
| Status memakai label berwarna | Badge ringkas dengan teks; warna tidak menjadi satu-satunya pembeda |
| Konten detail dapat dipindai berurutan | Rincian job/fase memakai label-nilai dan urutan yang stabil |

Observasi di atas adalah interpretasi visual terhadap gambar yang dirujuk. Nilai warna, dimensi, dan font pada bagian berikut adalah rancangan produk kita, bukan token resmi BCA.

## 3. Karakter yang dituju

Bahasa tampilan: **rapi, tenang, mudah dikenali, dan matang sebagai aplikasi operasional**. Ringkasan singkat di bagian atas, aksi utama jelas, rincian teknis tersedia ketika diperlukan.

Hal berikut tidak memenuhi arah pengguna:

- Dashboard yang seluruh ruangnya berisi kartu KPI sama besar dan ikon dekoratif berulang.
- Heading besar bergaya landing page, teks promosi, sapaan otomatis, atau skor 'keamanan' tanpa arti.
- Warna ungu/neon, glow, glassmorphism, dan gradient dekoratif yang mendominasi semua area.
- Seluruh ikon berupa emoji atau paket outline acak tanpa penyesuaian ukuran/ketebalan.
- Font dipilih hanya karena menjadi default template AI atau toolkit. Inter/Roboto/Segoe bukan otomatis dilarang, tetapi pilihan font harus ditinjau dari sample nyata dan mempunyai alasan.
- Seluruh label bold, seluruh tombol pill, atau setiap baris dibungkus card besar.

Produk memakai nama dan aset sendiri. Logo, maskot, simbol QRIS, kartu bank, dan ilustrasi BCA tidak menjadi aset aplikasi backup. Kebutuhan backup diterjemahkan menjadi bentuk yang relevan.

## 4. Tipografi — belum final

Nama font yang dipakai myBCA **belum terverifikasi** dari referensi publik yang ditelaah. Agent dilarang menyatakan suatu font sebagai font resmi myBCA berdasarkan kemiripan screenshot.

### Usulan untuk review pertama

- Kandidat utama: **Nunito Sans**, Regular / SemiBold / Bold; dipilih sebagai percobaan bentuk huruf yang lembut dan tetap terbaca. Ini kandidat produk kita, bukan identifikasi font myBCA.
- Fallback Windows: Segoe UI; fallbacks dan perubahan metrik harus diuji agar tidak mengubah layout.
- Path, snapshot ID dan raw log: satu font monospace yang terverifikasi tersedia/berlisensi, misalnya Consolas pada Windows.
- Agent memverifikasi berkas font, lisensi, distribusi, dan rendering WPF. Jangan mengasumsikan semua variable font/format web dapat langsung dibundel ke WPF.
- Gunakan string panjang, bahasa Indonesia/English, `0 O 1 I l`, angka kapasitas, timestamp, UNC, dan snapshot ID untuk penilaian tipografi.

Sumber kandidat: [Nunito Sans](https://fonts.google.com/specimen/Nunito+Sans), [berkas lisensi pada Google Fonts](https://github.com/google/fonts/blob/main/ofl/nunitosans/OFL.txt). Penggunaan font final harus mengikuti license inventory proyek.

### Skala awal usulan, dalam Windows DIP

| Peran | Ukuran / weight |
|---|---|
| Judul halaman | 26 / SemiBold |
| Nilai ringkasan utama | 28–32 / SemiBold; bukan heading pemasaran |
| Judul section | 18 / SemiBold |
| Nama job / judul row | 15 / SemiBold |
| Body, tombol, tabel utama | 14–15 / Regular atau SemiBold sesuai fungsi |
| Metadata dan label tambahan | 12–13 / Regular; bukan teks utama yang terlalu kecil |
| Detail teknis monospace | 12–13; dapat diperbesar |

Tidak menggunakan letter-spacing lebar untuk semua label kecil. Angka dalam tabel menggunakan alignment yang konsisten; pilih tabular numerals bila font/rendering mendukung. Ukuran final ditentukan pada proof DPI 100/150/200%, bukan dari screenshot ponsel yang dimiringkan.

## 5. Warna — palet awal produk kita

| Token | Nilai usulan | Fungsi |
|---|---|---|
| Brand.Primary | `#0B5FA5` | Aksi utama dan selected state |
| Brand.Deep | `#084774` | Header dan penekanan kuat |
| Accent.Teal | `#21A8B6` | Detail piktogram/aksen terbatas |
| Accent.Warm | `#F3C64E` | Detail piktogram, bukan warna status utama |
| Background | `#F4F8FB` | Kanvas desktop |
| Surface | `#FFFFFF` | Area kerja, form, list |
| Surface.Subtle | `#EAF4FC` | Container ikon/selection lembut |
| Text.Primary | `#18384F` | Nama job, informasi penting |
| Text.Secondary | `#53697B` | Metadata |
| Border | `#DDE7EF` | Pemisah ringan |
| Success | `#17643C` pada `#E6F5EC` | Status sukses |
| Warning | `#805700` pada `#FFF2CF` | Warning/partial sesuai label |
| Error | `#B33632` pada `#FDEBE9` | Status gagal |

Palet ini bukan hasil ekstraksi kode warna myBCA. Semua pasangan teks/latar, focus ring dan disabled states harus dinilai kontras dan keterbacaannya sebelum disetujui. Status selalu mempunyai teks/ikon pendamping. Dark theme memakai token semantik tersendiri dan tidak sekadar membalik warna.

Gradient tonal biru boleh dipakai secara terbatas pada header/ringkasan utama bila disetujui dalam visual baseline. Area tabel, form dan log tetap memakai bidang yang stabil, tanpa background pattern yang mengurangi keterbacaan.

## 6. Sistem ikon

Dua peran visual, satu bahasa bentuk:

1. **Aksi utama:** piktogram flat berwarna, bentuk sederhana, detail sedikit, ukuran artwork sekitar 28–32 DIP pada bidang 44–52 DIP. Palet dibatasi biru/teal/aksen hangat.
2. **Utilitas:** ikon sederhana 16/20/24 DIP, bobot optik seragam, stroke awal sekitar 1,5–1,75 DIP untuk ikon outline yang sesuai ukuran.

Peta konsep awal:

| Aksi | Piktogram yang dimaksud |
|---|---|
| Backup | Folder dengan arah masuk ke penyimpanan |
| Restore | Folder dengan arah pemulihan keluar |
| Repository | Penyimpanan bertingkat/cloud sesuai konteks |
| Snapshot | Versi bertumpuk dengan penanda waktu |
| Mirror | Dua folder dengan satu arah, bukan panah sinkronisasi dua arah |
| History | Daftar kejadian dan waktu |
| Reports | Dokumen dengan baris ringkasan |
| Check | Penanda pemeriksaan integritas; tidak menyatakan seluruh sistem aman |

Aset dibuat sendiri atau menggunakan keluarga berlisensi yang dipilih dan diolah secara konsisten. Agent mencatat sumber/lisensi. Tidak memakai ikon BCA, emoji, variasi perspektif 3D acak, atau mencampur outline/filled tanpa aturan. Setiap ikon penting disertai label dan accessible name.

## 7. Layout desktop

- Left navigation tetap untuk Windows, dikelompokkan menjadi area utama, data, audit dan aplikasi. Jangan mengubah aplikasi menjadi layar ponsel yang diregangkan.
- Header berisi judul, environment LAB/PRODUCTION, worker status dan waktu observasi; informasi ini tidak digantikan elemen dekoratif.
- Ringkasan utama cukup satu area yang menonjol: hasil siklus terakhir dan masalah yang perlu diperiksa. Counters hanya yang berguna.
- Quick actions dapat meniru kemudahan akses fitur myBCA: Backup, Restore, Snapshots, Reports. Besar secukupnya; tidak memenuhi seluruh dashboard.
- Di bawahnya, daftar job yang ringkas. Perbedaan backup/mirror/retensi tidak disembunyikan demi kesederhanaan visual.
- History memakai kelompok tanggal, row dengan nama job, waktu/durasi, label status dan akses detail. Tabel teknis tetap tersedia untuk perbandingan banyak job.
- Analitik memakai tiga grafik sederhana dengan filter dan tabel bukti. Pertahankan ruang putih, unit/tanggal terbaca, palet status yang konsisten, dan gap data; tanpa dashboard penuh KPI/donut/efek dekoratif. Definisi angka mengikuti ANALYTICS_SPEC.
- Detail menggunakan tabs/sections dan label-nilai yang rapi. Form panjang dibagi langkah yang jelas tanpa menyembunyikan konsekuensi.

Ukuran awal usulan: shell minimum sekitar 1100×720 DIP dengan mode compact yang disesuaikan untuk layar 1366×768; navigation 210–230 DIP; spacing memakai kelipatan 4/8; gap section 20–24; radius panel 12–16; radius kontrol 8–10. Nilai final ditinjau terhadap scaling Windows agar tidak ada kontrol terpotong.

## 8. Interaksi dan microcopy

- Gunakan satu aksi primer per konteks. Tombol seperti `Jalankan backup`, `Pulihkan ke folder baru`, dan `Lihat laporan` menjelaskan akibatnya.
- State loading menyebut pekerjaan yang sedang dilakukan; tidak memakai animasi palsu atau persentase yang tidak berasal dari engine.
- Animasi singkat dan fungsional, usulan 120–180 ms; progress engine tidak diberi smoothing yang menyembunyikan stall. Hormati pengurangan animasi OS.
- Focus ring jelas. Hover/pressed/disabled memakai token yang konsisten. Disabled action disertai alasan yang dapat diketahui lewat keyboard.
- Confirmation destruktif menyebut target dan daftar dampak aktual; tidak berupa dialog generik 'Apakah Anda yakin?'.
- Nama teknis, exit code, snapshot ID dan evidence tetap dapat diperluas/disalin. Penyederhanaan visual tidak menghapus detail yang diperlukan audit.

## 9. Gate persetujuan visual sebelum implementasi layar luas

Agent menyiapkan empat layar representatif: **Ringkasan**, **Pekerjaan/detail job**, **Aktivitas/riwayat**, dan **Analitik**. Gunakan dataset fiktif yang sama untuk membandingkan iterasi.

Paket visual baseline harus memuat:

- Preview font asli pada nama job, angka, timestamp, path panjang, badge dan tombol.
- Daftar font/weight/fallback dan sumber/lisensinya.
- Icon contact sheet: semua ikon utama dan utilitas dalam ukuran target.
- Token warna, spacing, radius, typography dan states.
- Layar normal serta worker offline, partial backup, mirror gagal dan data belum tersedia.
- Preview desktop pada DPI 100/150/200% dan keyboard focus.

Pemilik produk meninjau baseline konkret sebelum seluruh layar dikerjakan. Setelah disetujui, implementasi menggunakan resource/style tokens yang sama; agent tidak mengganti font/ikon di tengah pekerjaan tanpa review.

## 10. Batas sumber dan hak cipta aset

Referensi BCA dipakai untuk memahami preferensi pengguna. Produk mempunyai identitas, ilustrasi backup, ikon dan lisensi aset sendiri. Aplikasi tidak menampilkan afiliasi BCA atau menjadi replika aplikasi perbankan. Ini batas desain produk, bukan kajian hukum.

**Hasil yang diminta:** aplikasi backup Windows dengan perhatian visual setara aplikasi yang dirancang konsisten, sambil tetap menampilkan informasi teknis yang benar dan lengkap.
