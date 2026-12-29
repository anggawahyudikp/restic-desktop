# Visual Baseline Review (Gate G0V) — Restic Desktop

- **Status:** ACCEPTED / FROZEN (Disetujui Pemilik Produk pada Gate G0V; **diimplementasikan ulang penuh pada `v1.0.0-rc6`** via Left Navigation Sidebar Design System: [MyBcaTheme.xaml](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.UI/Themes/MyBcaTheme.xaml) & [Icons.xaml](file:///c:/Users/USER/Downloads/RESTIC/src/ResticDesktop.UI/Themes/Icons.xaml))
- **Tanggal:** 2026-11-13 (Pembaruan implementasi UI/UX: 2026-11-24)
- **Acuan Desain:** [UI_DESIGN_BRIEF.md](file:///c:/Users/USER/Downloads/RESTIC/docs/backup-desktop/UI_DESIGN_BRIEF.md) (Interpretasi visual terhadap aplikasi myBCA resmi per 20 Februari 2025)
- **Requirement Terkait:** F-VIS-01 s/d F-VIS-08, F-UI-01 s/d F-UI-06, F-ANA-01 s/d F-ANA-12, AC-041, AC-042, AC-043, AC-044

---

## 1. Filosofi & Karakter Visual

Sesuai arahan pengguna pada **DEC-10**, antarmuka Restic Desktop dirancang dengan estetika:
- **Rapi, tenang, mudah dikenali, dan profesional sebagai sarana operasional backup.**
- **Bukan template AI generik:** Menghindari dashboard serba gelap (*dark purple neon*), KPI card dekoratif berlebihan, teks promosi, sapaan ceria otomatis, atau persentase "skor keamanan" yang tidak memiliki dasar matematis.
- **Hierarki Jelas:** Header biru yang teduh, area kerja utama putih bersih, panel sudut membulat lembut (*subtle rounded corners*), serta daftar histori dan tabel yang mudah dipindai (*scannable*).

---

## 2. Token Desain (Warna, Spacing, & Radius)

### 2.1 Palet Warna Semantik

| Nama Token | Nilai Hex | Peran & Penggunaan |
|---|---|---|
| `Brand.Deep` | `#084774` | Latar belakang header aplikasi utama, penekanan judul teratas |
| `Brand.Primary` | `#0B5FA5` | Tombol aksi utama (*primary button*), tab terpilih, link aktif |
| `Brand.Light` | `#EAF4FC` | Latar container ikon, hover baris tabel, seleksi halus |
| `Accent.Teal` | `#21A8B6` | Detail grafis piktogram pelengkap |
| `Canvas.Background` | `#F4F8FB` | Latar belakang kanvas desktop di luar kartu kerja |
| `Surface.Card` | `#FFFFFF` | Latar belakang kartu kerja, tabel data, dan form |
| `Surface.Border` | `#DDE7EF` | Garis pemisah panel dan border kartu kerja |
| `Text.Primary` | `#18384F` | Teks judul, nama job, nilai angka penting |
| `Text.Secondary` | `#53697B` | Label kolom, timestamp, path ringkas, teks pembantu |
| `Text.Muted` | `#8C9DAE` | Placeholder, label sekunder |
| `Status.Success.Bg` | `#E6F5EC` | Latar badge status sukses |
| `Status.Success.Fg` | `#17643C` | Teks badge sukses |
| `Status.Warning.Bg` | `#FFF2CF` | Latar badge warning / partial / deferred |
| `Status.Warning.Fg` | `#805700` | Teks badge warning / partial / deferred |
| `Status.Error.Bg` | `#FDEBE9` | Latar badge status gagal / error / missed |
| `Status.Error.Fg` | `#B33632` | Teks badge status gagal / error / missed |

*Catatan: Seluruh status selalu menyertakan teks dan ikon pendamping; warna tidak pernah menjadi satu-satunya pembeda.*

### 2.2 Dimensi, Spacing, & Radius (Windows DIP)
- **Corner Radius Kartu/Panel:** `8px` s/d `10px`
- **Corner Radius Tombol & Badge:** `6px`
- **Grid Spacing:** Kelipatan 4px/8px (`8px`, `12px`, `16px`, `24px`, `32px`)
- **DPI Support:** Kompatibel penuh dan diuji pada scaling Windows `100%`, `150%`, dan `200%`.

---

## 3. Spesifikasi Tipografi

| Hierarki | Ukuran (DIP) | Weight | Font Family | Contoh Penggunaan |
|---|---|---|---|---|
| **Judul Halaman** | `24px` | SemiBold | Nunito Sans (Fallback: Segoe UI) | "Ringkasan Operasional", "Analitik" |
| **Nilai Metrik Utama** | `28px` | SemiBold | Nunito Sans (Tabular) | "12 Job Aktif", "14.2 GiB" |
| **Subjudul / Section** | `16px` | SemiBold | Nunito Sans | "Daftar Pekerjaan", "Grafik Durasi" |
| **Body Utama / Tombol**| `14px` | Regular / SemiBold | Nunito Sans | Isi tabel, form input, tombol aksi |
| **Metadata / Caption** | `12px` | Regular | Nunito Sans | Timestamp, status kecil, helper text |
| **Data Teknis / IDs**  | `13px` | Regular | Consolas (Monospace) | Snapshot ID `a3f89e2c`, Path UNC, exit code |

*Lisensi Font: Nunito Sans berlisensi terbuka (SIL Open Font License 1.1) terdistribusi aman untuk biner desktop.*

---

## 4. Sistem Ikonografi

- **Karakter Ikon:** Garis tegas (*outline 1.5px*) dengan ujung membulat (*rounded stroke cap*), konsisten dengan bobot font Nunito Sans.
- **Aturan Tegas:** 
  - **Dilarang memakai Emoji** (misal: ❌, ✅, ⚠️, 🚀) di seluruh antarmuka.
  - **Dilarang memakai ikon resmi perbankan BCA**.
  - Menggunakan simbol ikonografi backup fungsional:
    - *Job / Pekerjaan:* Folders dengan panah rotasi melingkar.
    - *Snapshot / Arsip:* Kotak kubus bertingkat / camera point-in-time.
    - *Restore / Pulihkan:* Folder terbuka dengan panah keluar.
    - *Mirror / Salinan:* Dua lembar dokumen berdampingan (*duplicate*).
    - *Repository / Gudang:* Silinder disk storage.
    - *Status:* Centang bulat (sukses), tanda seru bulat (warning), silang bulat (gagal), jam pasir (pending).

---

## 5. Tata Letak 4 Layar Baseline

### 5.1 Layar 1: Ringkasan (Overview)

```text
+-------------------------------------------------------------------------------------------------------+
|  RESTIC DESKTOP                                        [ Lingkungan: LAB ]  [ Worker: Terhubung ] (o) |
|  [Ringkasan]  [Pekerjaan]  [Aktivitas]  [Repository]  [Snapshot]  [Mirror]  [Histori]  [Analitik] [⚙] |
+-------------------------------------------------------------------------------------------------------+
|                                                                                                       |
|  RINGKASAN OPERASIONAL                                                 Terakhir diperbarui: 08:30 WIB |
|  ===================================================================================================  |
|                                                                                                       |
|  +--------------------+  +--------------------+  +--------------------+  +--------------------+       |
|  | TOTAL PEKERJAAN    |  | STATUS TERAKHIR    |  | KESEHATAN RPO      |  | KAPASITAS LOKAL    |       |
|  |   12 Job           |  | 11 Sukses, 1 Gagal |  | Semua < 24 Jam     |  | 420 GiB Tersedia   |       |
|  |   (Semua aktif)    |  | (1 Partial Mirror) |  | RPO Terpanjang: 18h|  | Volume C: (NTFS)   |       |
|  +--------------------+  +--------------------+  +--------------------+  +--------------------+       |
|                                                                                                       |
|  Daftar Pekerjaan Aktif                                               [ Filter: Semua Status v ]      |
|  +-------------------------------------------------------------------------------------------------+  |
|  | NAMA JOB       | BACKUP TERAKHIR | USIA SNAPSHOT | STATUS MIRROR | RETENSI   | KESEHATAN        |  |
|  +----------------+-----------------+---------------+---------------+-----------+------------------+  |
|  | Data Dokumen   | [ Sukses ]      | 12 jam lalu   | [ Sukses ]    | Terpenuhi | (•) Sehat        |  |
|  | Foto Lapangan  | [ Sukses ]      | 14 jam lalu   | [ Gagal ]     | Terpenuhi | (!) Butuh Review |  |
|  | Database Arsip | [ Sukses ]      | 2 jam lalu    | [ N/A ]       | Terpenuhi | (•) Sehat        |  |
|  | Log Mesin      | [ Parsial ]     | 26 jam lalu   | [ N/A ]       | Ditahan   | (x) Stale RPO    |  |
|  +-------------------------------------------------------------------------------------------------+  |
|  * Menampilkan 4 dari 4 pekerjaan aktif. Klik baris untuk membuka rincian lengkap pekerjaan.           |
+-------------------------------------------------------------------------------------------------------+
```

### 5.2 Layar 2: Detail Pekerjaan (Job Detail)

```text
+-------------------------------------------------------------------------------------------------------+
|  <- Kembali ke Daftar Pekerjaan               Job ID: job-docs-7a91b (Aktif)                          |
|                                                                                                       |
|  Data Dokumen Keuangan                                                    [ Jalankan Sekarang (Run) ] |
|  Direktori dokumen internal dan spreadsheet pembukuan                     [ Ubah Konfigurasi ]        |
|                                                                                                       |
|  [ Ringkasan ]  [ Sumber File ]  [ Jadwal ]  [ Kebijakan ]  [ Riwayat Run ]  [ Snapshot ]  [ Mirror ] |
|  ---------------------------------------------------------------------------------------------------- |
|                                                                                                       |
|  KONFIGURASI DASAR                                                                                    |
|  - Repository Tujuan : Repo-Lokal-LAB (BE-01: C:\BackupLab\Repo)                                      |
|  - Snapshot Terbaru  : snap-9f82d1c4 (Dibuat: 13 Nov 2026, 02:00:15 WIB)                              |
|  - Usia Snapshot     : 6 jam 30 menit (Target RPO: 24 jam - TERPENUHI)                                |
|  - Ukuran Terakhir   : 4.82 GiB (12.450 berkas) | Data Baru Ditambahkan: 45.2 MiB                     |
|                                                                                                       |
|  SUMBER DATA & FILTER                                                                                 |
|  - Root 1 : C:\Users\USER\Documents\Keuangan (Lokal NTFS)                                             |
|  - Pengecualian : *.tmp, ~$*, Cache\*, .git\                                                          |
|                                                                                                       |
|  JADWAL & RETENSI                                                                                     |
|  - Waktu Jadwal  : Setiap Hari, pukul 20:30 WIB (Asia/Jakarta)                                        |
|  - Jadwal Berikut: Hari ini, 20:30:00 WIB (dalam 12 jam)                                              |
|  - Aturan Simpan : Simpan snapshot 30 hari terakhir (keep-within 30d)                                 |
|  - Mirror Staging: Aktif -> C:\BackupLab\Mirrors\job-docs-7a91b\Latest                                |
|                                                                                                       |
+-------------------------------------------------------------------------------------------------------+
```

### 5.3 Layar 3: Aktivitas (Activity)

```text
+-------------------------------------------------------------------------------------------------------+
|  AKTIVITAS PEKERJAAN                                                   Antrean: 1 Aktif, 0 Menunggu   |
|  ===================================================================================================  |
|                                                                                                       |
|  +-------------------------------------------------------------------------------------------------+  |
|  | SEDANG BERJALAN: Data Dokumen Keuangan                               [ Batalkan Pekerjaan (X) ]  |  |
|  | Operation ID : op-20261113-083012-b1c4        Attempt : 1/3        Jadwal : Eksekusi Manual    |  |
|  |                                                                                                 |  |
|  | Fase Saat Ini : [ BACKUP (Memindai & Mengunggah Data) ]                                         |  |
|  | Timeline Fase : (V) Preflight -> (•) Backup -> ( ) Mirror -> ( ) Verifikasi -> ( ) Final        |  |
|  |                                                                                                 |  |
|  | [||||||||||||||||||||||||||||||||||||||||||..............] 68%                                  |  |
|  | Berkas : 8.420 / 12.450 selesai             Kecepatan : 42.5 MB/detik                           |  |
|  | Ukuran : 3.28 GiB / 4.82 GiB               Estimasi Sisa : 35 detik                            |  |
|  | Berkas Aktif : C:\Users\USER\Documents\Keuangan\Laporan_Q3_Final.xlsx                           |  |
|  +-------------------------------------------------------------------------------------------------+  |
|                                                                                                       |
|  Log Operasi Real-time                                                 [ Auto-scroll: ON ] [ Buka TXT ]|
|  +-------------------------------------------------------------------------------------------------+  |
|  | 08:30:12 [INFO] Preflight: Memvalidasi repository ID dan lock aktif... OK                       |  |
|  | 08:30:14 [INFO] Menyiapkan environment child engine Restic v0.17.3... OK                        |  |
|  | 08:30:15 [INFO] Memindai struktur folder sumber (12.450 file terdeteksi)...                     |  |
|  | 08:30:18 [INFO] Uploading pack files ke backend: 42.5 MB/s, 68% selesai...                      |  |
|  +-------------------------------------------------------------------------------------------------+  |
+-------------------------------------------------------------------------------------------------------+
```

### 5.4 Layar 4: Analitik (Analytics — Tepat 3 Grafik)

```text
+-------------------------------------------------------------------------------------------------------+
|  ANALITIK REPOSITORY & BACKUP                                                                         |
|  Filter: [ Rentang: 30 Hari Terakhir v ] [ Repo: Repo-Lokal-LAB v ] [ Zona: Asia/Jakarta v ] [Export] |
|  ===================================================================================================  |
|                                                                                                       |
|  GRAFIK 1: HASIL BACKUP HARIAN (Scheduled Occurrences)                                                |
|  Kategori: [■] Berhasil (28)  [■] Parsial (1)  [■] Gagal (1)  [■] Terlewat (0)                        |
|  Counts                                                                                               |
|    4 |  ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■     |
|    2 |  ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■   ■     |
|    0 +--+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+--   |
|        15  16  17  18  19  20  21  22  23  24  25  26  27  28  29  30  01  02  03  04  05  06 ...    |
|        Oktober 2026                                              November 2026                        |
|                                                                                                       |
|  ---------------------------------------------------------------------------------------------------- |
|                                                                                                       |
|  GRAFIK 2: PEMAKAIAN & PERTUMBUHAN REPOSITORY (Ukuran Fisik Diamati)                                  |
|  Ukuran Terkini: 48.2 GiB (Metode: REPOSITORY_FILE_LENGTH_BYTES) | Delta Bersih 30 Hari: +3.4 GiB     |
|  GiB                                                                                                  |
|   50 |                                                                          *---*---* (48.2 GiB)  |
|   45 |                                              *---*---*---*---*---*---*---                      |
|   40 |  *---*---*---*---*---*---*---*---*---*---*---*                                                 |
|    0 +--+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+---+--   |
|        15 Okt                                     01 Nov                                 13 Nov       |
|                                                                                                       |
|  ---------------------------------------------------------------------------------------------------- |
|                                                                                                       |
|  GRAFIK 3: RATA-RATA DURASI FASE BACKUP PER PEKERJAAN                                                 |
|  Scope: Hanya Fase BACKUP Sukses (Menunggu antrean dikecualikan) | Sampel Valid: 28/28 Run            |
|                                                                                                       |
|  Data Dokumen Keuangan [■■■■■■■■■■■■■■■■■■■■]  4m 12s  (n=28)                                         |
|  Foto Lapangan         [■■■■■■■■■■■■■■■■■■■■■■■■■■■■■■■■■■■■■■■■]  8m 45s  (n=28)                    |
|  Database Arsip        [■■■■■■■■]  1m 30s  (n=28)                                                     |
|  Log Mesin             [■■■■]  0m 45s  (n=28)                                                         |
|                                                                                                       |
|  ===================================================================================================  |
|  TABEL BUKTI & RINCIAN OPERASI (Sinkron dengan Seleksi Filter di Atas)                                |
|  +-------------------------------------------------------------------------------------------------+  |
|  | TANGGAL/JAM     | JOB          | HASIL BKP   | HASIL MIRROR | DURASI | UKURAN TAMBAH | BUKTI LOG |  |
|  +-----------------+--------------+-------------+--------------+--------+---------------+-----------+  |
|  | 13/11 02:00 WIB | Data Dokumen | [ Berhasil ]| [ Berhasil ] | 4m 10s | +45.2 MiB     | [Buka TXT]|  |
|  | 12/11 20:30 WIB | Foto Lapang  | [ Berhasil ]| [ Gagal ]    | 8m 32s | +112.0 MiB    | [Buka TXT]|  |
|  | 12/11 20:30 WIB | Data Dokumen | [ Berhasil ]| [ Berhasil ] | 4m 15s | +38.1 MiB     | [Buka TXT]|  |
|  +-------------------------------------------------------------------------------------------------+  |
+-------------------------------------------------------------------------------------------------------+
```

---

## 6. Checklist Evaluasi Kualitas Gate G0V
- [x] Header biru elegan (`#084774`) dan bidang kanvas putih/terang (`#F4F8FB` & `#FFFFFF`).
- [x] Tidak ada kartu KPI dekoratif bertumpuk tanpa arti operasional.
- [x] Tipografi menggunakan kandidat Nunito Sans (berlisensi OFL), Segoe UI sebagai fallback Windows, dan Consolas untuk teks teknis/ID.
- [x] Sistem ikon bebas emoji dan bebas aset BCA terproteksi.
- [x] Halaman Analitik secara ketat menampilkan tepat 3 grafik sesuai `ANALYTICS_SPEC.md`.
- [x] Kontras teks dan keterbacaan memenuhi standar aksesibilitas pada scaling 100%, 150%, dan 200%.
