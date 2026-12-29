# Acceptance dan audit — draft 0.4

Dokumen ini adalah rencana validasi untuk agent pelaksana sesudah implementasi diotorisasi. Tidak ada skenario di bawah yang sudah dijalankan oleh penyusunan PRD ini.

## 1. Arti status bukti

| Status | Definisi |
|---|---|
| NOT_RUN | Belum dieksekusi. |
| PASS | Expected result terpenuhi dan evidence dapat diperiksa. |
| FAIL | Ada hasil yang bertentangan dengan expected result. |
| BLOCKED | Dependensi/lingkungan menghalangi eksekusi; alasan dan kebutuhan dicatat. |
| PENDING_EXTERNAL_VALIDATION | Memerlukan layanan/credential/endpoint eksternal yang belum tersedia. |
| NOT_APPLICABLE | Hanya untuk skenario yang benar-benar tidak relevan menurut matriks capability yang disetujui; tidak menghapus backend wajib. |

Agent tidak boleh memakai 'implemented', 'mock passed', 'build succeeded', atau 'UI looks correct' sebagai pengganti PASS integrasi. Satu screenshot tidak membuktikan backup/restore/cleanup berhasil. Blocker berulang tidak diatasi dengan mengubah expected result agar cocok dengan implementasi.

## 2. Struktur evidence bundle

```text
evidence/<build-id>/
  manifest.json                  # commit, app/engine/helper versions, platform, date
  requirement-results.json        # setiap ID requirement dan proof reference
  scenarios/<AC-id>/
    procedure.md                 # langkah aktual dan batas lingkungan
    expected.json
    actual.json
    logs/                        # sudah disensor
    snapshot-inventory.json
    hashes/                      # fixture source dan restored result
    screenshots/                 # bila perilaku UI relevan
  backends/<BE-id>/
    capability.json
    integration-results.json
    logs/
  soak/
  installer-upgrade-recovery/
  known-issues.md
  checksums.sha256
```

Fixture source boleh diubah/dihapus hanya pada direktori fixture yang dimiliki pengujian. NAS trial merupakan source baca saja. Endpoint cloud/SMB write-test harus memiliki namespace uji yang ditetapkan; tidak memakai root produksi. Secrets dan credential content tidak boleh masuk evidence.

Setiap test record memuat scenario ID, requirement IDs, build/commit, environment, fixture seed/manifest, actual steps, start/end, expected vs actual, status, evidence paths dan hash, serta defect ID bila gagal. Jika suatu tes menggunakan mock, sebutkan dengan jelas dan jangan beri label live integration.

## 3. Skenario core wajib

Semua berikut P0. Perubahan expected result memerlukan review PRD.

| ID | Requirement terkait | Skenario | Expected result dan bukti minimum |
|---|---|---|---|
| AC-001 | F-INS-01..04, F-UI-01..05 | Install bersih pada laptop Windows yang didukung | Installer selesai; owner/worker/data root benar; versi/binary hash terekam; UI tidak memerlukan SDK. |
| AC-002 | F-SCH-01, F-SEC-01/07 | Tutup UI, logout, lalu scheduled run | Worker tetap berjalan dan menghasilkan occurrence/attempt/summary; startup tidak bergantung RDP. |
| AC-003 | F-BKP-01/10, F-SCH-07 | Klik Run dua kali dan retry IPC | Satu operation untuk idempotency key; tidak ada duplikasi snapshot akibat command sama. |
| AC-004 | F-BKP-02..04/08 | Backup pertama fixture normal | Exit/summary/snapshot job benar; inventory dan source count/size sesuai fixture; tag immutable. |
| AC-005 | F-BKP-04, F-LOG-04 | Backup kedua setelah tambah/ubah/hapus file | Versi baru benar; versi sebelumnya tetap dapat dibrowse dan direstore; packed/logical bytes tidak tertukar. |
| AC-006 | F-JOB-07, F-BKP-04 | Folder kosong yang diizinkan dan source tiba-tiba kosong | Empty allowed berhasil dengan evidence; penurunan mencurigakan menahan mirror/cleanup dan meminta review. |
| AC-007 | F-JOB-04..06 | Source overlap repo/cache/mirror/restore; link keluar source | Konfigurasi berbahaya ditolak; link policy dijelaskan dan tidak menyebabkan rekursi atau traversal tak terbatas. |
| AC-008 | F-JOB-05/10 | USB salah volume atau UNC tidak tersedia | Tidak init repo baru pada volume salah; tidak menganggap source hilang sebagai kosong; mirror lama tetap ada. |
| AC-009 | F-BKP-05, F-RET-05 | Satu source file tidak terbaca / exit 3 | Backup PARTIAL; error item dan snapshot bila ada tercatat; tidak mempublikasikan mirror lengkap atau cleanup terkait. |
| AC-010 | F-BKP-04/06, F-LOG-04 | Exit 0 tanpa summary, JSON rusak, exit tak dikenal | Tidak ada false SUCCESS; raw evidence dan parsing error tersedia. |
| AC-011 | F-BKP-06, F-LOG-02 | Field/message JSON baru dan output sangat besar | Field baru tidak merusak parser; memory bounded; stderr tidak deadlock; log tidak hilang diam-diam. |
| AC-012 | F-SCH-03/04/07 | Sleep melewati jadwal dan dua missed occurrences | Bangun/restart hanya satu catch-up yang terikat occurrence; antrean tidak meledak. |
| AC-013 | F-SCH-02/06 | Timezone/DST/clock jump | Expected schedule dapat dijelaskan; tidak menggandakan occurrence; timestamp/offset utuh. |
| AC-014 | F-SCH-05, F-BE-05 | Network putus, credential expired, endpoint pulih | Retry bounded; setiap attempt tersimpan; tidak meminta credential UI saat unattended tanpa status yang jelas. |
| AC-015 | F-BKP-11/12 | Cancel saat backup, restore, dan prune | Hanya proses milik operation dihentikan; result/partial artifacts direkonsiliasi; tidak kill job aplikasi lain. |
| AC-016 | F-BKP-12, §21 | Matikan worker pada fase sebelum/sesudah snapshot dan saat final summary | Startup menandai interruption dan rekonsiliasi; tidak mengarang completion; queue tidak duplicate. |
| AC-017 | F-RST-01..04 | Browse versi lalu restore file/folder ke target baru | Snapshot ID dan pilihan file tepat; hanya folder baru dipakai; hasil fixture sesuai hash. |
| AC-018 | F-RST-03/05 | Target source, root volume, repo, reparse escape, malicious snapshot path | Ditolak sebelum menulis di luar target sah; tidak ada overwrite sumber. |
| AC-019 | F-RST-06/07 | Disk penuh atau cancel di tengah restore | Output diberi label incomplete; tidak dipasarkan verified; user dapat meninjau sisa hasil. |
| AC-020 | F-MIR-01..05/10 | Mirror pertama dan generation berikut setelah file source berubah | Latest hanya generation complete; path alias sesuai sumber; capacity plan mencakup peak staging. |
| AC-021 | F-MIR-03..08, F-RES-03/04 | Mirror gagal/ruang kurang/crash saat publikasi | Last committed generation dapat dipulihkan; tidak menghapus mirror lama atau snapshot sukses; aggregate PARTIAL bila required. |
| AC-022 | F-MIR-07, F-SEC-08 | Folder mirror palsu/marker salah/reparse ancestor | Tidak menghapus direktori di luar ownership; error menyebut lokasi yang perlu ditinjau. |
| AC-023 | F-RET-01..05 | Preview dan commit policy pada fixture multi-job, termasuk unmanaged snapshots | ID yang dihapus hanya scope job yang disetujui; snapshot terakhir dan unmanaged tetap ada; plan/result terekam. |
| AC-024 | F-RET-04/05 | Policy berubah, jam masa depan, source meragukan, deletion besar | Cleanup ditahan dengan alasan dan daftar target; tidak menyamakan retain count dengan keep-within. |
| AC-025 | F-MIR-09, F-RET-06 | Job A mirror gagal tetapi backup sukses; job B sukses | Status fase jelas; cleanup dinilai per scope dan proteksi reference; tidak menahan seluruh repo tanpa sebab. |
| AC-026 | F-RET-07..09 | Forget sukses, prune tertunda, check struktur/subset/full | Snapshot vs physical space dibedakan; check scope/date/exit jelas; tidak menyebut full content pass dari struktur saja. |
| AC-027 | F-RET-08/10/11 | Append-only, unknown/external lock, maintenance error | Tindakan yang tidak didukung diblokir; tidak force unlock, repair, atau format migration otomatis. |
| AC-028 | F-LOG-01..08 | Audit satu job lengkap dan satu incomplete | IDs/fase/exit/metrics/raw/item logs/checksum ada; footer terminal benar; unknown tidak menjadi nol; rotation tidak menyentuh active logs. |
| AC-029 | F-LOG-09..12, F-JOB-08 | Laporan setelah 15->20->19 job scope dan beberapa retry/manual run | Expected counts mengikuti revision efektif; semua attempts dapat ditelusuri; manual tidak menutup missed scheduled run. |
| AC-030 | F-HLT-01..05 | Snapshot berumur 23h59, 24h01, no snapshot, dan backup berjalan | Target RPO tidak diberi grace tersembunyi; stale tetap terlihat; RTO memerlukan evidence terpisah. |
| AC-031 | F-SEC-01..04/07/11 | User SID lain mencoba pipe, command payload buatan, atau target lokal di luar hak owner | Akses ditolak; tidak ada command escalation atau service privilege bypass; validasi worker tidak bergantung pada UI. |
| AC-032 | F-SEC-04..06/09 | Secret pada env/URI/error/filename dan export diagnostics | Tidak bocor ke logs/config publik/screenshots/CLI; server trust gagal tetap gagal; redaction scope dicatat. |
| AC-033 | F-SEC-03/05/10 | Service restart, temp credential tertinggal, vault pada mesin lain | Recovery cleanup terbatas app-owned; blob nonportable tidak dianggap secret valid; import meminta key yang benar. |
| AC-034 | F-INS-04..07, F-RST-08 | Upgrade schema dan uninstall default | Repo/mirror/history tetap ada; metadata backup konsisten; downgrade tidak merusak schema; uninstall tidak menghapus backup. |
| AC-035 | F-INS-06/07, F-SEC-09 | Install baru tanpa metadata lama lalu recovery | Key/recovery kit valid membuka repo dan restore fixture sesuai hash; history yang tidak ada ditandai unavailable. |
| AC-036 | F-RES-01..08, NFR-01..04 | 100k operations/items, long log, remote UI query, memory pressure | Pagination dan streaming terbukti; Overview tidak full-scan NAS; resource targets diukur, bukan diasumsikan. |
| AC-037 | F-UI-02/03 | DPI, resize, keyboard, Unicode, path panjang sesuai OS, theme | Kontrol tetap dapat dipakai; path/error dapat disalin; keterbatasan OS dilaporkan tanpa silent skip. |
| AC-038 | NFR-06..08 | Soak >=7 hari, >=7 scheduled cycles, >=2 reboot | Tidak ada P0/P1; seluruh occurrence terjelaskan; log, counts, hash restore dan resource records tersedia. |
| AC-039 | §5.1/5.3, §25 | LAB isolation dan deployment rehearsal | Default tidak menyentuh VM104/NAS/repo lama; config portable tanpa hard-coded IP/E:/secret. |
| AC-040 | F-BE-01..06, F-INS-02/08 | Paket offline/dependencies dan seluruh backend wizard | Binary/helper pinning dapat diperiksa; signing jujur; tidak ada download/install global tanpa scope yang jelas. |
| AC-041 | F-VIS-01..08, F-UI-02/03, F-ANA-11 | Baseline visual Ringkasan, Detail Job, Aktivitas dan Analitik, tipografi/ikon, lalu perbandingan implementasi | Referensi resmi dan interpretasi tercatat; font/icon contact sheet berlisensi; persetujuan baseline nyata; tiga grafik Analitik ringkas; hasil pada DPI/error/focus sesuai baseline dan tidak menghilangkan detail teknis. |
| AC-042 | F-ANA-01..04/08..12 | Analytics fixture scheduled/manual/retry/missed, scope efektif, mirror failure dan missing evidence | Satu hasil per occurrence; manual tidak menutup missed; backup sukses/mirror gagal terpisah; pending/cancelled/interrupted/unknown terlihat; chart, drill-down dan report dapat dihitung ulang. |
| AC-043 | F-ANA-05/06/08..10 | Ukuran repo bersama dua job, baseline hilang, metode berubah, gap, dan penurunan setelah prune | Tidak double count, tidak memakai source logical size sebagai footprint, delta negatif benar, unknown tetap unknown; tidak ada remote full scan ketika membuka halaman. |
| AC-044 | F-ANA-02/07..12 | Durasi valid/gagal/cancelled/missing, antrean panjang, fase vs pipeline dan filter waktu | Mean/count/exclusions sesuai fixture; queue tidak masuk default fase backup; filter/timezone/cutoff sama memberi angka sama di UI dan report; state visual mengikuti baseline. |

## 4. Matriks backend: tidak cukup dengan mock

Untuk BE-01 sampai BE-10, skenario minimal berikut wajib bila capability terkait tersedia:

1. Validasi form dan redaction field sensitif.
2. Inisialisasi repository kosong di namespace uji atau attach repository yang memang disiapkan.
3. Backup pertama, backup perubahan, browse dua versi, restore subset ke folder baru, hash fixture cocok.
4. Auth salah, permission terbatas, endpoint tidak terjangkau, transient interruption, dan pemulihan retry.
5. Preview forget dan penghapusan terbatas snapshot uji, prune, serta check pada namespace uji yang mengizinkannya.
6. Unattended readiness pada identitas worker: tidak hanya sukses dari sesi developer.
7. Credential tidak bocor; parameter endpoint/region/prefix/known-host/TLS sesuai jenis backend.
8. App restart/reinstall dengan credential recovery yang benar dapat kembali mengakses repository.

Capability read-only/append-only dapat membuat mutasi tertentu NOT_APPLICABLE pada varian tersebut, tetapi backend writable harus tetap mempunyai bukti cleanup. Replikasi semua kombinasi provider bukan janji v1; daftar variasi yang diuji dicatat. Untuk rclone, provider tambahan di luar remote uji diberi label belum diverifikasi.

**Tidak tersedia akun Azure/B2/GCS/Swift bukan PASS.** Agent boleh menyelesaikan adaptor dan UI, mencatat dependency, lalu menunggu validasi eksternal. Label v1 Stable penuh ditahan selama mandatory backend belum mempunyai bukti yang disepakati.

## 5. Release gate yang dinilai auditor

### Gate produk

- PRD baseline dan ADR yang relevan sudah disetujui.
- Semua requirement P0 dipetakan ke test/evidence; tidak ada ID yang dihilangkan.
- Scope all-backend dan restore-new-folder sesuai keputusan pengguna.
- Tidak ada source/repo/credential internal yang ditanam dalam binary.

### Gate correctness

- Unit dan integration checks yang memang diperlukan fitur dikerjakan agent pelaksana setelah implementasi diotorisasi.
- Skenario destructive memakai fixture/namespace terisolasi, dengan before/after inventory dan hash.
- Snapshot, mirror, retention, check dan restore dinilai terpisah.
- Tidak ada known data-loss, cross-job deletion, false-success, secret leak, atau uncontrolled process termination.

### Gate operasional

- Installer, service startup/logout, upgrade, uninstall preserve, recovery kit dan fresh attach terbukti.
- Soak memenuhi baseline yang disetujui.
- Seluruh backend wajib mempunyai status dan bukti yang dapat diperiksa; tidak memakai istilah 'supported' tanpa tingkat verifikasi.
- Changelog, known issues, runtime/OS compatibility, dependency versions, dan rollback jelas.

### Gate produksi VM104

- Bukan bagian otomatis dari G1–G6.
- Inventaris OS, ruang, repo lama, scheduler lama, credential ownership, sumber terpilih dan path baru tersedia.
- Rencana tidak menghapus backup lama untuk memberi ruang tanpa persetujuan terpisah.
- User meninjau fresh repository path, policy, initial backup window, resource impact, restore validation dan rollback.
- 'Stabil di laptop' tidak dinyatakan sebagai bukti seluruh data NAS dapat direstore dalam 24 jam.

## 6. Bentuk audit agent percakapan ini

Auditor menilai source/architecture, traceability, hasil uji, paket installer, serta bukti perilaku. Auditor membedakan review statis, hasil yang dijalankan pelaksana, hasil yang direproduksi auditor, dan yang belum diverifikasi.

Hasil audit minimal:

- Findings dengan severity P0/P1/P2 dan requirement ID.
- Bukti lokasi source, reproduksi, dampak, expected vs actual.
- Status fix dan rerun terkait; tidak menutup finding hanya dari deskripsi agent.
- Keputusan `PASS_FOR_NEXT_GATE`, `NEEDS_FIX`, atau `BLOCKED_BY_EVIDENCE` dengan daftar konkret.
- Tidak menyatakan produk aman sepenuhnya, sertifikasi enterprise, atau production-ready hanya karena build berhasil.

Audit tidak otomatis mengotorisasi perubahan NAS/VM104, pembelian layanan, atau deployment. Saat reproduksi memerlukan tindakan baru, scope konkret disepakati pada tahap tersebut.
