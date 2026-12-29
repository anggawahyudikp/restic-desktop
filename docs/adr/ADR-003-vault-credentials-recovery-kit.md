# ADR-003: Credential Vault, Proteksi Secret Provider, dan Format Recovery Kit

- **Status:** ACCEPTED / FROZEN (Disetujui Pengguna Gate G0)
- **Tanggal:** 2026-11-13
- **Pemilik Keputusan:** Pengguna / Product Owner
- **Kategori:** Kriptografi & Keamanan Data
- **Requirement Terkait:** F-SEC-03, F-SEC-04, F-SEC-05, F-SEC-09, F-SEC-10, F-INS-06, F-INS-07, AC-032, AC-033, AC-035

---

## 1. Konteks & Masalah
Restic Desktop memerlukan pengelolaan berbagai jenis kredensial sensitif:
- Passphrase repository Restic.
- Kredensial cloud backend: AWS S3 Access Key & Secret Key, Backblaze B2 Application Key, Azure Storage Account Key / SAS Token, Google Cloud Service Account JSON, OpenStack Swift Credentials.
- Kredensial jaringan: Password share SMB/UNC, private key / passphrase SFTP.

Prinsip keamanan PRD mewajibkan:
1. Tidak ada secret dalam plaintext pada database, file konfigurasi, log, error trace, atau antarmuka UI.
2. Tidak ada secret yang dilewatkan sebagai argumen baris perintah (`command-line arguments`) karena dapat terbaca oleh proses lain melalui *Process Explorer* / `Get-Process`.
3. Secret tersimpan dengan proteksi Windows bawaan yang aman bagi Worker.
4. Migrasi antar-mesin (dari laptop LAB ke server VM104) tidak boleh mengasumsikan blob enkripsi lokal dapat dipindahkan langsung begitu saja.
5. Bila komputer/metadata lokal rusak, pengguna harus tetap dapat memulihkan repository menggunakan **Recovery Kit** berenkripsi standar.

## 2. Keputusan yang Diusulkan
1. **Penyimpanan Vault Lokal (Mesin):**
   - Menggunakan **Windows DPAPI** (`ProtectedData.Protect` dengan *entropy* spesifik aplikasi).
   - Berkas database vault disimpan di folder `<DataRoot>\vault\vault.dat` dengan ACL direktori ketat: hanya dapat dibaca/ditulis oleh `SYSTEM` dan akun `Administrators`.
   - Di dalam database metadata SQLite umum, kredensial hanya direferensikan melalui UUID (`credential_ref`), bukan nilainya.
2. **Konsumsi Secret oleh Adapter Engine:**
   - **Passphrase Restic:** Disuplai melalui variabel lingkungan terkontrol (`RESTIC_PASSWORD` pada environment child process) atau via pipe descriptor (`--password-command` internal helper), **bukan** via flag baris perintah `--password-file` publik atau argument mentah.
   - **Kredensial Cloud (AWS/B2/Azure/Swift):** Diinjeksikan ke dalam blok environment variabel child process (`ProcessStartInfo.Environment`) yang diisolasi. Variabel lingkungan tidak diwariskan dari environment pengguna induk secara liar.
   - **Credential File Sementara (misal: JSON Key GCS):**
     - Ditulis ke direktori sementara per-operasi `<DataRoot>\temp\<operation-id>\cred.json`.
     - Diberi hak akses Windows ACL hanya untuk Worker.
     - Dihapus segera (*secure wipe / overwrite + delete*) begitu proses engine selesai.
     - Worker melakukan pembersihan (*reconciliation*) terhadap sisa file di direktori `temp` setiap kali startup.
3. **Format & Standar Recovery Kit:**
   - Format file cadangan kredensial terenkripsi portabel: `*.restic-recovery`.
   - Menggunakan algoritme kriptografi berstandar industri yang sudah diaudit (melalui .NET `System.Security.Cryptography` standar, **tanpa algoritme kriptografi buatan sendiri**):
     - **Key Derivation Function (KDF):** `PBKDF2` (HMAC-SHA256, minimal 600.000 iterasi) atau `Argon2id` menggunakan salt acak 16-byte kriptografis.
     - **Enkripsi Terotentikasi (AEAD):** `AES-256-GCM` dengan nonce 12-byte dan auth tag 16-byte.
   - File berformat JSON terenkripsi memuat: metadata versi kit, daftar konfigurasi repository, URI backend yang tervalidasi, passphrase repository, dan kredensial akses backend.
   - Password Recovery Kit dibuat secara eksplisit oleh pengguna saat pembuatan kit. Upaya impor dengan password salah ditolak oleh otentikasi tag sebelum data diproses.
4. **Portabilitas & Migrasi Mesin:**
   - File vault DPAPI lokal dinyatakan secara sadar **tidak portabel** antar-komputer.
   - Pemindahan instalasi dari laptop ke server target VM104 dilakukan secara resmi melalui:
     - Memasukkan ulang kredensial via UI wizard, ATAU
     - Mengimpor file `Recovery Kit` dengan memasukkan passphrase pembuka kit.

## 3. Alternatif yang Dipertimbangkan
- **Menyimpan Plaintext di SQLite:**
  - *Alasan Ditolak:* Pelanggaran fatal terhadap F-SEC-03 dan F-SEC-04.
- **Enkripsi Kustom berbasis Kunci Statis di Source Code:**
  - *Alasan Ditolak:* Kunci statis (*hard-coded key*) mudah diekstraksi melalui dekompilasi .NET IL, melanggar batas keamanan dasar.
- **Mengandalkan Password Manager Eksternal (Keepass/Bitwarden) untuk v1:**
  - *Alasan Ditolak:* Menambah dependensi pihak ketiga yang menghalangi eksekusi background worker tanpa login interaktif.

## 4. Konsekuensi & Risiko
- **Positif:**
  - Kredensial terlindungi di tingkat OS menggunakan DPAPI dan ACL file.
  - Tidak ada kebocoran rahasia melalui command line logging, audit log, atau crash dump.
  - Bencana kerusakan sistem dapat dipulihkan secara independen melalui Recovery Kit.
- **Risiko & Mitigasi:**
  - *Risiko:* Pengguna lupa passphrase Recovery Kit.
    - *Mitigasi:* UI memberikan peringatan jelas dan mewajibkan pengguna mengonfirmasi pencatatan passphrase cadangan saat ekspor dilakukan.

## 5. Bukti & Kriteria Verifikasi
- Pengujian AC-032: Secret tidak muncul pada baris perintah Task Manager / Process Explorer, tidak tertulis di `events.jsonl`, dan tidak ada di file export diagnostik.
- Pengujian AC-033: Pembersihan file kredensial temporer saat proses selesai dan saat service restart.
- Pengujian AC-035: Simulasi laptop rusak, install ulang aplikasi pada direktori bersih, impor file Recovery Kit dengan passphrase, repository berhasil dibuka dan file berhasil dipulihkan sesuai hash.
