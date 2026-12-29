# ADR-002: Identitas Worker, Otorisasi Pemilik (Owner SID), dan Protokol IPC Named Pipe

- **Status:** ACCEPTED / FROZEN (Disetujui Pengguna Gate G0)
- **Tanggal:** 2026-11-13
- **Pemilik Keputusan:** Pengguna / Product Owner
- **Kategori:** Keamanan & IPC
- **Requirement Terkait:** DEC-07, F-SEC-01, F-SEC-02, F-SEC-07, F-SEC-11, F-SCH-01, AC-002, AC-031

---

## 1. Konteks & Masalah
Restic Desktop memiliki dua proses utama: antarmuka desktop (UI) yang dijalankan oleh pengguna yang sedang aktif, dan Windows Service (Worker) yang berjalan di latar belakang untuk mengeksekusi backup terjadwal bahkan ketika pengguna sedang logout.

Diperlukan mekanisme komunikasi antarmuka (IPC) lokal yang:
1. Membatasi hak komunikasi hanya kepada pengguna pemilik instalasi (*owner SID*).
2. Mencegah eskalasi hak akses (*confused deputy attack*): Worker berhak tinggi tidak boleh dijadikan sarana oleh pengguna biasa untuk membaca/menulis folder sensitif sistem operasi (seperti `C:\Windows`).
3. Menolak seluruh koneksi jaringan luar (tidak membuka port TCP/HTTP).
4. Menolak instruksi berbahaya berupa eksekusi shell acak (*arbitrary shell execution*).

## 2. Keputusan yang Diusulkan
1. **Identitas Worker:**
   - Worker berjalan sebagai **Windows Service** dengan akun `LocalSystem` (atau akun layanan terisolasi `NT SERVICE\ResticDesktopService`).
   - Identitas pemilik aplikasi diikat pada **Windows User SID** saat inisialisasi aplikasi (*First Run Setup*), disimpan secara permanen di database metadata lokal.
2. **Kanal IPC Lokal (Named Pipe):**
   - Nama pipe diisolasi per instalasi: `\\.\pipe\ResticDesktop-IPC-<installation_id>`.
   - Pipe dikonfigurasi dengan **Windows Security Descriptor (ACL) eksplisit**:
     - Hak `GENERIC_READ | GENERIC_WRITE` hanya diberikan kepada:
       1. `NT AUTHORITY\SYSTEM` (Service itu sendiri).
       2. SID Pemilik Instalasi (*Owner SID*).
       3. Grup `BUILTIN\Administrators` (untuk kebutuhan diagnostik admin).
     - Hak akses ditolak (*DENY*) bagi akun Windows lain pada komputer yang sama.
   - Tidak ada koneksi IPC jarak jauh (*network named pipes* dinonaktifkan via `PipeOptions.Asynchronous`).
3. **Autentikasi & Validasi Transpor:**
   - Worker tidak mempercayai klaim identitas yang ditulis di dalam payload JSON.
   - Saat klien UI membuka pipe, Worker memeriksa *Windows Impersonation Token* melalui API Windows (`GetNamedPipeHandleState` / `WindowsIdentity.GetCurrent`) untuk memvalidasi bahwa pemanggil adalah *Owner SID* yang sah.
4. **Protokol Perintah Bertipe (Typed Commands Only):**
   - Komunikasi berbasis pesan JSON terstruktur dengan envelope:
     ```json
     {
       "protocol_version": 1,
       "request_id": "guid",
       "client_instance_id": "guid",
       "idempotency_key": "guid-or-hash",
       "command": "QueueBackup",
       "payload": { ... }
     }
     ```
   - Tidak menyediakan perintah `RunShell`, `Exec`, `Eval`, atau argument command-line mentah. Seluruh perintah dipetakan ke fungsi domain yang tervalidasi keras di sisi Worker.
5. **Pemeriksaan Akses Jalur (Approved Roots & Privilege Boundary):**
   - Hak tinggi Worker tidak menjadi pintu belakang bagi pengguna.
   - Untuk setiap path direktori yang diminta oleh UI (sumber backup atau target restore):
     - Worker melakukan impersonasi token owner atau memvalidasi ACL path terhadap token owner (`AccessControlList.CheckAccess`).
     - Jalur sistem (`C:\Windows`, `C:\Program Files`, root partisi OS tanpa subfolder) secara tegas ditolak sebagai target restore atau sumber yang tidak diizinkan.

## 3. Alternatif yang Dipertimbangkan
- **Local HTTP / REST Server (localhost port):**
  - *Alasan Ditolak:* Rentan terhadap serangan *Cross-Site Request Forgery (CSRF)* atau *browser DNS rebinding*. Membuka port TCP lokal membuat proses lain di mesin dapat mengirim permintaan ke worker jika tidak diproteksi token secara sangat kompleks.
- **Shared Memory / Memory Mapped Files:**
  - *Alasan Ditolak:* Kompleksitas sinkronisasi event dua arah, pengiriman payload besar, serta manajemen antrean jauh lebih rumit dibandingkan Named Pipes.
- **Named Pipe dengan Default ACL:**
  - *Alasan Ditolak:* Default ACL pada Windows Named Pipe sering kali mengizinkan akses dari grup `Authenticated Users`, yang berisiko jika laptop digunakan oleh beberapa akun Windows.

## 4. Konsekuensi & Risiko
- **Positif:**
  - Keamanan isolasi transpor terjamin di level kernel Windows.
  - Sesi terjadwal tetap berjalan mandiri saat UI ditutup atau pengguna keluar (*unattended*).
  - Terhindar dari injeksi skrip shell.
- **Risiko & Mitigasi:**
  - *Risiko:* Skenario saat password akun Windows pengguna diubah atau akun dipindahkan domain.
    - *Mitigasi:* Identitas diikat pada Windows SID (Security Identifier) yang bersifat abadi (*immutable*) untuk akun tersebut di mesin lokal, bukan pada nama username yang rentan berubah.

## 5. Bukti & Kriteria Verifikasi
- Pengujian AC-002: UI ditutup, pengguna logout, jadwal backup tetap berjalan normal.
- Pengujian AC-031: Pengujian penetrasi lokal â€” proses dengan SID lain mencoba terhubung ke pipe dan ditolak (`Access Denied`). Upaya pengiriman perintah di luar daftar *typed commands* ditolak dengan error `INVALID_COMMAND`.
