# Spesifikasi alur dan tampilan — draft 0.4

Dokumen ini menetapkan perilaku layar untuk agent UI. Sketsa adalah susunan informasi, bukan desain visual final. Semua angka contoh adalah fixture; tidak menunjukkan kondisi NAS/VM nyata.

Arahan visual pengguna: referensi myBCA, dengan perhatian khusus pada font dan ikon serta penolakan terhadap tampilan template AI. Baca `UI_DESIGN_BRIEF.md` sebelum membuat mockup. Sketsa teks di bawah tidak memberi izin memakai style default toolkit sebagai desain akhir.

## 1. Shell aplikasi

```text
Restic Desktop                         LAB | Worker: Connected
--------------------------------------------------------------
Overview     | Judul halaman / filter / waktu observasi
Jobs         |
Activity     | Konten utama
Repositories |
Snapshots    |
Mirrors      |
History      |
Analytics    |
Reports      |
Settings     | Status bar: antrean / fase / last refresh
```

- Identitas environment LAB/PRODUCTION selalu terlihat. Label ini tidak cukup menjadi pengaman sendiri; worker tetap menegakkan path dan scope.
- Tidak ada persentase 'aman' atau klaim 'semua terlindungi' tanpa definisi. Gunakan jumlah job, usia snapshot, hasil fase, dan evidence.
- UI tetap terbuka untuk membaca history ketika worker offline; indikator disconnected terlihat dan tindakan yang membutuhkan worker dinonaktifkan dengan alasan.
- Pesan: apa yang gagal, lokasi/job terkait, dampak terhadap hasil, dan tindakan yang dapat dipilih. Error teknis/exit code bisa diperluas dan disalin.

## 2. First Run

Urutan: owner Windows -> data root -> engine/helper readiness -> environment -> tambah repository -> tambah job -> preview konfigurasi -> pilih manual first run atau aktifkan jadwal.

Tidak menjalankan init/backup hanya karena wizard dibuka. Init adalah tindakan eksplisit setelah target/repo identity, passphrase dan recovery warning ditampilkan. Attach repository tidak menyalakan cleanup otomatis. Jika lokasi berisi data tetapi bukan repo valid, wizard meminta lokasi baru atau pemeriksaan; tidak menimpa isi.

Readiness menampilkan dukungan platform, keberadaan worker, binary/helper version/digest, kemampuan menyimpan vault, dan masalah permission. Satu prerequisite gagal tidak disembunyikan oleh green check keseluruhan.

## 3. Overview dan Jobs

```text
JOB          LAST BACKUP  SNAPSHOT AGE  MIRROR       RETENTION  HEALTH
Documents    SUCCESS      12h 04m       SUCCESS      SUCCESS    OK
Pictures     SUCCESS      12h 11m       FAILED       SUCCESS    ERROR
Archive      PARTIAL      2d 03h        NOT_REQUIRED BLOCKED    ERROR
```

Nilai merupakan job terkini dengan state terpisah. Row Pictures tidak berubah menjadi 'backup gagal' hanya karena mirror error; aggregate dapat PARTIAL. Row Archive tidak dianggap fresh dari attempt partial yang belum memenuhi kelengkapan.

Job Detail mempunyai tabs Summary, Sources, Schedule, Policy, Runs, Snapshots, Mirror. Tampilkan immutable ID, revision efektif, repository, source roots, exclusions, dan expected next schedule.

Run Now -> tampilkan scope dan policy yang akan digunakan -> antrekan. Klik berulang tidak menggandakan request. Edit ketika job berjalan menghasilkan revision baru untuk run berikutnya, tidak mengubah scope run aktif.

Disable Job menjelaskan bahwa jadwal berhenti tetapi snapshot/mirror tidak dihapus. Delete Job tidak dijadikan shortcut purge. Tombol maintenance berbahaya menuju preview aktual.

## 4. Activity

Tampilkan batch/operation/attempt ID, source yang sedang diproses, fase, elapsed, files/bytes done, estimated total dan ETA bila tersedia. Total boleh bertambah saat scan; progress tidak dipalsukan menjadi pasti.

Cancel -> jelaskan fase dan kemungkinan partial output -> request cancel -> CANCELLING -> state terminal setelah worker menyelesaikan tindakan. Menutup window bukan cancel. Kehilangan IPC bukan bukti child berhenti.

## 5. Repository wizard

Pilih backend dahulu; tampilkan field yang relevan dan advanced fields yang tervalidasi. Secret input tidak dimunculkan kembali pada URI preview. Helper requirement untuk SFTP/rclone ditampilkan sebelum activation.

Test Connection menyebut operasi yang dilakukan: baca config/metadata, verifikasi trust, atau membuat objek uji pada namespace khusus. Hasil menunjukkan identity, supported capability dan unattended readiness; tidak hanya 'connected'.

Quota unknown, append-only atau read-only merupakan state sah. Tombol prune/forget tidak aktif bila credential/backend tidak mengizinkan. Tidak ada penawaran bypass auth/trust otomatis setelah gagal.

## 6. Snapshots dan Restore

Pilih repository -> job atau unmanaged -> tanggal/snapshot -> lazy-load folder -> pilih item -> Create Restore Plan -> target parent -> folder baru yang diusulkan -> preview -> Restore.

Snapshot full ID tetap terikat selama flow. Refresh inventory tidak mengganti ID yang sedang dipilih dengan latest global. Perubahan selection membatalkan plan lama.

Confirmation menampilkan source version time, files/folders yang dipilih, destination baru, ruang estimasi dan batas metadata. Tidak tersedia checkbox 'overwrite source' pada v1.

Hasil memiliki status restore sendiri, target path, durasi, exit code, verification method/result dan evidence. Tombol Open Folder tersedia untuk hasil partial dengan label yang jelas. Verifikasi belum dilakukan tidak ditampilkan sebagai verified.

## 7. Mirrors

Per job: enabled/required, mirror root, last attempted result, last published snapshot/time, generation size dan disk budget. Tombol Open Latest membuka salinan committed; bukan generation staging.

Jika kapasitas kurang: tampilkan available bytes, required estimate, reserve, source estimate time, dan efeknya. Backup yang sudah selesai tetap terlihat sukses; mirror BLOCKED/FAILED dan aggregate PARTIAL bila required.

Perubahan nama source/job tidak mengubah ownership marker atau menghapus generation lama tanpa rencana. Perubahan mirror root memerlukan preview dan pilihan mempertahankan salinan lama.

## 8. History, Logs dan Reports

Filter occurrence, attempt, manual/scheduled/catch-up/retry, status, backend, job, tanggal. Semua attempts dapat dibuka. Detail memperlihatkan phase timeline dan evidence; status terakhir dan terakhir sukses tidak dicampur.

Open Summary, Open Item Log, Open Raw Output dan Open Evidence Folder harus tersedia. File besar ditampilkan bertahap; Open in Notepad membuka artefak yang memang ada. Data tidak tersedia diberi NOT_RECORDED, tidak dihasilkan palsu untuk mempercantik UI.

Weekly Report flow: pilih interval/timezone -> generate dari history lokal -> ringkasan coverage/exceptions -> Open TXT / Export JSON. Bila parsing history gagal, laporan UNKNOWN/PARTIAL beserta daftar error, bukan weekly SUCCESS penuh.

### Contoh struktur ringkasan TXT

```text
================================================================================
BACKUP JOB / Documents                                            RESULT: PARTIAL
================================================================================
Run ID          : <operation-id>
Started         : <timestamp with offset>
Completed       : <timestamp with offset>
Duration        : <elapsed>
Snapshot ID     : <full snapshot id>

[01] BACKUP                                                        SUCCESS
Source          : C:\Example\Documents
Files           : <count>
Logical bytes   : <bytes> / <readable size>
Packed added    : <bytes> / <readable size>
Exit code       : 0

[02] MIRROR                                                        FAILED
Last published  : <previous complete snapshot id>
Error code      : DISK_RESERVE_NOT_MET
Required bytes  : <estimated staging + reserve>
Available bytes : <observed bytes>

[03] RETENTION                                                     SUCCESS
Policy          : keep-within 30d / scope job:<id>
Snapshots kept  : <count>
Removed         : <count>
Prune           : NOT_RUN / scheduled separately

HEALTH          : ERROR
Evidence        : <local evidence path>
================================================================================
END JOB / <operation-id> / PARTIAL
================================================================================
```

Format log final mengikuti data yang benar-benar tersedia. Angka pada template bukan nilai default. Pada operasi tanpa terminal record, END JOB tidak ditampilkan dan completion diberi INTERRUPTED/NOT_RECORDED sesuai evidence.

## 9. Settings dan recovery

Settings tidak menjadi editor shell. Perubahan engine, data root, owner, dan policy sensitif menampilkan konsekuensi, revision, dan kebutuhan restart. Worker menolak perubahan yang berbahaya ketika operasi masih aktif.

Recovery export mempunyai pilihan jelas: config tanpa secret atau recovery kit terenkripsi. File target baru dipilih; password kit tidak disimpan bersama kit. Flow import memvalidasi versi, decrypt, menunjukkan perubahan konfigurasi, dan meminta remapping path/credential saat pindah mesin.

## 10. Bukti UI untuk audit

Screenshot/video diperlukan untuk first-run, long-path/error handling, responsive activity, worker offline, failed mirror, snapshot selection dan restore preview, cleanup confirmation, export/redaction, DPI/keyboard, serta install/upgrade/uninstall.

Auditor menilai screenshot bersama state/log aktual. Mock UI harus diberi label mock dan tidak dihitung sebagai keberhasilan backend atau release gate.

## 11. Analitik

Halaman tersendiri dengan susunan berikut. Makna angka dan pemilihan attempt mengikuti `ANALYTICS_SPEC.md`.

```text
Analitik                         Data diamati: <timestamp> / <timezone>
[7 hari] [30 hari] [Rentang khusus]  [Repository] [Job] [Scheduled]
----------------------------------------------------------------------
Hasil backup harian
<bar bertumpuk; Berhasil / Parsial / Gagal / Jadwal terlewat>
Coverage: <hasil terpercaya>/<expected>   Aktif/unknown: <counts>
----------------------------------------------------------------------
Pemakaian repository                   <pilih satu repository>
<garis ukuran hasil observasi; gap tetap gap>
Metode: <quantity/method>  Baseline: <time>  Delta: <value or unavailable>
----------------------------------------------------------------------
Durasi pekerjaan                     [Fase backup / Seluruh pekerjaan]
<bar horizontal per job; mean dan jumlah sampel valid>
----------------------------------------------------------------------
Detail untuk selection / <filter dan formula version>
<tabel occurrence/attempt/observation + tombol Buka detail/bukti>
```

Tata letak boleh memanfaatkan dua kolom pada desktop lebar dan bertumpuk pada ukuran kecil. Jumlah grafik tetap tiga; tidak membuat banyak kartu tambahan untuk setiap angka. Header/filter tidak menghilang ketika scroll tabel panjang.

Default tidak mencampur manual jobs dan scheduled compliance. Klik chart membuka baris yang membentuk nilai tersebut. Tombol Export TXT/JSON memakai selection, cutoff dan timezone yang sama. Loading, no data, stale observation dan worker disconnected mempunyai state yang dapat dibedakan.
