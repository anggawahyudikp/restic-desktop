# Restic Desktop — paket PRD untuk diskusi dan handoff

**Status: draft 0.4, 12 November 2026.** Belum ada aplikasi yang dibuat atau dipasang melalui pekerjaan penyusunan PRD ini.

## Keputusan pengguna

- Nama aplikasi: **Restic Desktop**.
- C# WPF tetap dipilih setelah pembahasan Rust; detail teknis pendukung melalui ADR.
- Aplikasi Windows native untuk penggunaan Restic umum.
- Seluruh backend resmi Restic, termasuk B2, Azure dan Google Cloud Storage, masuk versi stabil pertama.
- Satu pemilik instalasi menggunakan akun Windows; tanpa akun/role aplikasi terpisah.
- Pengembangan, instalasi awal dan stabilisasi pada laptop ini.
- Data contoh lokal lebih dahulu, kemudian satu share NAS terpilih yang hanya dibaca.
- Restore versi pertama ke folder baru.
- Setelah stabil, pemasangan aplikasi serta repository backup baru pada VM104; bukan reinstall OS atau penghapusan repository lama otomatis.
- Agent lain melaksanakan implementasi; agent percakapan asal menjadi auditor.
- UI merujuk karakter visual myBCA sesuai preferensi pengguna; font/ikon/layout harus melalui visual baseline, bukan template AI atau styling default.
- Menu Analitik mencakup tiga grafik: hasil backup harian, pertumbuhan repository, dan durasi; filter 7/30 hari/custom dan tabel detail. Rumus dan data hilang mengikuti ANALYTICS_SPEC.

## Urutan baca

1. `PRD.md`: kebutuhan produk, scope, status, requirement IDs dan release gates.
2. `DECISIONS.md`: keputusan pengguna vs baseline yang masih usulan.
3. `ARCHITECTURE.md`: boundary UI/worker/engine, IPC, vault, data dan ADR.
4. `UI_SPEC.md`: alur layar, tindakan, state error, dan contoh format ringkasan.
5. `UI_DESIGN_BRIEF.md`: referensi resmi myBCA, font, ikon, token dan gate review visual.
6. `ANALYTICS_SPEC.md`: definisi metrik, filter, coverage dan drill-down tiga grafik.
7. `ACCEPTANCE_AND_AUDIT.md`: skenario dan bukti untuk menyatakan fitur/gate lulus.
8. `REQUIREMENTS_INDEX.md`: indeks ID yang dihasilkan dari PRD untuk traceability.
9. `CHANGELOG.md`: perubahan paket dan batas keputusan yang disepakati.

## Aturan untuk agent pelaksana

Paket ini saat dibuat masih untuk diskusi. Tunggu perintah implementasi dari pengguna dan baseline yang disetujui. Saat diminta mulai:

1. Baca semua dokumen, lalu laporkan asumsi yang belum terkunci. Jangan meminta pengguna mengulang konteks yang sudah tertulis.
2. Selesaikan ADR untuk komponen yang akan dikerjakan; jangan mengganti keputusan pengguna dengan pilihan sendiri.
3. Kerjakan gate berurutan dan hasilkan perubahan yang bisa diaudit. Siapkan visual baseline Ringkasan, Detail Job, Aktivitas dan Analitik sesuai UI_DESIGN_BRIEF untuk review sebelum seluruh layar; jangan menyebut mock UI sebagai aplikasi selesai.
4. Batasi tindakan ke laptop/data LAB. NAS trial dan cloud endpoints memakai scope yang disetujui saat pelaksanaan. VM104 dan repository lama tidak disentuh dari pekerjaan lokal.
5. Jangan hard-code IP/drive/share/credential, menulis ulang engine, mengubah repository format, atau menyisipkan shell sebagai shortcut.
6. Catat backend yang belum terverifikasi secara jujur. Semua backend wajib tidak boleh diganti menjadi 'future work' tanpa perubahan PRD yang disetujui.
7. Jalankan validasi sesuai gate yang diotorisasi, simpan evidence, dan laporkan PASS/FAIL/BLOCKED per requirement.
8. Serahkan paket audit pada setiap milestone; jangan deploy ke VM104 hanya karena build lokal berhasil.

## Paket serah-terima pelaksana

- Source lengkap dan commit/build ID yang dipin.
- Instruksi build, prerequisites dan dependency/license inventory.
- Installer dan checksum; status signing yang benar.
- ADR dan schema/protocol versions.
- Requirement traceability dan evidence bundle sebagaimana kontrak audit.
- Test/soak/backend results yang membedakan mock vs integrasi nyata.
- User guide operasi, restore, recovery kit, upgrade/uninstall preserve, troubleshooting.
- Known issues, limitations, dan release notes.
- Rencana deployment VM104 terpisah jika gate lokal stabil telah diterima.

## Instruksi singkat yang dapat diberikan ke agent lain

> Baca paket PRD Restic Desktop mulai START_HERE.md. Status paket masih draft kecuali saya menyatakan baseline sudah disetujui. Tugas awal Anda adalah meninjau konsistensi kebutuhan dan menyusun ADR serta rencana implementasi per gate. Jangan mulai coding/instalasi atau mengakses produksi sebelum saya memberi instruksi implementasi. Produk harus native Windows, memakai Restic resmi, mendukung seluruh backend yang tercantum, satu owner Windows, dan restore ke folder baru. Pengembangan dimulai pada laptop dengan data LAB. Pekerjaan Anda akan diaudit menggunakan ACCEPTANCE_AND_AUDIT.md; setiap klaim harus mempunyai bukti.

## Keterbatasan saat paket dibuat

- Nama aplikasi sudah disepakati; detail identitas visual dan beberapa nilai teknis masih usulan.
- Tidak ada secret dalam paket; secret dari percakapan lama tidak boleh dipindahkan ke source/dokumen.
- Daftar 19 share/VM104 hanya profil historis, bukan target live yang otomatis disetujui.
- Runtime dan OS VM104 harus diperiksa saat deployment; laptop lokal adalah Windows 11.
- Tidak ada hasil pengujian aplikasi atau klaim stabil dari penyusunan dokumen ini.
