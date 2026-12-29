# ADR-001: Pilihan Stack Teknologi, Runtime, dan Matriks Kompatibilitas OS

- **Status:** ACCEPTED / FROZEN (Disetujui Pengguna Gate G0)
- **Tanggal:** 2026-11-13
- **Pemilik Keputusan:** Pengguna / Product Owner
- **Kategori:** Arsitektur & Platform
- **Requirement Terkait:** DEC-01, DEC-03, DEC-05, DEC-13, NFR-01, NFR-02, NFR-04, AC-001, AC-038

---

## 1. Konteks & Masalah
Pengguna menginginkan aplikasi desktop native Windows yang stabil, responsif, beroperasi tanpa antarmuka web (bukan wrapper web Backrest), serta dapat menjalankan penjadwalan backup secara mandiri di latar belakang (*unattended*) tanpa mengharuskan pengguna sedang login melalui sesi interaktif/RDP.

Pengembangan tahap awal dilakukan pada laptop Windows 11 (Windows 11 Pro 64-bit build 26200), dengan sasaran produksi jangka panjang pada server VM104. Pilihan stack perlu mempertimbangkan lifecycle dukungan vendor Microsoft LTS, kemudahan integrasi dengan API Windows (Windows Services, Named Pipes, ACL, DPAPI, NTFS reparse points), performa, serta keandalan jangka panjang.

## 2. Keputusan yang Diusulkan
1. **Bahasa & Framework UI:**
   - **C# (C# 13 / .NET 10 LTS)** dengan **Windows Presentation Foundation (WPF)**.
   - Pola arsitektur UI menggunakan **MVVM** (`CommunityToolkit.Mvvm`).
   - UI berjalan sebagai proses desktop pengguna (*owner user token*), tidak memiliki hak administrator berlebih, dan tidak memanggil shell/Restic secara langsung.
2. **Worker Latar Belakang (Background Service):**
   - Menggunakan **.NET Generic Host** yang didaftarkan sebagai **Windows Service** (`Microsoft.Extensions.Hosting.WindowsServices`).
   - Worker berjalan dengan identitas layanan lokal (`LocalSystem` atau akun layanan khusus terisolasi) untuk memastikan scheduler tetap mengeksekusi backup saat pengguna logout.
3. **Database Metadata Lokal:**
   - **SQLite** (`Microsoft.Data.Sqlite`) dengan konfigurasi WAL (Write-Ahead Logging) dan transaksi terisolasi. Worker adalah satu-satunya entitas penulis (*single writer*).
4. **Inter-Process Communication (IPC):**
   - **Named Pipes lokal terautentikasi** (`System.IO.Pipes.NamedPipeServerStream`) dengan pembatasan hak akses berbasis Windows Security Descriptor / ACL.
5. **Target OS & Siklus Dukungan:**
   - **Lingkungan Pengembangan & Uji LAB (G0â€“G6):** Windows 11 Pro 64-bit (Build 26200+) yang didukung penuh oleh .NET 10 LTS (aktif hingga November 2028).
   - **Target Produksi VM104 (G7):** Evaluasi status OS VM104 (Windows 10 Pro 22H2). Jika runtime .NET 10 tidak lagi didukung secara resmi oleh vendor pada versi OS tersebut saat deployment tiba, maka diajukan rencana upgrade OS atau exception yang disetujui pengguna secara eksplisit sebelum instalasi produksi.

## 3. Alternatif yang Dipertimbangkan
- **Rust + WinUI 3 / Slint / Tauri:**
  - *Kelebihan:* Konsumsi memori sangat rendah, biner tunggal kecil.
  - *Alasan Ditolak:* Setelah pembahasan (DEC-13), pengguna memutuskan tetap menggunakan C# WPF karena kematangan ekosistem desktop Windows, kecepatan delivery, kelengkapan tooling inspeksi memory/threads di Windows, serta dukungan resmi API Windows Services dan Named Pipes.
- **Node.js / Electron / Webview Wrapper:**
  - *Alasan Ditolak:* Bertentangan dengan DEC-01 (wajib native Windows) dan PRD non-goals (Â§6.2, menolak membungkus web UI). Konsumsi memori idle melebihi target NFR-04 (<=350 MiB).
- **.NET 8 / 9:**
  - *Alasan Ditolak:* Per tanggal 12 November 2026, .NET 8 dan .NET 9 telah melewati siklus dukungan aktif (*End of Support*). .NET 10 adalah versi LTS aktif yang mendapat patch keamanan hingga 14 November 2028.

## 4. Konsekuensi & Risiko
- **Positif:**
  - Dukungan native tingkat satu untuk WPF, DPI awareness adaptif (100%, 150%, 200%), Named Pipe security, dan Windows Service.
  - Pemisahan tanggung jawab jelas antara UI (presentasi) dan Worker (orkestrasi & engine adapter).
  - Konsumsi memori dan thread terkendali melalui async bounded streaming.
- **Risiko & Mitigasi:**
  - *Risiko:* .NET 10 SDK harus diinstal pada laptop pengembang untuk build lokal.
    - *Mitigasi:* Dokumentasikan installer .NET 10 SDK x64 resmi dan pin versi patch.
  - *Risiko:* Perbedaan lingkungan Windows 11 LAB vs Windows 10 VM104.
    - *Mitigasi:* Gate G7 secara tegas mewajibkan verifikasi kompatibilitas OS sebelum binary disentuh di server produksi.

## 5. Bukti & Kriteria Verifikasi
- Build bersih menggunakan SDK .NET 10 x64.
- Biner UI dan Service dapat berjalan pada Windows 11 (Build 26200).
- Verifikasi AC-001 (Instalasi bersih) dan NFR-04 (Konsumsi RAM idle <= 350 MiB gabungan UI + Service).
