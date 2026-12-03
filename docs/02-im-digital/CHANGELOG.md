# Changelog — IM Digital

> Riwayat versi khusus modul **IM Digital** (`release-im/<KODE-JIRA>`). Tag Git: `im-vX.Y.Z`.

| Versi | Tanggal | Tiket Jira | Modul | Ringkasan Perubahan | Migrasi DB | Rollback Tag |
|---|---|---|---|---|---|---|
| v1.2.0 | 2026-12-03 | UPMS-17, UPMS-39, UPMS-41, UPMS-42 | IM-DIGITAL | Menambahkan paste gambar dari clipboard (`Ctrl+V`) & drag-and-drop pada `PoleCanvasEditor`, menerapkan verifikasi password akun yang sedang login (`POST /api/auth/verify-password` & `#imDeletePasswordModal`) pada seluruh aksi Delete di menu IM Digital, memperbaiki posisi & kepemilikan template LipEye (`A.2. Appearance Assembly` di kiri oleh POLE dan `A.3. Appearance Packing` di kanan oleh MSC ADM beserta fallback data lama), memperbaiki spacing dropdown penanda tangan agar tidak bertumpuk, serta merapikan UI card/badge/alert di seluruh menu IM Digital. | Tidak | `im-v1.2.0` |
| v1.1.0 | 2026-12-03 | UPMS-15, UPMS-38 | IM-DIGITAL | Mencegah penimpaan data Spec Code terdaftar saat *Tambah Spec Code Baru* atau *Edit* dengan validasi duplikat (`409 Conflict` pada `SpecCodeController` + peringatan inline real-time di modal UI), serta memigrasikan penyimpanan dokumen Pallet & FG Spec PDF dari Base64 `TEXT` di PostgreSQL ke arsitektur enterprise persistent disk storage (`SpecPdfStorageService` di `App_Data/im-spec-pdfs` / `IM_PDF_STORAGE_PATH`), upload biner `multipart/form-data` (`/api/speccode/save`), metadata ringan (`*_pdf_path`, `*_pdf_size`, `*_pdf_sha256`), streaming HTTP byte-range (`/api/speccode/{id}/pdf/{type}`), dan auto-migrasi data Base64 lama pada `DbInitializer`. | Ya | `im-v1.1.0` |
| v1.0.0 | 2026-12-01 | - | IM-DIGITAL | Baseline rilis awal modul IM Digital pada portal terintegrasi UPMS. | Tidak | `im-v1.0.0` |
