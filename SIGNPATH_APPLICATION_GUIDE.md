# Panduan Pengajuan SignPath Foundation — NexaDesk

> **Status 8 Desember 2026: pengajuan tidak berhasil.** Dokumen ini adalah arsip internal dan tidak boleh dipublikasikan. Semua halaman publik dan dokumentasi repositori sudah tidak lagi menyebut SignPath atau mengklaim pengajuan yang sedang berjalan.

Terakhir diperbarui: 10 Desember 2026

- Formulir: <https://signpath.org/apply> (HubSpot, bahasa Inggris)
- Kontak: <support@signpath.io> atau <https://support.signpath.io>
- Status pengajuan **tidak punya portal publik**; konfirmasi dan hasil dikirim lewat email.

---

## Ringkasan

Formulir berisi **18 field**, **3 checkbox consent**, dan **reCAPTCHA**. Bagian paling menentukan adalah **Reputation** — SignPath memverifikasi reputasi proyek sebelum menerbitkan sertifikat atas nama mereka.

Saat ini kekuatan NexaDesk ada di sisi teknis (repo publik, lisensi Apache-2.0, CI, rilis NexaDesk 1.1.0, kebijakan privasi, code signing policy). Kelemahan utamanya: **proyek masih sangat baru dan belum punya bukti reputasi publik** (0 stars/forks, beberapa unduhan). Ini risiko utama penolakan.

---

## A. Prasyarat sebelum mengisi

| Syarat SignPath | Status NexaDesk | Catatan |
| --- | --- | --- |
| Repo publik + lisensi OSI | ✅ | Apache-2.0, `github.com/csrainbow01/NexaRemote` |
| Sudah dirilis | ✅ | NexaDesk 1.1.0 (build 1) dipaketkan dan siap dipublikasikan; rilis publik saat ini Nexa Remote build 13 |
| CI otomatis | ✅ | GitHub Actions (`build.yml`) |
| Code signing policy | ✅ | Diperbarui ke NexaDesk 1.1.0 (build 1) |
| Privacy policy | ✅ | Halaman publik + notice saat instalasi |
| Download page menyebut SignPath Foundation | ✅ | Frasa ada di homepage bagian code signing |
| MFA GitHub + SignPath | ❓ | Wajib; pastikan aktif sebelum submit |
| Tim dengan peran jelas | ⚠️ | Saat ini 1 orang memegang semua peran |
| Reputasi publik | ❌ | 0 stars, 0 forks, 3 unduhan asset GitHub (termasuk verifikasi internal) |
| Tidak ada malware/proprietary code | ✅ | Semua kode Apache-2.0; komponen upstream OSS |

> Jangan submit sebelum bagian **Code signing policy** dan **reputasi** dibereskan. Reviewer akan membuka halaman publik yang kita isi.

---

## B. Field formulir dan cara mengisinya

### 1. Project Name `*`
- Isi: **`NexaDesk`**
- Formulir memperingatkan: pencarian Google untuk nama ini harus jelas menemukan proyek. Pastikan situs dan repo terindeks, dan nama tidak tertukar dengan produk lain.

### 2. Repository URL `*`
- Isi: **`https://github.com/csrainbow01/NexaRemote`**

### 3. Homepage URL `*`
- Isi: **`https://nexa-remote.cslink.web.id/`**

### 4. Download URL
- Isi: **`https://nexa-remote.cslink.web.id/#unduh`**
- Halaman ini harus menyebut bahwa proyek memakai SignPath Foundation. Frasa tersebut sudah ada di homepage; jangan arahkan langsung ke file `.exe`.

### 5. Privacy Policy URL
- Isi: **`https://nexa-remote.cslink.web.id/privacy.html`**
- Wajib karena aplikasi memproses data akun/perangkat. Versi Inggris: `/en/privacy.html`.

### 6. Wikipedia URL (opsional)
- Kosongkan — belum ada artikel Wikipedia.

### 7. Tagline `*`
Satu kalimat, bisa tampil di situs SignPath. Gunakan bahasa Inggris:

> **Open-source remote desktop for Windows with host-approved, revocable control.**

### 8. Category `*`
Pilihan yang tersedia: Accessibility, AI Tools, Audio, Developer Tools, Educational, Gaming, Graphics, Productivity, Science, Other.

- Pilih: **`Productivity`**
- Alternatif: **`Other`** jika ingin lebih netral. Tidak ada kategori “Remote Access” atau “Security”.

### 9. Description `*`
Paragraf singkat, tanpa fitur versi spesifik. Draft bahasa Inggris:

> **NexaDesk is an open-source remote desktop application for Windows. It lets a person share their screen with a trusted controller and, when explicitly approved on the host, grant keyboard and mouse control for the active session. Remote support is off by default, requires host approval, and can be revoked at any time. The project also provides a self-hostable relay server and a bilingual download site with release notes and SHA-256 verification.**

### 10. Reputation `*`
Bagian paling penting. **Isi hanya dengan bukti nyata.** Jangan mengarang angka, bintang, atau testimoni.

Fakta yang bisa dipakai saat ini:
- Repo publik Apache-2.0, dibuat 7 Desember 2026.
- NexaDesk 1.1.0 (build 1) sudah dipaketkan dengan installer dan manifest SHA-256.
- `latest.json` mencantumkan SHA-256 installer.
- 3 unduhan asset GitHub (termasuk verifikasi internal — sebutkan apa adanya jika memakai angka ini).

Template (lengkapi bagian `<...>` dengan data asli):

```text
Public evidence for NexaDesk:

- Source code: https://github.com/csrainbow01/NexaRemote (Apache-2.0), public since 7 December 2026.
- Releases: NexaDesk 1.1.0 (build 1) is packaged for publication at https://nexa-remote.cslink.web.id/ and on GitHub. The manifest at /latest.json publishes the installer SHA-256.
- Distribution: <N> installer downloads between <start> and <end>, measured with <Cloudflare Analytics / server logs / other> (<link or screenshot>).
- Community: <links to discussions, posts, or user testimonials>.
- The project is new and public adoption is still limited. We are applying early so users can verify the publisher, and we continue to publish releases and collect feedback.
```

Jika angka unduhan belum ada, tulis terus terang bahwa proyek masih baru. Kejujuran lebih penting daripada angka yang lemah.

### 11. Maintainer Type
Pilihan: Independent community project, Non-profit foundation/research, For-profit company/corporate-backed, Individual maintainer(s), Other.

- Pilih **`Individual maintainer(s)`** jika proyek dijalankan atas nama pribadi.
- Pilih **`For-profit company or corporate-backed project`** jika dimiliki/dibiayai Rainbow Printing atau badan usaha lain — lalu isi Company Name.

### 12. Build System `*`
- Pilih: **`GitHub Actions`**

### 13. First Name `*` dan Last Name `*`
- Isi dengan **nama asli orang yang akan memegang akun SignPath** (bukan nama panggilan `csrainbow`).
- Nama ini akan menjadi nama user account di SignPath.

### 14. Email `*`
- Isi alamat email yang benar-benar dipantau. Semua notifikasi pengajuan dan akun dikirim ke sini.
- Gunakan alamat yang sama saat follow-up. Jangan memakai email sekali pakai.

### 15. Company Name
- Kosongkan jika perorangan.
- Isi nama usaha jika memilih maintainer type perusahaan.

### 16. Primary Discovery Channel `*`
Pilihan: Organic search, AI / LLM tools, Developer platforms (e.g. GitHub), Community platforms, Social media, Events, Referral, Direct contact, Other.

- Isi sesuai kenyataan. Jika tahu SignPath dari asisten AI/OpenCode, pilih **`AI / LLM tools`**.
- Kolom “Please specify the exact source (optional)” bisa diisi misalnya: `OpenCode AI assistant recommendation` atau URL artikel yang Anda baca.

### 17. Consent
- **Code of Conduct** `*` — wajib dicentang setelah membaca.
- **I agree to receive other communications** — opsional; biarkan kosong jika tidak ingin email marketing.
- **I agree to allow SignPath to store and process my personal data** `*` — wajib dicentang.

### 18. reCAPTCHA
- Selesaikan sebelum menekan submit. Jika gagal, muat ulang halaman dan isi ulang; jangan submit berkali-kali.

---

## C. Perbaikan wajib sebelum submit

> Status 8 Desember 2026: item 1–2 sudah dikerjakan, dideploy, dan diverifikasi di halaman publik. Item lainnya tetap perlu dicek.

1. **Pastikan semua sebutan versi menyebut NexaDesk 1.1.0 (build 1)** (rilis yang belum ditandatangani):
   - `CODE_SIGNING_POLICY.md`
   - `site/nexa-remote/index.html`
   - `site/nexa-remote/code-signing-policy.html`
   - Versi Inggris: `site/nexa-remote/en/index.html` dan `en/code-signing-policy.html`
   - `README.md`
2. **Deploy ulang webroot** setelah perbaikan, lalu verifikasi halaman publik.
3. **Set GitHub repo homepage** ke `https://nexa-remote.cslink.web.id/` dan tambahkan topics (mis. `remote-desktop`, `remote-support`, `windows`, `dotnet`, `open-source`).
4. **Pertimbangkan reviewer/approver kedua.** Code signing policy saat ini menyatakan satu orang memegang Authors, Reviewers, dan Approvers. SignPath meminta struktur peran yang jelas; satu orang bisa diterima untuk proyek kecil, tetapi menambah reviewer lain memperkuat pengajuan.
5. **Pastikan MFA aktif** di GitHub dan siapkan MFA untuk akun SignPath/Okta.
6. **Cek halaman Download URL** memuat frasa: *“Free code signing provided by SignPath.io, certificate by SignPath Foundation.”* — saat ini sudah ada di homepage.
7. **Siapkan metadata signing** setelah approval: product name `NexaDesk`, product version `1.1.0` dan build number yang konsisten di setiap rilis.

---

## D. Strategi reputasi (jujur)

Reputasi adalah bagian yang paling mungkin menggagalkan pengajuan. Opsi yang sah:

1. **Ukur distribusi nyata.** Ambil angka unduhan installer dari Cloudflare Analytics atau log server untuk `/releases/NexaDeskSetup-*.exe`, lalu sertakan periode dan tangkapan layar.
2. **Kumpulkan sinyal publik.** GitHub stars/forks, diskusi, posting komunitas, blog, atau testimoni pengguna — dengan izin.
3. **Beri waktu.** Rilis NexaDesk 1.1.0 build 1, umumkan ke komunitas yang relevan, lalu kumpulkan data 2–4 minggu sebelum mengajukan.
4. **Jangan membeli stars/downloads atau memalsukan bukti.** SignPath memverifikasi dan bisa menolak permanen.
5. Jika belum ada bukti sama sekali, **tunda pengajuan** sampai ada pengguna nyata. Pengajuan yang ditolak karena reputasi lebih sulit diulang.

---

## E. Setelah submit

- Jangan mengirim formulir duplikat.
- Cari email konfirmasi dari **SignPath** / **HubSpot** (termasuk folder spam) pada alamat yang diisi.
- Tidak ada portal status publik. Follow-up ke **support@signpath.io** atau **support.signpath.io** dengan menyertakan:
  - Nama proyek: NexaDesk
  - Repo: `https://github.com/csrainbow01/NexaRemote`
  - Tanggal pengajuan
  - Email yang dipakai
- Jika disetujui: biasanya ada undangan akun SignPath (Okta), lalu instalasi GitHub App, konfigurasi project/policy, dan approval manual untuk setiap rilis.
- Jika ditolak: tanyakan kriteria yang belum terpenuhi, perbaiki, lalu ajukan ulang setelah ada bukti baru.

---

## F. Checklist submit

- [ ] NexaDesk 1.1.0 (build 1) disebut di code signing policy dan halaman publik
- [ ] Webroot sudah di-deploy ulang dan diverifikasi
- [ ] Repo homepage + topics diisi
- [ ] Reviewer/approver kedua (jika memungkinkan)
- [ ] MFA GitHub aktif; MFA SignPath siap
- [ ] Angka unduhan/reputasi nyata sudah dikumpulkan
- [ ] Email aktif dan bisa menerima notifikasi
- [ ] Code of Conduct sudah dibaca dan dicentang
- [ ] Consent data processing dicentang
- [ ] reCAPTCHA selesai
- [ ] Screenshot/konfirmasi pengajuan disimpan
