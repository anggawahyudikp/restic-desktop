# Analitik — definisi data, perhitungan dan tampilan

Draft 0.4, 12 November 2026. Pengguna menyetujui menu Analitik dengan tiga grafik: hasil backup harian, pertumbuhan repository, serta durasi pekerjaan. Dokumen ini membatasi interpretasi agent agar rangkuman lengkap, dapat ditelusuri dan tidak menjadi dashboard dekoratif.

## 1. Batas modul

Analitik merupakan halaman tersendiri. Overview tetap untuk kondisi sekarang dan masalah yang perlu ditangani; History untuk menelusuri kejadian/attempt; Reports untuk artefak. Keempatnya memakai sumber data dan aturan agregasi yang sama.

Tidak ada skor 'aman', prediksi kapasitas otomatis, rekomendasi AI, panel pie/donut tambahan, animasi angka, atau KPI dekoratif pada v1. Scope halaman adalah **tiga grafik**, tabel bukti di bawahnya, dan filter yang jelas. Ini belum implementasi atau hasil pengujian.

## 2. Filter dan batas waktu

- Rentang default 7 hari, pilihan 30 hari dan rentang khusus.
- Tanggal awal/akhir inklusif pada timezone tampilan; query diterjemahkan menjadi interval `[start_of_first_day, start_of_day_after_last)` dalam UTC. Timezone dan waktu generated/as-of terlihat.
- Filter repository dan job mengikuti identitas immutable, termasuk job yang sudah disabled dalam periode historis. Scope revisi yang berlaku saat occurrence tetap digunakan.
- Default grafik hasil/durasi memakai scheduled occurrences. Manual/catch-up/retry tersedia sebagai konteks dan filter eksplisit; manual backup tidak mengisi jadwal yang terlewat.
- Current running, pending, cancelled, interrupted dan unknown ditampilkan jelas. Rentang yang belum memiliki data sejak instalasi diberi label 'belum ada data', bukan seluruhnya nol.
- Refresh membaca projection/cache metadata lokal. Tidak menjalankan scan NAS atau enumerasi cloud penuh hanya karena pengguna membuka atau mengganti filter halaman.

## 3. Grafik 1 — Hasil backup per hari

### Unit dan kategori

Unit default adalah **scheduled occurrence per job**, bukan jumlah baris log atau jumlah percobaan. Tanggal bucket berasal dari jadwal occurrence pada timezone yang dipilih, sehingga run lintas tengah malam tetap terhubung ke jadwal yang benar.

Kategori bar utama: `Berhasil`, `Parsial`, `Gagal`, dan `Jadwal terlewat`. Pending/running/deferred dan hasil cancelled/interrupted/unknown mempunyai hitungan pendamping berlabel yang dapat dibuka; jangan memasukkannya sebagai sukses atau menyembunyikannya agar total terlihat bagus.

Grafik ini menilai **fase BACKUP**. Contoh: snapshot lengkap sukses tetapi mirror gagal dihitung sebagai backup berhasil; detail tetap menampilkan job PARTIAL dan mirror FAILED. Judul/tooltip tidak menyatakan seluruh pipeline berhasil.

### Pemilihan attempt

1. Satu occurrence hanya menyumbang satu hasil akhir pada bucket utama.
2. Gunakan attempt terminal terbaru yang memenuhi cutoff, dan tampilkan bahwa pemilihan ini adalah 'hasil akhir terbaru per jadwal'. Semua attempt tetap tersedia di History.
3. Bila retry sedang berjalan, tampilkan hitungan aktif. Hasil terminal sebelumnya tidak diubah menjadi sukses. Jangan menghitung retry sebagai occurrence baru.
4. SUCCESS memerlukan bukti snapshot lengkap sesuai aturan backup PRD. Exit 3 adalah parsial, bukan sukses.
5. MISSED memakai state occurrence scheduler yang telah melewati deadline konfigurasi; halaman Analitik tidak menciptakan deadline baru dari target RPO.
6. Cancellation/interruption yang tidak memiliki hasil backup terminal terpercaya tetap berada pada hitungan pendamping dengan status asli. Bukti parsing gagal adalah UNKNOWN.

Tampilkan `expected occurrences`, jumlah yang mempunyai hasil terpercaya, unresolved/pending, dan coverage data. Hindari satu persentase keberhasilan besar; jumlah per kategori lebih mudah diperiksa. Jika persentase ditambahkan kemudian, pembilang, penyebut, exclusion dan coverage harus ditetapkan dahulu.

### Bentuk grafik

Bar bertumpuk per hari dengan palet status semantik; empat kategori utama tidak memerlukan empat warna mencolok. Tooltip memuat tanggal, count tiap kategori, expected/coverage dan arti metrik. Klik bar membuka tabel occurrence/attempt yang membentuk angka itu.

Untuk rentang panjang, renderer boleh mengelompokkan beberapa hari pada satu bucket visual yang diberi label. Count dijumlahkan dari hari yang benar; tidak menyembunyikan tanggal tanpa data. Tabel tetap menyediakan detail harian.

## 4. Grafik 2 — Pemakaian dan pertumbuhan repository

### Apa yang diukur

Seri utama adalah **ukuran repository yang diamati**, dengan timestamp, metode, unit dan precision. Ukuran logis source, restore-size, bytes yang dibaca, dan `data_added_packed` bukan otomatis ukuran repository fisik.

Contoh tipe quantity yang boleh disimpan:

- `REPOSITORY_FILE_LENGTH_BYTES`: jumlah panjang file repository lokal, dengan metode traversal yang aman; bukan klaim NTFS allocated size.
- `BACKEND_OBJECT_BYTES`: ukuran objek dalam prefix repo yang terukur dari backend; kelengkapan listing dan biaya pengambilan dicatat.
- `ENGINE_REPORTED_DATA_BYTES`: statistik ukuran data yang dilaporkan engine; diberi label estimasi/statistik engine bila bukan footprint repository yang lengkap.

Agent wajib menjelaskan sumber dan semantik field engine yang dipakai. Jangan memberi label 'disk terpakai' pada statistik raw-data/restore-size yang tidak sama dengan footprint disk. Satu garis tidak mencampur tipe quantity atau metode yang tidak sebanding.

### Scope dan delta

- Repository adalah scope ukuran. Job yang berbagi repository tidak menggandakan ukurannya.
- Pilih satu repository untuk grafik utama. Bila filter job aktif, jelaskan bahwa ukuran repository bersama tetap mencakup job lain dalam repo tersebut; jangan mengklaim seluruhnya milik job terpilih.
- Nilai akhir adalah observasi valid terakhir sampai akhir interval, dengan waktu observasinya terlihat.
- Baseline adalah observasi valid terakhir pada/sebelum awal interval menggunakan metode yang sama. Tanpa baseline, delta ditampilkan 'baseline belum tersedia', bukan nol.
- `net_change_bytes = end_observed_bytes - baseline_observed_bytes`. Nilai negatif sah setelah cleanup/prune; tidak di-clamp menjadi nol.
- Penambahan data per-backup dapat ditampilkan dalam tabel dengan nama `packed bytes added`, tetapi tidak menggantikan net growth. Metadata, repack dan cleanup membuat kedua angka berbeda.
- Perubahan metode, kehilangan observasi, atau provider yang tidak memberi data ditandai sebagai gap/UNKNOWN. Tidak melakukan interpolasi seolah ukuran pernah diukur pada tanggal tersebut.

### Bentuk grafik

Satu line chart sederhana dengan timestamp dan satuan GiB/MiB adaptif; warna biru dipakai untuk ukuran, bukan untuk menandakan sehat. Tampilkan titik observasi dan label freshness. Jangan memberi area/gradient yang menyamarkan gap atau menyiratkan prediksi.

Repository size observation dikumpulkan oleh worker pada waktu terjadwal/selepas operasi yang sesuai kebijakan biaya. Halaman menggunakan observasi tersimpan; keterlambatan pengukuran tidak diperbaiki dengan query remote mahal secara diam-diam.

## 5. Grafik 3 — Durasi pekerjaan

Default mengukur **durasi fase BACKUP** untuk hasil lengkap yang sukses. Waktu menunggu antrean tidak masuk angka ini. Pengguna dapat memilih `Seluruh pekerjaan` untuk melihat durasi sejak pipeline mulai sampai terminal, termasuk fase required yang benar-benar dijalankan; tooltip menyebut scope tersebut.

Tampilkan satu bar horizontal per job dengan mean durasi valid dan jumlah sampel. Daftar dapat discroll bila job banyak; jangan membuat satu warna unik per job. Tidak menyebut job yang cepat sebagai lebih baik tanpa mempertimbangkan ukuran/perubahan dataset.

Perhitungan:

```text
valid_samples = selected terminal attempts with required timing evidence
                and complete successful BACKUP phase
mean_duration_ms = sum(valid phase duration_ms) / count(valid_samples)
```

Untuk default scheduled view, satu occurrence menggunakan selected attempt yang sama seperti grafik 1. Pilihan semua attempts/manual harus diberi label berbeda dan tidak mengubah kepatuhan jadwal.

- Tampilkan n valid/n eligible dan jumlah missing duration, failed, cancelled atau interrupted yang tidak masuk rata-rata.
- Gunakan duration yang disimpan dengan sumber timing. Jangan menyimpulkan durasi dari last-modified log atau waktu operator membuka UI.
- Untuk duration yang melintasi sleep/clock correction, jelaskan apakah field mengukur elapsed/wall time. Data yang tidak sebanding diberi quality flag; tidak digabung tanpa keterangan.
- Klik job membuka rincian attempt dan timeline fase; tidak menambahkan grafik keempat secara otomatis.

## 6. Tabel bukti dan ringkasan

Di bawah tiga grafik, satu tabel mengikuti selection. Kolom kontekstual minimal: tanggal terjadwal/aktual, job, attempt, backup result, mirror result, retention result, snapshot time/ID, duration, size observation atau packed added sesuai konteks, serta evidence link.

Format visual tetap rapi: angka diratakan konsisten, satuan tidak dihilangkan, teks dapat disalin, detail teknis dibuka bertahap. Tidak ada tabel yang memberi impresi status backup sukses sama dengan mirror, check atau restore sukses.

Export memakai filter, timezone, cutoff dan definisi metrik yang sama dengan layar. TXT/JSON memuat coverage dan missing data. Ringkasan Overview/Reports untuk filter yang sama tidak boleh memberikan angka berbeda karena memakai rumus lain.

## 7. Model data tambahan

Minimal:

- `repository_size_observation`: repository ID, observed_at, quantity_type, bytes, method/version, precision, completeness, status/error, evidence reference.
- `analytics_query`: interval UTC, display timezone, repository/job filters, occurrence vs attempt mode, included operation modes, as_of, data watermark, formula/schema version.
- `duration_evidence`: operation/phase, started/ended, duration_ms, timing_source, quality flag.
- `analytics_result`: counts/samples/coverage, selected IDs, exclusion reasons, used observations, generated_at dan source watermark.

Projection analytics dapat dihitung ulang; raw history dan scope revisions adalah sumber audit. Cache invalidation terjadi saat operation terminal diperbaiki, occurrence direkonsiliasi, scope history tersedia, atau observasi baru masuk. Algoritme tidak meminta secret.

## 8. Kontrak audit khusus

Gunakan fixture yang sengaja membingungkan perhitungan: satu job dua retries, manual sukses pada hari missed, run melintasi tengah malam, job dinonaktifkan pertengahan minggu, snapshot sukses dengan mirror gagal, cancelled, interrupted, dan log UNKNOWN.

Untuk ukuran: gunakan repo bersama dua job; baseline hilang; ukuran turun setelah prune; ukuran engine dan file-length berbeda; beberapa hari tanpa observasi. Untuk durasi: missing timestamp, operasi gagal yang lama, queue wait panjang, dan scope fase berbeda.

Expected values dihitung dan disimpan sebagai fixture audit, bukan dibenarkan setelah melihat UI. Dataset sintetis bukan bukti operasi produksi. Screenshot disertai query/filter, result JSON, tabel IDs, serta evidence yang memungkinkan auditor menghitung ulang.

## 9. Batas estetika

Maksimum tiga area grafik utama, satu baris filter dan satu tabel bukti. Ringkasan kecil seperti 'hasil backup pada periode ini' boleh ditampilkan bila mempunyai fungsi, tetapi bukan deretan KPI besar.

Tipografi, ikon, warna, spacing dan status mengikuti `UI_DESIGN_BRIEF.md`. Grafik mempunyai label yang terbaca, tidak memakai chart 3D, donut dekoratif, grid gelap dominan, efek glow, atau animasi perhitungan palsu. Tidak ada klaim 'AI insights'.

Visual baseline Analitik ditinjau bersama Ringkasan, Detail Job dan Aktivitas sebelum implementasi layar luas. Pemilihan library chart harus kompatibel dengan WPF, lisensinya jelas, dan mendukung gap data, keyboard/accessible alternative serta paging tabel.
