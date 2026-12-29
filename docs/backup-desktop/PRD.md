# Product Requirements Document — Restic Desktop

| Field | Nilai |
|---|---|
| Nama aplikasi | Restic Desktop |
| Versi dokumen | 0.4 — draft untuk diskusi dan audit |
| Tanggal | 12 November 2026 |
| Pemilik keputusan produk | Pengguna / product owner |
| Implementasi | AI agent pelaksana yang ditunjuk kemudian |
| Audit | Agent pada percakapan ini; tidak menyatakan hasil implementasi tanpa bukti |
| Status otorisasi | Penyusunan dokumen. Belum merupakan perintah coding, instalasi, backup, atau perubahan server |

## 1. Tujuan dan batas dokumen

Membangun aplikasi desktop Windows native untuk mengoperasikan Restic: konfigurasi sumber dan repository, backup terjadwal, penelusuran versi, restore, mirror opsional, maintenance, serta log dan laporan lengkap.

Restic resmi menjadi mesin backup. Produk mengembangkan UI dan pengelolaan pekerjaan; format repository, kriptografi, deduplikasi, dan kompresi menggunakan Restic. REA hanya alat investigasi bila diperlukan untuk perilaku binary yang belum terjelaskan; bukan prasyarat membangun UI.

PRD ini mendefinisikan perilaku produk dan kriteria penerimaan. `ARCHITECTURE.md` menjelaskan batas komponen dan keputusan teknis usulan. `ACCEPTANCE_AND_AUDIT.md` menjadi kontrak bukti pelaksana dan auditor. Dokumen berstatus draft sampai pemilik produk menyetujui baseline. Agent tidak boleh mengubah scope atau mengklaim fitur selesai hanya berdasarkan tampilan.

## 2. Keputusan yang sudah diberikan pengguna

| ID | Keputusan | Status |
|---|---|---|
| DEC-01 | Aplikasi native Windows | Disepakati pengguna |
| DEC-02 | Produk Restic umum untuk berbagai pengguna dan penyimpanan, bukan hanya instalasi NAS internal | Disepakati pengguna |
| DEC-03 | Pengembangan dan pemasangan pertama di laptop ini | Disepakati pengguna |
| DEC-04 | Data contoh lokal dahulu, kemudian uji baca satu share NAS terpilih | Disepakati pengguna |
| DEC-05 | Setelah stabil, pemasangan aplikasi baru dan backup baru di VM 10.11.125.104 | Disepakati pengguna; pelaksanaan produksi merupakan tahap terpisah |
| DEC-06 | Versi pertama mendukung seluruh backend resmi Restic melalui UI, termasuk B2, Azure, GCS | Disepakati pengguna; tidak boleh didefer diam-diam |
| DEC-07 | Satu pemilik instalasi melalui akun Windows; tidak ada akun/role aplikasi terpisah pada v1 | Disepakati pengguna |
| DEC-08 | Restore v1 selalu menuju folder baru; tidak menimpa lokasi asal | Disepakati pengguna |
| DEC-09 | Agent lain mengimplementasikan; agent percakapan ini mengaudit | Disepakati pengguna |
| DEC-10 | myBCA menjadi referensi selera visual; hindari UI terasa template AI, termasuk pemilihan font dan ikon | Arahan pengguna; detail visual menunggu baseline review |
| DEC-11 | Menu Analitik dengan tiga grafik: hasil backup harian, pertumbuhan repository, dan durasi pekerjaan; periode 7/30 hari atau rentang khusus; visual ringkas dengan tabel detail | Disepakati pengguna |

| DEC-12 | Nama aplikasi Restic Desktop | Disepakati pengguna |
| DEC-13 | Tetap menggunakan C# WPF setelah pembahasan Rust | Disepakati pengguna; detail teknis stack tetap melalui ADR |

Ketentuan historis untuk profil NAS: RPO 24 jam, sasaran RTO 24 jam, retensi 30 hari; mirror berupa salinan biasa; log teknis detail yang bisa dibuka di Notepad dan dipakai presentasi mingguan. Nilai tersebut adalah preset profil, bukan konstanta produk.

## 3. Masalah yang diselesaikan

1. Operator harus mengingat perintah, path, konteks proses, dan snapshot ID untuk memakai Restic.
2. Sukses backup, sukses mirror, keberhasilan cleanup, warning resource, dan bukti restore sering tercampur dalam satu status.
3. Riwayat dan laporan perlu tersedia tanpa merakit data log secara manual.
4. Kesalahan source/target, kapasitas, kredensial, atau pekerjaan bersamaan dapat membuat backup tidak lengkap atau merusak salinan biasa.
5. Aplikasi harus dapat dipasang kembali dan digunakan memulihkan repository dengan kunci yang benar ketika instalasi awal hilang.

## 4. Pengguna dan hasil yang diharapkan

**Pemilik instalasi:** mengatur job dan kredensial, menjalankan pekerjaan, membaca hasil, memulihkan file, meninjau penghapusan, serta mengekspor laporan.

**Pembaca laporan:** menerima file laporan; tidak memerlukan login aplikasi atau hak mengoperasikan backup.

Pemakaian umum meliputi laptop/desktop Windows, file server, folder lokal/removable, share SMB, serta repository lokal dan remote. Satu instalasi mempunyai satu pemilik SID Windows. Produk bukan pengelola multi-tenant atau konsol remote lintas mesin pada v1.

## 5. Lingkungan dan tahap penerapan

### 5.1 LAB pada laptop

- Laptop teramati Windows 11 Pro, build 26200, 64-bit pada 12 November 2026; ini observasi platform, bukan hasil uji aplikasi.
- Semua job, repository, cache, restore, dan mirror LAB memakai direktori khusus yang dipilih pengguna. Default tidak menunjuk drive E: atau alamat NAS internal.
- Data sintetis deterministik dipakai pada awal pengembangan. Fixture lokal harus mencakup perubahan isi, penghapusan, nama Unicode, file besar, file kosong, dan folder kosong.
- Setelah tahap lokal lolos, satu share NAS dipilih pengguna. Akses NAS dalam tahap ini hanya baca; tujuan backup, mirror, dan restore berada pada direktori LAB.
- Tidak menghubungkan repository produksi, menyalin vault produksi, atau menyalakan jadwal VM104 dari laptop.

### 5.2 Validasi backend remote

- Seluruh backend pada §8 merupakan scope v1. Akun, endpoint, bucket/container, kuota, dan biaya uji harus ditentukan sebelum integrasi yang menggunakannya dijalankan.
- Data uji remote kecil, unik, dan berada pada namespace khusus milik trial. Cleanup dibatasi namespace tersebut.
- Kredensial/layanan yang belum tersedia menghasilkan `PENDING_EXTERNAL_VALIDATION`; bukan PASS, dan bukan alasan menghapus backend dari PRD.
- Kandidat dapat dinilai stabil untuk pengujian lokal, tetapi label **v1 Stable dengan seluruh backend** memerlukan bukti integrasi seluruh backend wajib.

### 5.3 Produksi baru pada VM104

- Setelah release gate, pengguna meninjau rencana konkret: versi installer, OS, direktori baru, sumber, credential owner, jadwal, kapasitas, retensi, serta rollback.
- 'Pemasangan baru' berarti instalasi aplikasi dan repository backup baru. Tidak mengotorisasi reinstall OS, format disk, penghapusan repository lama, atau modifikasi NAS.
- Instalasi lama harus tetap dapat dipulihkan sampai validasi backup dan restore instalasi baru diterima. Bila ruang untuk keduanya tidak cukup, tahap produksi berhenti untuk keputusan kapasitas; agent tidak menghapus data lama sendiri.
- Tidak ada dua scheduler yang mengoperasikan sumber/repository produksi bersamaan tanpa rencana transisi yang ditinjau.

## 6. Sasaran rilis dan non-goals

### 6.1 Wajib pada v1

UI native, worker mandiri, semua backend repository, sumber lokal/removable/SMB, jadwal, backup manual, snapshot browser, restore baru, mirror opsional, retensi, check/prune, log per-file, laporan mingguan, vault, recovery kit, installer, serta bukti pengujian.

### 6.2 Di luar v1

- UI web, API remote, aplikasi ponsel, macOS/Linux, dan pengelolaan multi-host.
- Akun login aplikasi, RBAC, multi-tenant, SSO, dan audit compliance tersertifikasi.
- Menulis ulang Restic atau mengubah format repository/algoritme kriptografi.
- Restore menimpa sumber, bare-metal recovery, backup image disk, atau jaminan konsistensi database aktif.
- Jaminan pemulihan ACL Synology. Metadata yang dibackup/direstore harus dilaporkan sesuai hasil, tidak dipasarkan sebagai pemulihan izin NAS lengkap.
- Editor shell, plugin arbitrary command, hook yang memasukkan teks error/nama file sebagai kode, atau tombol repair/unlock paksa otomatis.
- Sinkronisasi dua arah: mirror adalah materialisasi satu arah dari snapshot sukses.

## 7. Prioritas dan prinsip penilaian

`P0` wajib sebelum v1 Stable. `P1` dapat menyusul setelah v1 bila tidak disebut sebagai fitur wajib lainnya. `P2` adalah eksplorasi.

Semua requirement di bawah adalah P0 kecuali diberi label berbeda. Nilai angka yang belum disetujui pengguna adalah **baseline usulan**, dapat diubah melalui decision log sebelum freeze. Tidak boleh mengganti status belum diketahui dengan nol atau SUCCESS.

## 8. Backend repository wajib

Daftar mengacu pada backend resmi versi Restic yang dipin. Saat freeze implementasi, agent mencatat inventaris resmi dan perubahan scope bila daftar resmi berubah; tidak mengklaim dukungan versi masa depan tanpa evaluasi.

| ID | Backend / transport | UI dan autentikasi minimum | Bukti integrasi |
|---|---|---|---|
| BE-01 | Folder lokal, disk internal, USB/removable | Pemilih folder/volume, identitas disk dan repository | NTFS dan removable; lepas/pasang dan salah volume |
| BE-02 | Path SMB/UNC sebagai repository lokal | UNC dan credential reference; identitas server/share | Uji tanpa user login, offline, permission denied |
| BE-03 | SFTP | Host, port, user, path, key/agent yang tersedia bagi worker, known-host verification | Host key cocok/berubah, credential gagal, transfer terputus |
| BE-04 | REST server | Endpoint HTTPS, auth sesuai Restic; append-only bila backend menyediakan | Backup/restore; penolakan delete pada append-only |
| BE-05 | S3 dan S3-compatible | Endpoint, region, bucket/prefix, credential reference, pilihan kompatibilitas tervalidasi | Satu S3-compatible terkontrol dan satu layanan nyata yang dipilih |
| BE-06 | Backblaze B2 native | Bucket/prefix dan application key | Akun B2 trial; write/read/cleanup terbatas |
| BE-07 | Azure Blob native | Account, container/prefix, metode credential yang didukung versi engine | Azure trial; backup/restore/cleanup |
| BE-08 | Google Cloud Storage native | Bucket/prefix, project bila perlu, credential file/identity yang dapat dipakai worker | GCS trial; backup/restore/cleanup |
| BE-09 | OpenStack Swift native | Container/prefix dan parameter auth endpoint/project/domain yang relevan | Swift endpoint terkontrol; kegagalan auth |
| BE-10 | rclone transport | Binary terverifikasi, remote terpilih, path, konfigurasi yang dapat diakses worker | Integrasi rclone; satu remote nyata yang dipilih |

**Batas janji:** dukungan rclone berarti transport restic+rclone dan pengaturan remote yang sudah dikonfigurasi; bukan janji semua provider rclone dan seluruh metode OAuth diuji satu per satu. UI harus menjelaskan prasyarat ini. Semua backend native pada tabel tetap wajib.

- F-BE-01: setiap backend mempunyai wizard, validasi field, Test Connection, capability display, dan pesan error yang jelas.
- F-BE-02: 'Test Connection' menampilkan apakah aktivitasnya baca metadata atau membuat objek trial; tidak menghapus/menulis source pengguna.
- F-BE-03: TLS certificate verification dan SSH host-key verification aktif; bypass tidak menjadi default. Exception harus terlihat, tersimpan, dan diaudit.
- F-BE-04: secrets tidak disisipkan ke URI, log, export default, atau command line.
- F-BE-05: koneksi layanan interaktif/OAuth/key agent yang tidak tersedia saat background worker berjalan harus dinyatakan tidak siap; tidak menandai job dapat berjalan unattended.
- F-BE-06: mendukung kemampuan backend berbeda: quota unknown, append-only, read-only attach, dan kebutuhan helper. Tidak menganggap semua backend dapat delete/prune.

## 9. Modul dan alur UI

Bahasa usulan: Indonesia sebagai default, English sebagai pilihan. Semua string dilokalisasi; istilah teknis, path, snapshot ID, exit code, dan timestamp tetap tersedia.

| Layar | Isi wajib | Tindakan utama |
|---|---|---|
| First Run | Identitas pemilik, direktori data, engine, environment LAB, status worker | Setup bertahap, validasi readiness |
| Overview | Ringkasan per job, usia snapshot, jadwal berikutnya, running phase, kapasitas dan warning | Buka detail; tidak ada indikator sukses tanpa bukti |
| Jobs | Source, repository, schedule, exclusions, retention, mirror, enabled state | Tambah/edit/disable, Run Now, lihat rencana |
| Activity | Antrian, job berjalan, phase, elapsed, throughput, bytes/files, ETA bila tersedia | Cancel aman; buka log |
| Repositories | Backend, URI aman, repo ID, version, credential status, kapasitas observasi | Add existing, Init New eksplisit, Test, Check, maintenance preview |
| Snapshots | Filter repo/job/tag/tanggal, current/stale, file browser virtual | Browse, restore, export daftar |
| Restore | Snapshot ID tetap, pilihan file/folder, target baru, estimasi, hasil verifikasi | Preview lalu Restore |
| Mirrors | Required/optional, snapshot sumber, generation aktif, ukuran, last success/failure | Buka folder, Update dari snapshot terpilih |
| History | Semua attempt, fase terpisah, result vs health, jadwal/mode/scope saat kejadian | Cari, filter, ringkasan dan bukti |
| Analytics / Analitik | Tiga grafik hasil backup, repository size/growth, dan durasi dengan coverage/metode pengukuran | Filter 7/30 hari atau custom; drill-down evidence; export ringkasan |
| Logs & Reports | Log per job, per item, raw output, weekly report, redaction preview | Open in Notepad, export, generate ulang |
| Settings | Engine, resource policy, timezone, log retention, vault, recovery, update | Export/import, recovery kit, diagnostics |

- F-UI-01: tabel teknis yang rapi; tidak ada kalimat promosi, skor 'aman' tanpa definisi, atau teks seolah sistem berpikir.
- F-UI-02: dukung resize, high DPI 100/150/200%, keyboard, focus order, copy path/ID/error, dan dark/light theme tanpa kehilangan kontras.
- F-UI-03: secret selalu dimasking. File paths lengkap dapat diperluas/disalin. Long operations tidak memblokir UI.
- F-UI-04: setiap data kapasitas/inventory mempunyai `observed_at`; data lama atau unavailable ditandai demikian.
- F-UI-05: aplikasi membedakan service offline, tidak ada backup, parsing gagal, operasi aktif, dan hasil gagal.
- F-UI-06: penghapusan menampilkan repository identity, job/filter, jumlah dan tanggal snapshot, dampak, serta konfirmasi berbasis rencana aktual.

### 9.1 Arah visual dan gate desain

Referensi visual pengguna adalah myBCA. Observasi screenshot resmi, interpretasi untuk desktop, token awal, kandidat font, sistem ikon dan mekanisme review tercantum pada `UI_DESIGN_BRIEF.md`.

- F-VIS-01: arah visual mengikuti karakter yang ditelaah: hierarki tenang, header biru terkendali, area kerja putih, panel lembut dan history yang dapat dipindai. Produk tetap desktop native dengan identitas sendiri.
- F-VIS-02: font, weight dan fallback ditetapkan melalui sample nyata. Jangan mengklaim nama font myBCA tanpa bukti; kandidat font produk bukan font resmi BCA.
- F-VIS-03: satu sistem ikon berlisensi/orisinal dengan ukuran dan bobot optik konsisten; piktogram aksi utama dan ikon utilitas mempunyai aturan jelas. Tidak memakai emoji atau ikon BCA sebagai aset aplikasi.
- F-VIS-04: token warna, tipografi, spacing, radius dan states terpusat. Tidak mengandalkan styling default toolkit atau template dashboard generik sebagai desain akhir.
- F-VIS-05: agent menyerahkan baseline Ringkasan, Detail Job, Aktivitas dan Analitik beserta font sample dan icon contact sheet untuk review pemilik produk sebelum implementasi seluruh layar.
- F-VIS-06: gaya visual tidak menyembunyikan perbedaan status backup/mirror/retensi, timestamp, identitas LAB/PRODUCTION, atau evidence.
- F-VIS-07: kualitas desain dinilai pada Windows DPI 100/150/200%, keyboard focus, contrast, path panjang dan state error; screenshot happy path saja tidak cukup.
- F-VIS-08: sesudah baseline visual disetujui, perubahan font/ikon/komponen utama memerlukan review. Bukti implementasi dibandingkan dengan baseline tanpa mengarang persetujuan visual.

### 9.2 Analitik

Definisi rinci pada `ANALYTICS_SPEC.md` adalah bagian kontrak implementasi dan audit.

- F-ANA-01: sediakan halaman Analitik dengan tepat tiga grafik utama: hasil backup harian, ukuran/pertumbuhan repository, dan durasi pekerjaan; tabel rincian dan filter tidak menambah grafik dekoratif.
- F-ANA-02: filter 7 hari, 30 hari, rentang khusus, repository, job dan timezone tersedia. Interval/cutoff, mode scheduled/manual/attempt, serta waktu observasi ditampilkan eksplisit.
- F-ANA-03: grafik hasil backup memakai satu selected terminal attempt per scheduled occurrence, fase BACKUP sebagai hasil, serta scope/schedule revision yang berlaku. Retry tidak menggandakan occurrence dan manual success tidak menutupi jadwal terlewat.
- F-ANA-04: pending/running/deferred/cancelled/interrupted/unknown dan coverage data ditampilkan jujur; tidak diubah menjadi sukses atau nol untuk melengkapi grafik. Backup sukses dengan mirror gagal tetap dibedakan dari hasil seluruh job.
- F-ANA-05: grafik ukuran memakai observasi repository yang bertimestamp dan memiliki quantity type, metode, unit dan precision. Source logical size, restore-size dan packed added bukan otomatis ukuran repository fisik.
- F-ANA-06: pertumbuhan adalah delta observasi valid sebanding dengan baseline yang jelas; negatif setelah cleanup sah. Gap/baseline/metode yang tidak tersedia tidak diinterpolasi atau diganti nol. Repo bersama tidak dihitung ulang per job.
- F-ANA-07: grafik durasi default fase BACKUP; waktu antrean dikecualikan. Mean menampilkan jumlah sampel dan exclusions. Pilihan whole pipeline diberi label berbeda dan tidak digabung diam-diam.
- F-ANA-08: semua angka/grafik dapat ditelusuri ke occurrence/attempt/observation IDs dan evidence melalui tabel detail; pengguna dapat melihat filter dan rumus yang digunakan.
- F-ANA-09: Overview, Analitik dan Reports menggunakan definisi serta sumber agregasi yang sama untuk filter yang sama. Export TXT/JSON menyertakan interval, timezone, coverage dan formula version.
- F-ANA-10: halaman membaca projection/cache lokal tanpa full scan NAS atau enumerasi cloud berulang saat refresh/filter. Data stale/unknown dan measurement cost policy terlihat.
- F-ANA-11: implementasi mengikuti estetika UI_DESIGN_BRIEF; tiga grafik sederhana, label terbaca dan tabel teknis. Tidak ada skor aman, proyeksi palsu, chart 3D/donut dekoratif atau AI-insight text.
- F-ANA-12: fixture acceptance mencakup retry/manual/missed, lintas tengah malam, scope berubah, mirror gagal, missing evidence, repo bersama, delta negatif dan duration exclusions; auditor dapat menghitung ulang hasil.

## 10. Source dan konfigurasi job

- F-JOB-01: source v1 adalah folder/file lokal, removable, atau SMB UNC. Cloud/object storage merupakan backend repository, bukan otomatis source filesystem.
- F-JOB-02: sumber dan tujuan dapat dikonfigurasi. Tidak ada daftar share, IP, drive letter, jadwal, atau credential yang hard-coded.
- F-JOB-03: satu job memiliki ID immutable, nama tampilan, satu repository, satu atau beberapa source roots, exclusions, source-session credential reference, schedule, retention, mirror policy, dan timeout.
- F-JOB-04: reject source yang mencakup repository, app data, cache/temp, restore target, atau mirror sehingga backup tidak memakan dirinya sendiri. Reject overlap berbahaya dan target path yang menunjuk source.
- F-JOB-05: path drive/network yang hilang tidak dianggap source kosong. Identitas source harus cocok; repo lokal/removable diikat ke repo ID dan volume identity, bukan drive letter saja.
- F-JOB-06: reparse points/symlinks memakai kebijakan yang dijelaskan. Default tidak mengikuti link keluar batas source secara implisit; item yang tidak diproses tercatat.
- F-JOB-07: empty source awal memerlukan pengaturan `allow_empty`. Penurunan menjadi kosong setelah backup berisi data memicu review; tidak langsung menghasilkan penghapusan mirror/retensi.
- F-JOB-08: perubahan source/exclusions/job enable mempunyai waktu efektif dan revision ID. History tidak dihitung ulang memakai scope sekarang.
- F-JOB-09: disable/delete job tidak menghapus snapshot atau mirror. Purge backup merupakan operasi terpisah dengan daftar target yang dapat ditinjau.
- F-JOB-10: SMB menggunakan sesi worker yang benar; tidak bergantung pada drive mapping RDP. Konflik credential pada host yang sama dilaporkan; jangan memutus koneksi milik aplikasi lain.

## 11. Backup dan aturan keberhasilan

- F-BKP-01: Run Now dapat memilih job atau batch. Semua eksekusi menggunakan antrean yang sama dengan scheduler.
- F-BKP-02: preflight memeriksa source identity, credential readiness, repository ID/version, engine, kapasitas lokal yang relevan, destination availability, dan konflik job/lock.
- F-BKP-03: eksekusi Restic melalui argumen terstruktur, pembacaan stdout/stderr streaming, serta parser JSON sesuai versi yang dipin. Teks dari source tidak dieksekusi sebagai kode.
- F-BKP-04: sukses memerlukan exit 0, summary yang valid, snapshot ID baru, dan verifikasi metadata snapshot sesuai repository/job/instance/scope. Exit 0 tanpa bukti cukup menjadi FAILED/UNKNOWN, bukan SUCCESS.
- F-BKP-05: exit 3 diperlakukan sebagai backup parsial; snapshot yang terbentuk boleh dicatat, tetapi tidak dipublikasikan sebagai salinan lengkap atau menjadi sumber mirror otomatis.
- F-BKP-06: exit code belum dikenal adalah gagal dengan raw evidence; field JSON baru diabaikan secara aman, field wajib hilang dilaporkan.
- F-BKP-07: source yang berubah selama scan tidak dijanjikan application-consistent. UI menjelaskan batas backup file aktif; VSS opsional hanya sesudah validasi platform dan tidak dianggap snapshot NAS.
- F-BKP-08: repo/job tag internal memakai ID immutable dan instance ID. Nama tampilan yang berubah tidak menghilangkan kepemilikan snapshot.
- F-BKP-09: tidak memilih snapshot dengan global `latest` untuk restore, mirror, atau cleanup job. Gunakan ID yang dikaitkan dengan job dan operation.
- F-BKP-10: default concurrency satu pipeline mutasi per instalasi. Semua operasi repository yang berpotensi konflik diantrikan; tidak ada bypass dari UI atau helper. Eksternal writer/lock ditangani sebagai konflik, bukan di-unlock otomatis.
- F-BKP-11: Cancel menghentikan proses job milik aplikasi secara bertahap; timeout/fallback hanya menarget process tree milik operation. Tidak pernah kill seluruh proses bernama restic.
- F-BKP-12: sesudah interruption/crash, inventaris direkonsiliasi. Snapshot yang sempat dibuat dicatat tanpa memalsukan completion fase lain.

## 12. Scheduler dan worker

- F-SCH-01: worker berjalan mandiri dari UI. Jadwal tetap berjalan saat UI ditutup dan saat tidak ada operator login.
- F-SCH-02: dukung jadwal harian, mingguan, interval, dan cron tervalidasi; timezone disimpan eksplisit. Waktu kejadian disimpan UTC + offset asal dan ditampilkan sesuai timezone yang dipilih.
- F-SCH-03: default catch-up setelah laptop bangun/reboot adalah satu attempt per job yang terlewat; bukan replay semua jadwal lama. Catch-up dan manual attempt tidak menggandakan satu scheduled occurrence.
- F-SCH-04: job yang masih aktif pada jadwal berikutnya tidak ditumpuk tanpa batas. Atur satu pending follow-up dan catat jadwal terlambat.
- F-SCH-05: source/destination offline mempunyai retry bounded dan backoff. Setiap retry adalah attempt berbeda yang terhubung ke occurrence semula; tidak mengganti bukti attempt gagal.
- F-SCH-06: sleep, shutdown, DST, pergantian timezone, dan koreksi jam harus menghasilkan state yang dapat diaudit. Tidak menjanjikan laptop dapat backup saat powered off atau semua perangkat mendukung wake timer.
- F-SCH-07: queue dan occurrence identity persisten; service restart tidak meluncurkan job dua kali. UI dan worker tidak memiliki scheduler terpisah.
- F-SCH-08: mode battery/AC dan metered network dapat dikonfigurasi; default konservatif pada LAB, dijelaskan saat setup. Penundaan tampil sebagai DEFERRED, bukan SUCCESS.

## 13. Mirror opsional

- F-MIR-01: mirror adalah salinan file biasa dari snapshot backup sukses. Default OFF pada produk umum; profil NAS dapat mewajibkannya per job.
- F-MIR-02: v1 memakai direktori mirror lokal NTFS khusus milik aplikasi. Tidak menulis ke NAS source. Setiap mirror memiliki marker ownership job/repo/generation.
- F-MIR-03: baseline usulan memakai generation staging: restore ke generation baru, validasi completion, lalu publikasikan sebagai Latest. Generation terakhir yang sukses tidak ditimpa ketika staging gagal.
- F-MIR-04: publikasi harus konsisten dan crash-recoverable melalui journal. Tidak mengklaim operasi multi-rename Windows sebagai transaksi atomik tanpa bukti. Latest tidak boleh mengarah ke generation yang belum selesai.
- F-MIR-05: generation baru memerlukan kapasitas untuk salinan lengkap sambil generation lama masih ada. Preflight menghitung kebutuhan ini + cadangan + temp/cache. Tampilkan estimasi dan overhead dengan jelas.
- F-MIR-06: jangan menggunakan hardlink/reflink untuk mengoptimalkan generation tanpa rancangan yang membuktikan perubahan tidak merusak generation lama. Optimasi incremental generation adalah P1 setelah baseline benar.
- F-MIR-07: cleanup generation hanya menyentuh direktori yang terbukti milik aplikasi, dengan canonical-path dan reparse-point checks. Tidak melakukan penghapusan wildcard berdasarkan nama share saja.
- F-MIR-08: mirror yang required gagal membuat aggregate PARTIAL jika backup sudah sukses. Snapshot sukses tetap ada. Mirror opsional OFF menjadi NOT_REQUIRED, bukan gagal.
- F-MIR-09: mirror failure tidak otomatis menghentikan retensi job lain. Retensi job yang backup-nya sukses dinilai menurut syarat §15; kebijakan menjaga last known good mirror/snapshot tetap berlaku.
- F-MIR-10: UI menampilkan last published snapshot dan age, terpisah dari last attempted mirror. Jangan menandai folder lama sebagai baru diperbarui setelah restore gagal.

## 14. Snapshot browser dan restore

- F-RST-01: filter berdasarkan repository, managed/unmanaged, job, tag, tanggal, dan status evidence. File browser membaca isi snapshot dari repository, tidak memindai ulang NAS untuk menampilkan versi.
- F-RST-02: daftar besar dipaginasi/virtualized, lazy-load per direktori; search mempunyai batas scope dan progress.
- F-RST-03: restore v1 selalu membuat folder baru yang belum ada di bawah parent pilihan. Tidak memakai default source path sebagai target. Menolak target source, app data, repository, cache, mirror, root volume, dan lokasi berbahaya lain.
- F-RST-04: restore plan menyebut snapshot ID, source selection, target, kebutuhan ruang estimasi, metadata limitation, dan backend transfer cost bila relevan/tersedia.
- F-RST-05: path traversal, absolute-path escape, alternate data stream/reserved names, dan link escape harus ditangani sesuai platform. Tidak menulis di luar root restore yang disetujui.
- F-RST-06: restore mempunyai operation/result sendiri; exit 0 + summary diperlukan. Partial output setelah cancel/fail diberi label belum lengkap dan tidak dibersihkan tanpa tindakan pengguna.
- F-RST-07: tersedia verifikasi restore: hash dibandingkan pada fixture pengujian; verifikasi data repository/restore aktual dibedakan dari sekadar jumlah file. Jangan menjanjikan hash semua file produksi telah diverifikasi jika belum dilakukan.
- F-RST-08: encrypted repository yang dipilih dapat dibuka dengan recovery credential yang benar walaupun metadata aplikasi lama tidak ada. Riwayat operasi lama mungkin tidak dapat direkonstruksi dan harus ditandai sebagai imported inventory.

## 15. Retensi, forget, prune, dan check

- F-RET-01: default usulan retensi 30d menggunakan semantik `keep-within` Restic; konfigurasi mendukung durasi dan kebijakan count/bucket yang diberi penjelasan berbeda. Durasi mengacu pada snapshot terbaru menurut aturan engine, bukan janji hapus tepat pada umur kalender tertentu.
- F-RET-02: kepemilikan app/instance/job membatasi snapshot yang boleh dipertimbangkan. Snapshot unmanaged tidak dibersihkan otomatis. Scope/ID plan disimpan sebelum mutasi.
- F-RET-03: preview menghasilkan daftar snapshot keep/remove, alasan, identitas repo, policy revision, waktu, dan estimasi ruang yang diberi label estimasi. Actual removal memakai ID yang sudah dibatasi dan diverifikasi ulang, bukan query luas yang berubah diam-diam.
- F-RET-04: scheduled cleanup memerlukan policy yang diaktifkan pengguna. First cleanup, perubahan policy yang memperluas delete, dan ambang delete tidak wajar meminta review plan; nilai ambang awal harus ditetapkan dalam ADR sebelum coding jalur delete.
- F-RET-05: backup gagal/parsial, identitas source meragukan, snapshot masa depan/jam tidak wajar, inventory tidak valid, atau repository health error menahan cleanup terkait. Jangan menghapus last successful snapshot job.
- F-RET-06: mirror gagal sendiri tidak membatalkan snapshot sukses. Retensi dapat berjalan bila kondisi keselamatan backup terpenuhi dan reference snapshot untuk mirror/recovery masih dilindungi; status mirror tetap gagal. Kegagalan satu job tidak menahan seluruh repository tanpa alasan yang eksplisit.
- F-RET-07: forget dan prune merupakan operasi berbeda. Forget berhasil tidak berarti ruang sudah dibebaskan. Prune mengikuti kemampuan backend dan jadwal serta tidak berjalan bersamaan dengan operasi konflik.
- F-RET-08: append-only atau credential read-only menonaktifkan tindakan yang tidak didukung dengan alasan yang jelas; tidak mencoba melewati kebijakan backend.
- F-RET-09: check mendukung struktur, subset data, dan full data read; UI mencantumkan scope, tanggal, durasi, hasil, serta sampel/subset yang digunakan. Struktur PASS bukan full-content verification.
- F-RET-10: tidak menjalankan repair, migrate repository format, atau force unlock otomatis. Diagnosis menunjukkan pemilik lock bila tersedia dan tindakan yang dapat ditinjau.
- F-RET-11: failure prune/check mempertahankan bukti, melaporkan ERROR, dan menahan mutasi berikutnya yang tidak aman. Tidak mengubah status backup lama menjadi verified restore.

## 16. Log, history, dan laporan

- F-LOG-01: semua operation/attempt mempunyai ID unik; batch mempunyai parent ID. Setiap event mencatat UTC timestamp, display offset, instance/job/repo IDs, phase, severity, event code, serta fields terstruktur.
- F-LOG-02: raw stdout/stderr disimpan streaming dan diberi channel; bukan menampung seluruh job dalam RAM. Queue/buffer dibatasi dengan backpressure; log tidak boleh dibuang diam-diam.
- F-LOG-03: log item dari output engine menyertakan path, jenis item bila diketahui, action, bytes, durasi, error dan observation time. Excluded item tidak otomatis dianggap memiliki event sendiri. Detail input yang tidak direkam ditandai tidak tersedia.
- F-LOG-04: hasil fase, exit code, full snapshot ID, file counts, logical bytes, packed bytes, sampled resources, serta sumber ukuran/time harus tersedia. Missing evidence = UNKNOWN/NOT_RECORDED; bukan nol atau lulus.
- F-LOG-05: ringkasan TXT memakai blok job/share yang jelas, timestamp, index, fase BACKUP/MIRROR/RETENTION/CHECK, error di lokasi relevan, evidence path, dan completion footer hanya setelah terminal state tersimpan.
- F-LOG-06: arsip per-run mencakup `events.jsonl`, raw engine logs, `files.jsonl` atau index setara, `summary.json`, `summary.txt`, snapshot inventory, cleanup plan/result bila ada, dan `manifest.sha256`.
- F-LOG-07: default usulan simpan bukti 365 hari dan kompres raw/item setelah 30 hari. Log retention terpisah dari snapshot retention. Ringkasan dan laporan tetap mudah dibuka tanpa menjalankan Restic.
- F-LOG-08: lifecycle log tidak menghapus operation aktif, bukti cleanup belum selesai, atau file di luar managed log root. Kehabisan ruang log menjadi error yang terlihat, bukan sukses tanpa bukti.
- F-LOG-09: laporan mingguan Senin–Minggu, default generated Senin 08.00 timezone pilihan. Mendukung interval khusus, regeneration, TXT dan JSON, checksum, serta Open in Notepad.
- F-LOG-10: expected jobs dihitung dari schedule dan scope revision yang berlaku saat occurrence, bukan konfigurasi saat laporan dibuat. Semua attempt tetap ada; daily last-attempt/last-success disajikan dengan label berbeda.
- F-LOG-11: scheduled, manual, catch-up, retry, dan restore tidak dicampur untuk menghitung kepatuhan jadwal. Parse failure menghasilkan UNKNOWN dan referensi bukti.
- F-LOG-12: laporan memisahkan hasil job, health/resource warning, snapshot freshness/RPO, coverage interval, retention execution, integrity evidence, dan restore evidence/RTO.
- F-LOG-13: semua secret, token, auth URI/query, credential-file content, dan environment sensitif disensor sebelum persisten. Export diagnostics menampilkan scope dan redaction; paths pribadi dapat disamarkan pada export dukungan.
- F-LOG-14: manifest/hash membantu mendeteksi perubahan file; tidak dipasarkan sebagai audit log tahan manipulasi oleh administrator lokal atau sertifikasi enterprise.

## 17. Model status dan penilaian kesehatan

### 17.1 State operasi

`QUEUED -> PREFLIGHT -> RUNNING -> FINALIZING -> SUCCESS | PARTIAL | FAILED | CANCELLED | INTERRUPTED`.

State penjadwalan `PENDING`, `DEFERRED`, `MISSED`, `DISABLED`; evidence yang tidak dapat dipercaya `UNKNOWN`. Fase dapat bernilai `NOT_RUN`, `RUNNING`, `SUCCESS`, `PARTIAL`, `FAILED`, `SKIPPED_POLICY`, `NOT_REQUIRED`, `BLOCKED`, `CANCELLED`. Nilai PARTIAL pada fase BACKUP mencakup snapshot yang tidak sepenuhnya membaca source sesuai klasifikasi engine.

- `SUCCESS`: semua fase yang required berhasil dan terminal evidence sudah tersimpan.
- `PARTIAL`: sebagian hasil yang bermanfaat tersedia, tetapi ada required phase gagal/tidak lengkap.
- `FAILED`: hasil backup/restore yang diwajibkan tidak tercapai atau bukti sukses tidak cukup.
- `CANCELLED`: permintaan cancel telah ditangani; snapshot/output yang sempat ada tetap dijelaskan.
- `INTERRUPTED`: service/proses terhenti tanpa terminal completion yang sah dan direkonsiliasi.

`health_status = OK | WARNING | ERROR | UNKNOWN` terpisah. Warning RAM tidak otomatis membatalkan backup yang benar-benar sukses. Worker terputus tidak menampilkan progress lama sebagai masih berjalan selamanya.

### 17.2 Freshness dan RPO

- F-HLT-01: threshold RPO configurable per job; preset NAS 24 jam. Umur dihitung dari timestamp snapshot yang dinyatakan sebagai titik backup, bukan waktu operator membuka UI.
- F-HLT-02: tampilkan snapshot capture time dan completion time bila keduanya tersedia. Tidak memakai completion yang lebih baru untuk menyamarkan usia data.
- F-HLT-03: tidak ada toleransi tersembunyi yang membuat batas 24 jam menjadi 30 jam. Grace period bila ada ditampilkan sebagai setting berbeda dan tidak mengubah target RPO.
- F-HLT-04: saat snapshot belum ada, tampilkan NO_BACKUP; saat backup aktif tetapi snapshot sebelumnya sudah tua, tetap tampilkan stale.
- F-HLT-05: sasaran RTO adalah target yang memerlukan bukti restore. 'Job sukses' atau 'folder ada' tidak cukup untuk menyatakan RTO terpenuhi.

## 18. Resource dan kapasitas

- F-RES-01: resource sampled sekitar 10 detik secara usulan: RAM available, engine working set, CPU, local free space, throughput. Peaks/minima diberi label sampled.
- F-RES-02: threshold kapasitas configurable per volume dengan bytes dan/atau persentase. Preset NAS historis 100 GiB bukan default wajib untuk laptop kecil. Setup menghitung dan menampilkan nilai yang akan digunakan.
- F-RES-03: initial mirror/restore memeriksa kebutuhan source logical bytes + reserve + temp/overhead. Estimasi dari snapshot tidak dianggap ukuran fisik terkompresi.
- F-RES-04: saat pekerjaan berjalan, threshold stop/pause dibedakan dari warning. Penghentian akibat disk darurat harus terukur dan tercatat, tidak membiarkan volume penuh hanya karena preflight pernah lolos.
- F-RES-05: quota backend yang tidak dapat diperoleh menjadi UNKNOWN; produk tidak mengarang free space cloud. Cache/temp lokal tetap dibatasi/diamati.
- F-RES-06: membuka Overview/History menggunakan data lokal dan cache metadata; tidak memindai source/NAS berulang. Browsing snapshot membaca repository sesuai kebutuhan dan diberi progress.
- F-RES-07: throughput/read concurrency/bandwidth limits disediakan melalui setting engine yang didukung dan tervalidasi. Jangan menjanjikan hard RAM limit bila mekanismenya tidak tersedia.
- F-RES-08: repository, mirror, cache, logs, dan data lain dilaporkan terpisah; junction tidak dihitung sebagai salinan kedua. Setiap angka memiliki source/precision/observation time.

## 19. Akses dan pengelolaan secret

- F-SEC-01: pemilik instalasi adalah SID Windows yang dicatat saat setup. Tidak ada login/role aplikasi baru pada v1, tetapi IPC tetap mengautentikasi identitas Windows pada setiap koneksi.
- F-SEC-02: UI tidak menjadi shell administrator umum. Worker hanya menerima typed commands yang diizinkan; input divalidasi ulang di worker.
- F-SEC-03: vault dienkripsi dengan mekanisme Windows yang cocok dengan worker; ACL membatasi owner dan service identity. Scope DPAPI machine tidak dianggap memberi isolasi akun tanpa ACL.
- F-SEC-04: secret tidak dimasukkan ke source code, Git, contoh config, test fixture, log, artefak PRD, memory agent, crash dump export, atau command-line argument.
- F-SEC-05: bila provider memerlukan file credential sementara, tempatkan di direktori per-operation dengan ACL ketat, hapus setelah pemakaian, dan rekonsiliasi sisa file saat startup. Jangan mengklaim secure erasure dari SSD.
- F-SEC-06: SFTP memverifikasi known-host; custom CA/TLS trust merupakan konfigurasi eksplisit. URI/backend input tidak membuka arbitrary executable path.
- F-SEC-07: app tidak membuka port jaringan untuk UI/worker pada v1. IPC lokal mempunyai ACL eksplisit, versioned contract, owner validation, size/rate limits, dan tidak menerima remote clients.
- F-SEC-08: direktori repo, mirror, logs, restore, cache, dan vault diverifikasi canonical path, volume/ownership, serta reparse ancestors sebelum operasi berbahaya. Current directory bukan dasar keputusan penghapusan.
- F-SEC-09: diagnostics tidak memperlihatkan repository passphrase. Recovery kit dienkripsi dengan password ekspor terpisah; UI menjelaskan kehilangan key dapat membuat backup tidak dapat dipulihkan.
- F-SEC-10: export config biasa tidak mengandung secret. Pemindahan laptop ke VM meminta secret dimasukkan kembali atau recovery import terenkripsi; DPAPI blob tidak dianggap portable antar mesin.
- F-SEC-11: worker berprivilege tidak menjadi proxy peningkatan hak akses untuk owner biasa. Source/target lokal diperiksa terhadap hak owner dan approved roots; root sistem, direktori binary/OS dan lokasi tak diizinkan ditolak. Perluasan hak backup khusus atau approved roots sensitif memerlukan konfigurasi elevasi yang eksplisit dan diaudit.

## 20. Instalasi, upgrade, recovery, dan uninstall

- F-INS-01: paket installer Windows x64, dapat dipasang ulang dan di-upgrade; runtime dibundel atau prerequisite dijelaskan. Pengguna tidak membutuhkan SDK untuk menjalankan produk.
- F-INS-02: binary aplikasi, engine, helper, dan versi dependencies dicatat beserta checksum dan sumber. Binary engine resmi dipin; update tidak berjalan diam-diam saat job aktif.
- F-INS-03: installer memerlukan elevasi hanya untuk tindakan sistem yang sesuai; UI sehari-hari memakai owner identity. Tidak mengambil alih task/service lain berdasarkan nama proses generik.
- F-INS-04: installation ID, config, DB, logs, vault dan repo dipisahkan. Upgrade mencadangkan metadata aplikasi dan mempunyai schema migration serta rollback yang dijelaskan.
- F-INS-05: uninstall default mempertahankan repository, mirror, recovery material, dan history. Data purge harus tindakan terpisah yang spesifik serta terkonfirmasi.
- F-INS-06: fresh install dapat attach existing repository dengan password benar dan membangun inventory. Hal ini tidak otomatis merekonstruksi history yang hilang.
- F-INS-07: recovery drill meliputi laptop/app metadata hilang, install ulang, import config/recovery kit, attach repo, browse dan restore ke folder baru.
- F-INS-08: status penandatanganan installer dicatat jujur; unsigned development build tidak disebut signed/trusted release. Kebijakan code-signing final dicatat sebelum distribusi luas.

## 21. Data dan identitas minimum

ID immutable: `installation_id`, `repository_id`, `job_id`, `scope_revision_id`, `schedule_occurrence_id`, `operation_id`, `attempt_id`, `snapshot_id`, `mirror_generation_id`, `credential_ref`, `cleanup_plan_id`.

Entitas persisten minimum:

1. Settings/installation owner dan environment.
2. Repository configuration/capabilities/identity/version.
3. Job configuration dan revisi scope/schedule/policy.
4. Credentials reference; isi vault terpisah.
5. Schedule occurrences dan attempt links.
6. Operation/phase results dan resource observations.
7. Snapshot inventory dan ownership mapping.
8. Restore plans/results dan integrity evidence.
9. Mirror generations/publication journal.
10. Cleanup plans/commit result/audit record.
11. Reports dan evidence manifest.
12. Repository size observations, duration evidence, analytics projections/cache dan formula version.

State harus crash-recoverable. Final summary dan terminal operation state ditulis dengan urutan yang dapat direkonsiliasi; file corrupt tidak mengubah FAILED menjadi SUCCESS. Dokumentasikan siapa penulis tunggal DB dan bagaimana UI membaca data tanpa mengubah vault atau repository.

## 22. Target nonfungsional usulan

| ID | Target | Cara penilaian |
|---|---|---|
| NFR-01 | UI responsif; aksi lokal mendapat acknowledgement dalam 1 detik pada laptop uji | Rekaman timing; network task tetap async |
| NFR-02 | First usable screen sekitar <=5 detik pada mesin referensi, tanpa membuka repo remote saat startup | Cold/warm start dengan spesifikasi tercatat |
| NFR-03 | History 100.000 operasi dan list 100.000 item tidak diload seluruhnya ke UI | Paging, memory profile, scroll/search |
| NFR-04 | Idle UI+worker incremental RAM target <=350 MiB, engine tidak termasuk; active orchestration tidak tumbuh sebanding panjang raw log | Baseline dan soak measurements; target dibekukan setelah prototipe |
| NFR-05 | Metadata engine/OS/konfigurasi membuat hasil uji dapat direproduksi | Evidence bundle per build |
| NFR-06 | Satu kegagalan backend/job tidak merusak data job lain atau menghentikan scheduler selamanya | Fault-injection di LAB |
| NFR-07 | 7 hari soak lokal berturut-turut, minimum 7 scheduled cycles, 2 reboot, dan seluruh critical scenarios PASS sebelum stable review | Semua log dan manifest tersedia |
| NFR-08 | Tidak ada P0/P1 defect terbuka; tidak ada known data-loss, secret exposure, atau false-success defect | Audit triage dan rerun setelah fix |

Target resource adalah kebutuhan produk usulan, bukan hasil ukur yang sudah tercapai. Semua pengujian memakai mesin, dataset, dan backend yang disebutkan dalam bukti.

## 23. Tahapan pekerjaan agent pelaksana

| Gate | Hasil yang dapat ditinjau | Syarat lanjut |
|---|---|---|
| G0 — PRD freeze | PRD disetujui; ADR, platform, nama kerja, policy defaults, backend matrix jelas | Keputusan P0 tertutup |
| G0V — Visual baseline | Ringkasan, Detail Job, Aktivitas, Analitik, font sample, ikon dan token mengikuti UI_DESIGN_BRIEF | Review pemilik produk sebelum seluruh layar dibuat |
| G1 — Fondasi lokal | UI native, worker, IPC, vault, storage, adapter Restic, logging; fake dataset | Tidak menyentuh produksi; core acceptance PASS |
| G2 — Local end-to-end | Backup/version/restore/mirror/cleanup/recovery dan installer | Failure scenarios, hash fixture, uninstall preserve PASS |
| G3 — Backend breadth | Semua backend mandatory mempunyai wizard + bukti integrasi nyata yang relevan | Tidak ada backend diam-diam deferred |
| G4 — NAS read trial | Satu share yang dipilih, repo LAB, source read-only, resource observations | Akses unattended + hasil verifikasi diterima |
| G5 — Release candidate | Source/artifacts/docs/checksums/test evidence/known issues lengkap | Audit independen dan soak lulus |
| G6 — v1 Stable | Build yang sama dengan yang diaudit, semua P0/backend gate PASS | Persetujuan pemilik produk atas hasil konkret |
| G7 — VM104 deployment | Rencana fresh install + repository baru + rollback + kapasitas dan OS tervalidasi | Otorisasi pelaksanaan terpisah; tidak otomatis dari PRD |

Jangan menyebut G1/G2 atau UI mockup sebagai v1 Stable. Agent pelaksana menyerahkan pekerjaan per gate; auditor tidak perlu percaya narasi 'sudah selesai' tanpa bukti.

## 24. Kriteria penerimaan ringkas

- Semua keputusan pengguna pada §2 dan backend pada §8 terlaksana.
- UI dan worker independen, jadwal berjalan tanpa UI/login sesuai kemampuan platform.
- Backup partial/failed tidak menjadi false success; mirror dan retensi terpisah.
- Restore hanya folder baru, tidak menulis source, serta isi fixture sesuai hash.
- Tidak ada cross-job deletion, overwrite source, shared-secret leakage, atau penghapusan data saat uninstall.
- History/report memakai scope efektif dan menyimpan semua attempts.
- Recovery dari instalasi baru terbukti.
- Semua P0 pada `ACCEPTANCE_AND_AUDIT.md` mempunyai evidence PASS; pengecualian P0 memerlukan perubahan PRD eksplisit, bukan waiver yang disembunyikan.

## 25. Profil penerapan VM104 — referensi historis

Bagian ini bukan konfigurasi default produk dan tidak membuktikan kondisi server terkini.

- Mesin terakhir dibahas: Windows VM 10.11.125.104; source NAS 10.11.125.33; penyimpanan VM berada pada Sangfor.
- Konfigurasi lokal historis mencatat 19 share: `dep-fgp`, `dep-fgd FTN`, `dep-fmc`, `dep-hrd`, `dep-keu`, `dep-fet-ftn`, `dep-fpd`, `dep-fus`, `Gambar Bangunan FTN`, `foto-container-import`, `outstanding ftu-fus`, `BPC FTN`, `mr-dcr`, `dep-log`, `ofe`, `dep-aat`, `Kerani FTN`, `Ongkos Angkut FTN`, `Premix FTN`.
- `mpy` dikeluarkan atas permintaan pengguna; tidak ditambahkan kembali sebagai preset aktif.
- Jadwal historis 20.30 UTC+7; laporan Senin 08.00; retensi 30d; arsip log 365 hari. Semua diverifikasi kembali saat gate produksi.
- Repository produksi baru tidak menggunakan ulang path lama secara otomatis. Path dan kapasitas dipilih setelah audit deployment.
- Kondisi OS VM104 terakhir diketahui Windows 10 Pro 22H2. Kompatibilitas runtime dan status dukungan OS harus diselesaikan sebelum komitmen deployment; lihat `DECISIONS.md`.

## 26. Keputusan terbuka untuk diskusi sebelum freeze

| ID | Topik | Usulan awal | Dampak |
|---|---|---|---|
| OQ-01 | Detail identitas visual | Nama Restic Desktop telah disepakati; arah myBCA sudah diminta, font/ikon/token final menunggu review | Packaging, service names dan baseline visual |
| OQ-02 | Detail stack | C# WPF disepakati; .NET 10 LTS, worker service, SQLite dan IPC lokal masih usulan | ADR dan platform/OS gate tetap wajib |
| OQ-03 | Bahasa | Indonesia default + English | String resources dan laporan |
| OQ-04 | Mirror | Opsional; generation staging lokal NTFS; required pada profil NAS bila dipilih | Peak disk dan waktu materialisasi |
| OQ-05 | Maintenance defaults | Retensi 30d; prune/check terjadwal terpisah; ambang delete dibekukan melalui ADR | Kapasitas dan keselamatan |
| OQ-06 | Data root dan installer format | Pemilih data root; binary terpisah dari repository; paket offline x64 | Recovery/uninstall |
| OQ-07 | Rencana akun/layanan uji semua backend | Endpoint/namespace/kuota kecil yang dapat ditinjau | G3 tidak bisa PASS tanpa bukti |
| OQ-08 | OS target VM104 | Audit saat cutover; OS yang mendukung runtime atau exception eksplisit yang ditinjau | Gate produksi |
| OQ-09 | Notifikasi v1 | Windows notification saat owner login + health/report persisten; integrasi eksternal P1 | Jangan menganggap toast menjangkau user saat logout |

## 27. Referensi teknis

Referensi menunjukkan kemampuan platform/engine; requirement produk di atas adalah rancangan kita, bukan klaim semua fitur sudah tersedia.

- [Restic scripting / JSON / exit codes](https://restic.readthedocs.io/en/stable/075_scripting.html)
- [Backend repository resmi](https://restic.readthedocs.io/en/stable/030_preparing_a_new_repo.html)
- [Backup](https://restic.readthedocs.io/en/stable/040_backup.html)
- [Restore](https://restic.readthedocs.io/en/stable/050_restore.html)
- [Forget dan prune](https://restic.readthedocs.io/en/stable/060_forget.html)
- [WPF](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/overview/)
- [.NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
- [.NET on Windows](https://learn.microsoft.com/en-us/dotnet/core/install/windows)
- [Windows worker service](https://learn.microsoft.com/en-us/dotnet/core/extensions/windows-service)
- [DPAPI](https://learn.microsoft.com/en-us/dotnet/standard/security/how-to-use-data-protection)
- [Named-pipe access control](https://learn.microsoft.com/en-us/windows/win32/ipc/named-pipe-security-and-access-rights)

Catatan referensi per 12 November 2026: .NET 10 adalah LTS aktif; .NET 8/9 telah melewati tanggal dukungan yang tercantum. Dukungan runtime juga bergantung pada OS. Kemampuan berjalan pada Windows 10 Pro tidak otomatis berarti platform tersebut masih didukung vendor.
