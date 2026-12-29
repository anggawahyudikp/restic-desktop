# ADR-008: Matriks Kemampuan 10 Backend Wajib dan Rencana Bukti Integrasi

- **Status:** ACCEPTED / FROZEN (Disetujui Pengguna Gate G0)
- **Tanggal:** 2026-11-13
- **Pemilik Keputusan:** Pengguna / Product Owner
- **Kategori:** Integrasi Backend & Pengujian
- **Requirement Terkait:** DEC-06, BE-01 s/d BE-10, F-BE-01 s/d F-BE-06, AC-040, Â§4 ACCEPTANCE_AND_AUDIT.md

---

## 1. Konteks & Masalah
Sesuai kesepakatan pengguna pada **DEC-06**, seluruh backend resmi Restic wajib tersedia melalui UI pada rilis stabil pertama (v1 Stable). Fitur backend tidak boleh dihilangkan, ditunda diam-diam (*deferred*), atau sekadar ditandai sukses hanya dengan *mock test*.

Setiap backend memiliki model autentikasi, kapabilitas (apakah mendukung *append-only*, apakah kuota dapat dibaca, apakah membutuhkan helper eksternal), serta pola konektivitas yang berbeda. Diperlukan matriks kemampuan terstandar dan rencana pengujian nyata yang terisolasi tanpa membebani biaya atau risiko keamanan.

## 2. Keputusan yang Diusulkan
1. **Daftar & Matriks 10 Backend Resmi Wajib:**

| ID | Backend / Transpor | Tipe Kredensial | Helper Tambahan | Karakteristik Khusus |
|---|---|---|---|---|
| **BE-01** | Folder Lokal / USB | Path direktori / Volume Identity | Tidak ada | Mendukung deteksi lepas-pasang volume USB. |
| **BE-02** | SMB / UNC Path | Domain, Username, Password SMB | Tidak ada | Sesi worker independen tanpa RDP drive mapping. |
| **BE-03** | SFTP | Host, Port, User, Private Key / Pass | OpenSSH / Bawaan | Wajib *known-hosts verification*; tolak MITM. |
| **BE-04** | REST Server | URL HTTPS, User, Password | Tidak ada | Mendukung flag `--append-only` (prune diblokir). |
| **BE-05** | S3 & S3-Compatible | Endpoint, Region, Bucket, Key ID & Secret | Tidak ada | Uji MinIO lokal + AWS S3 / Cloudflare R2 trial. |
| **BE-06** | Backblaze B2 Native | Bucket Name, Key ID, Application Key | Tidak ada | Native REST client bawaan Restic. |
| **BE-07** | Azure Blob Storage | Account Name, Account Key / SAS Token | Tidak ada | Native Azure Blob REST SDK bawaan Restic. |
| **BE-08** | Google Cloud Storage | Bucket Name, Service Account JSON File | Tidak ada | Credential file temporer terproteksi ACL. |
| **BE-09** | OpenStack Swift | Auth URL, Username, API Key, Container | Tidak ada | Autentikasi Keystone / v1-v3. |
| **BE-10** | rclone Transport | Nama remote rclone yang terdaftar | Binary rclone resmi | Transport `rclone:<remote>:<path>`. |

2. **Standar Wizard & Validasi UI (F-BE-01 s/d F-BE-06):**
   - Setiap backend memiliki form konfigurasi khusus dengan validasi format field (misal: validasi nama bucket S3/B2, validasi sintaks UNC `\\server\share`).
   - Tombol **Test Connection** menjalankan pemeriksaan aman:
     - Membaca metadata atau mencoba listing namespace uji.
     - Menyatakan secara transparan: identitas repo, kapabilitas terdeteksi (*Writable, Append-Only, Quota Unknown*), dan kesiapan unattended worker.
     - Tidak melakukan penulisan atau penghapusan data produksi milik pengguna.
3. **Rencana Bukti Integrasi Nyata (Proof Plan):**
   - **Tingkat 1 (Local LAB):** BE-01 (NTFS/USB) dan BE-02 (SMB share lokal) diuji langsung di laptop.
   - **Tingkat 2 (Container / Server Terkontrol):** BE-03 (SFTP server lokal/container), BE-04 (Restic REST server append-only), dan BE-05 (MinIO S3-compatible).
   - **Tingkat 3 (Cloud Live Trials):** BE-05 (AWS S3), BE-06 (Backblaze B2), BE-07 (Azure Blob), BE-08 (GCS), BE-09 (Swift), dan BE-10 (rclone):
     - Menggunakan akun trial / free-tier dengan namespace/bucket uji khusus (misal: `restic-desktop-test-<uuid>`).
     - Pengujian write/read/restore berukuran mikro (< 5 MB) untuk menjaga efisiensi biaya.
4. **Aturan Evaluasi Gate Auditor:**
   - Ketiadaan akun live untuk backend cloud tertentu diberi status **`PENDING_EXTERNAL_VALIDATION`**, bukan `PASS` dan bukan `NOT_APPLICABLE`.
   - Kode adapter dan UI wizard tetap diselesaikan secara lengkap pada Gate G3, sementara status rilis v1 Stable final (Gate G6) menunggu pemenuhan bukti live seluruh backend yang disepakati.

## 3. Alternatif yang Dipertimbangkan
- **Menyederhanakan Scope v1 Menjadi Hanya Local + S3:**
  - *Alasan Ditolak:* Bertentangan keras dengan DEC-06 yang telah ditetapkan oleh pengguna.
- **Menggunakan Mock HTTP untuk Seluruh Backend Cloud:**
  - *Alasan Ditolak:* Mock tidak membuktikan otentikasi nyata, penanganan perbedaan header API cloud, atau latensi jaringan aktual.

## 4. Konsekuensi & Risiko
- **Positif:**
  - Restic Desktop menjadi solusi backup yang sangat serbaguna dan komprehensif bagi beragam infrastruktur pengguna.
- **Risiko & Mitigasi:**
  - *Risiko:* Memerlukan penyiapan kredensial akun uji untuk 6 penyedia cloud.
    - *Mitigasi:* Dokumentasikan template izin minimal (*least privilege IAM policy*) per penyedia cloud agar penyiapan akun uji dapat dilakukan dengan cepat dan aman.

## 5. Bukti & Kriteria Verifikasi
- Pengujian AC-040: Form wizard seluruh 10 backend terverifikasi memiliki masking rahasia dan pencegahan kebocoran credential pada URI preview.
- Pengujian Â§4 ACCEPTANCE_AND_AUDIT.md: Setiap backend memiliki artifact manifest pengujian mencakup init, backup, browse, restore hash verification, dan forget.
