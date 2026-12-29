# Arsitektur dan kontrak implementasi — draft 0.4

Dokumen ini mendampingi `PRD.md`. Stack dan detail yang diberi label usulan perlu dibekukan melalui ADR sebelum implementasi. Tidak ada aplikasi yang diimplementasikan dalam paket ini.

## 1. Komponen usulan

```mermaid
flowchart TD
    UI[WPF desktop UI / owner Windows] --> IPC[IPC lokal terautentikasi]
    IPC --> W[Worker Windows Service]
    W --> Q[Queue dan scheduler persisten]
    Q --> O[Operation state machine]
    O --> E[Adapter Restic resmi]
    E --> S[Source lokal atau SMB]
    E --> R[Repository backend]
    O --> M[Mirror generation manager]
    O --> L[Event store / raw logs / reports]
    W --> V[Credential vault]
    W --> D[SQLite metadata]
```

**Bahasa/framework disepakati:** C# + WPF. **Detail stack usulan:** pola MVVM, .NET 10 LTS yang patch-nya dipin, worker berbasis .NET Generic Host sebagai Windows Service, SQLite untuk metadata, dan named pipe untuk IPC lokal.

Satu worker memegang otoritas mutasi metadata/konfigurasi. UI meminta operasi dan membaca projection melalui IPC; tidak menulis langsung vault, repository, atau tabel status. WPF dipakai sebagai UI native; tidak membungkus web UI Backrest dalam jendela desktop.

## 2. Batas modul

| Modul | Tanggung jawab | Tidak boleh |
|---|---|---|
| Desktop | View, input validation, display state, dialogs, aksesibilitas | Menjalankan shell/Restic sendiri atau menentukan hasil sukses sendiri |
| Application/Domain | Use case, rules job/repo/schedule/retention, state machine | Mengandung alamat NAS atau daftar share internal sebagai konstanta |
| Worker | Lifecycle background, identity, IPC authorization, orchestration | Memerlukan UI/RDP agar jadwal berjalan |
| Engine adapter | Argument builder, version negotiation, JSON parsing, exit classification | Mengedit format repository, interpolasi shell, atau menyembunyikan output fatal |
| Backend adapters | Field schema, credential mapping, capabilities, connectivity validation | Menjanjikan quota/auth mode yang tidak tersedia |
| Source session | Access preflight, removable identity, SMB session lifecycle | Disconnect sesi milik user/aplikasi lain |
| Metadata store | Transactions, migrations, queue, occurrence/attempt history | Menyimpan secret plaintext |
| Vault | Protect/unprotect, references, temporary material cleanup, recovery export | Mengembalikan secret kepada UI untuk ditampilkan/log |
| Mirror manager | Staging, validation, publication journal, old-generation GC | Menghapus source atau direktori tanpa ownership marker |
| Reporting | Per-run summary, weekly aggregation, manifest/redaction | Menghitung ulang masa lalu menggunakan job scope sekarang |
| Analytics | Projection hasil backup/ukuran/durasi; query/filter dan formula version bersama Reports | Query NAS/cloud penuh saat UI refresh atau mengarang data kosong |

Struktur source folder diserahkan pada agent, tetapi boundary dan dependency satu arah wajib. Tidak perlu microservices atau server HTTP.

## 3. Protokol IPC

- Hanya klien lokal milik owner SID atau identitas administrasi yang secara eksplisit diizinkan. ACL pipe ditentukan, bukan memakai default yang terlalu luas.
- Request envelope: `protocol_version`, `request_id`, `client_instance_id`, `command`, `payload`. Identitas user diambil dari Windows transport token, tidak dipercaya dari payload.
- Response envelope: `request_id`, `accepted`, `operation_id` bila async, `error_code`, `message`, `details` yang sudah disensor.
- Subscription event memakai sequence ID. Sesudah reconnect, UI meminta state terkini dan melanjutkan event dari sequence yang tersedia; jangan menganggap semua event stream selalu diterima.
- Idempotency key mencegah klik ganda/retry IPC meluncurkan job yang sama dua kali. Validasi ulang worker wajib walaupun UI sudah memvalidasi.
- Ukuran pesan, panjang string, rate, timeout dan jumlah subscription dibatasi. Payload log besar dipaginasi/stream.
- Tidak menyediakan command `RunShell`, arbitrary executable, eval, atau arbitrary raw Restic command.
- Hak SYSTEM pada worker bukan izin otomatis bagi semua path yang diminta owner. Terapkan approved roots dan pemeriksaan akses token owner untuk source/target lokal; perubahan yang memperluas boundary privilege memerlukan tindakan elevasi yang eksplisit. Tolak target OS/binary dan parent yang owner tidak berhak tulis.

Contoh typed commands yang diperlukan: `GetOverview`, `GetAnalytics`, `ListJobs`, `ValidateJob`, `SaveJob`, `QueueBackup`, `CancelOperation`, `ListSnapshots`, `ListSnapshotDirectory`, `CreateRestorePlan`, `CommitRestorePlan`, `PreviewCleanup`, `CommitCleanup`, `QueueCheck`, `ExportReport`, `GetDiagnostics`.

GetAnalytics memakai interval/filter/as-of/formula version eksplisit serta projection/cache lokal. Reporting menggunakan aggregator yang sama. Repository size observations dan duration evidence memiliki method/quantity/source fields; cache invalidation mengikuti perubahan terminal operations atau hasil reconciliation. Definisi ada pada ANALYTICS_SPEC.md.

## 4. Metadata dan crash consistency

SQLite menggunakan transaksi untuk accepted request, enqueue operation, occurrence uniqueness, dan revision binding. File summary dibuat melalui temporary file + replace pada filesystem yang mendukung. File raw/event ditulis append dengan flush policy yang didokumentasikan.

Setiap mutasi penting menyimpan intent/journal lebih dahulu: inisialisasi repo, cleanup snapshot, publikasi mirror, upgrade schema. Startup melakukan reconciliation terhadap intent belum selesai, child process milik instalasi, snapshot inventory dan marker generation.

`SUCCESS` tidak dapat disimpulkan dari process exit saja. State terminal mencatat validasi snapshot/summary dan paths evidence. Bila terminal DB dan file summary tidak sinkron setelah crash, reconciliation memperbaiki projection dari bukti yang bisa diverifikasi dan mencatat tindakan; tidak mengarang fase selesai.

Schema migration mempunyai nomor versi dan backup metadata sebelum upgrade. Downgrade tidak dibenarkan menulis ke schema yang lebih baru. Backup SQLite memakai mekanisme konsisten, bukan menyalin hanya file DB sambil mengabaikan journal/WAL aktif.

## 5. Konfigurasi job — field minimum

```json
{
  "schema_version": 1,
  "job_id": "immutable-id",
  "display_name": "Example Documents",
  "repository_ref": "repo-id",
  "source_roots": [{"id":"root-id","kind":"local","path":"C:\\BackupLab\\Source","alias":"Documents","credential_ref":null}],
  "excludes": [],
  "allow_empty": false,
  "schedule": {"kind":"daily","local_time":"20:30:00","timezone_id":"configured-timezone","catch_up":"once"},
  "retention": {"enabled":true,"kind":"keep_within","duration":"30d","ownership":"this_job"},
  "mirror": {"enabled":false,"required":false,"root":null,"mode":"generation_staging"},
  "rpo_target_seconds": 86400,
  "enabled": false,
  "scope_revision_id": "revision-id"
}
```

Ini contoh kontrak domain, bukan default untuk semua pengguna. Parser menyimpan field sensitif sebagai reference dan menolak schema yang tidak didukung. Timezone tidak disimpulkan selamanya dari offset +07:00; simpan zone ID yang dipilih.

## 6. Adapter engine

1. Engine dan helper dipin ke versi dan digest dari sumber resmi. Wrapper memeriksa binary identity serta kemampuan JSON yang diperlukan.
2. `ProcessStartInfo.ArgumentList` atau mekanisme setara menjaga batas argumen. Tidak membuat satu string shell dari path/user text.
3. Child environment dibangun terkendali. Jangan mewarisi `RESTIC_*`, cloud secret, SSH/rclone setting pengguna secara tidak sengaja yang dapat mengubah repository/credential/command.
4. Secret disuplai melalui mekanisme engine/provider yang dipilih ADR, dengan exposure transient minimum dan ACL yang benar. Local administrator tetap dapat mengamati proses; jangan mengklaim secret kebal dari admin mesin.
   Recovery kit memakai format berversi dengan authenticated encryption dan KDF standar melalui library yang ditinjau, bukan algoritme kriptografi buatan agent. Tamper/wrong-password harus ditolak sebelum menerapkan config; format dan key handling masuk ADR-003.
5. Stdout/stderr dikuras bersamaan agar child tidak deadlock. Parser bounded, streaming, tahan potongan UTF-8/JSON dan output besar.
6. Simpan raw evidence setelah redaction. Pesan plain text yang bercampur JSON menjadi diagnostic; status harus tetap berdasarkan bukti yang tepat.
7. Process ownership menggunakan PID + start time + operation identity/job object; jangan hanya berdasarkan nama atau PID yang mungkin dipakai ulang.
8. Windows graceful cancellation harus dibuktikan melalui platform adapter. Forced termination hanya fallback untuk process tree yang dibuktikan milik operation; status dan lock reconciliation sesudahnya wajib.
9. Tidak menjalankan repository format migration atau engine update otomatis sebagai bagian membuka UI.

Backend credential fields dan helper requirements harus ditulis di matriks versi. Metode SFTP/agent/OAuth yang memerlukan user session tidak boleh diberi label unattended-ready sebelum terbukti bekerja pada identitas worker.

## 7. Namespace dan ownership

Tag usulan: `app:<product-id>`, `instance:<installation-id>`, `job:<job-id>`. Agent memvalidasi panjang/format terhadap engine dan mencatat tag final dalam ADR. Existing tags tidak dihapus saat attach/retag.

Satu repository dapat memiliki managed dan unmanaged snapshot. Cleanup otomatis hanya menyentuh ID dalam scope policy yang dimiliki aplikasi. Repo-level lock tidak membuktikan tidak ada writer eksternal di masa berikutnya; worker memeriksa lock aktual dan menolak force unlock.

Marker mirror memuat product/instance/job/repo/generation/snapshot ID. Reparse paths divalidasi sebelum traversal atau delete. Root restore/mirror tidak pernah disamakan dengan root repository atau source.

## 8. Generation mirror

Usulan layout:

```text
<mirror-root>/<job-id>/
  ownership.json
  generations/<generation-id>/<source-alias>/...
  publication.json
  Latest/   # tampilan generation committed; implementasi publikasi melalui ADR
```

Generation baru dibangun terpisah menggunakan snapshot ID tetap. Validasi completion dilakukan sebelum publication. Jika crash terjadi di tengah publication, journal menentukan generation committed terakhir dan startup memperbaiki tampilan Latest; operasi yang belum committed tetap gagal/interrupted.

Agent harus memilih algoritme publication pada NTFS yang benar-benar teruji. Jangan menulis klaim 'atomic' untuk dua rename tanpa transaksi. Reader tidak boleh melihat campuran isi generation lama dan baru sebagai satu hasil sukses. Gap singkat saat publication harus ditangani dan diuji bila algoritme tidak menjamin penggantian satu langkah.

Peak disk = generation lama yang masih dipakai + staging baru + temp/cache + reserve. Besarnya ditampilkan dalam plan. Optimasi generation melalui diff/hardlink bukan shortcut P0.

## 9. Scheduler dan cleanup

Queue mempersistkan occurrence dan attempt. Secara default satu pipeline mutasi berjalan; metadata reads juga dibatasi agar tidak menyerbu remote backend. Sleep/reboot catch-up dihitung dari occurrence identity; retry tidak mengubah expected schedule.

Snapshot cleanup memakai preview ID, ownership filter, policy revision dan commit validation. Untuk scheduled policy yang sudah diterima, plan dicatat per execution. Ambang exception melindungi first run/policy change/suspicious deletion. Besaran ambang disetujui sebelum jalur destruktif dibuat.

Mirror error tidak membuat seluruh repo tidak pernah dibersihkan. Sebaliknya, backup partial, repo health error, reference snapshot yang masih diperlukan, dan inventory ambigu dapat menahan cleanup terkait dengan alasan spesifik. Prune hanya menghapus data yang tidak lagi direferensikan sesuai Restic; tidak ada implementasi penghapusan pack sendiri.

## 10. Directory dan packaging

Direktori binary berada di lokasi instalasi, data root dipilih saat setup. Layout usulan:

```text
<data-root>/
  metadata/    # DB, configuration revisions, journals
  vault/       # ACL ketat, encrypted
  logs/YYYY-MM/<operation-id>/
  reports/weekly/
  cache/       # bounded per repo/engine
  temp/<operation-id>/
  diagnostics/ # sanitized exports only
```

Repository, mirrors, dan restore roots dipilih terpisah. Mereka tidak menjadi subdirektori source yang dibackup. Labs tidak menggunakan direktori produksi lama.

Installer mendokumentasikan service name, owner SID, permissions, dependency versions, files, registry/settings yang ditambah, dan prosedur uninstall preserve. Engine/rclone/OpenSSH sebagai helper memakai sumber dan checksum yang dapat diverifikasi; installer tidak mengaktifkan server SSH atau mengubah konfigurasi NAS.

## 11. Platform dan dukungan

Pada tanggal dokumen, Microsoft mencatat .NET 10 LTS aktif hingga 14 November 2028; .NET 8/9 sudah melewati tanggal dukungan yang dicantumkan. Pilihan .NET 10 tetap harus mempertimbangkan OS yang didukung. Windows 10 Pro 22H2 historis pada VM104 tidak boleh dianggap vendor-supported hanya karena binary dapat berjalan.

- G0/G1 dapat ditargetkan pada laptop Windows 11 yang didukung.
- Sebelum G7, verifikasi OS VM104 terkini dan matriks runtime. Penggantian OS atau exception dukungan adalah keputusan pengguna; tidak otomatis diotorisasi oleh PRD.
- Self-contained packaging tidak memperpanjang lifecycle OS atau runtime; pembaruan patch tetap perlu dirawat.

Sumber: [support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core), [Windows compatibility](https://learn.microsoft.com/en-us/dotnet/core/install/windows).

## 12. ADR wajib sebelum coding bagian terkait

ADR-001: stack/runtime/OS dan compatibility matrix.

ADR-002: worker identity, owner authorization, local IPC dan ACL.

ADR-003: vault, per-provider secret consumption, recovery kit, migration antar mesin.

ADR-004: installer, dependency pinning, update dan rollback.

ADR-005: mirror publication, peak capacity dan crash recovery.

ADR-006: cleanup scoping, approval thresholds dan snapshot reference protection.

ADR-007: occurrence uniqueness, retry/catch-up, cancellation dan shutdown.

ADR-008: backend field/capability matrix, proof plan, credential dependencies dan support promises.

ADR-009: data schema, file/DB durability, schema migration dan evidence retention.

Setiap ADR mencatat alternatif, alasan, risiko, requirement terkait, skenario bukti dan status persetujuan. Hasil yang berbeda dari baseline PRD harus melalui change log.
