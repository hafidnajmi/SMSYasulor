# Arsitektur Modul IM Digital — Master Spec Code & Penyimpanan PDF

## 1. Penyimpanan Dokumen PDF (`SpecPdfStorageService`)
- **Lokasi Penyimpanan Fisik:** Folder persisten terdedikasi di luar `wwwroot` (`IM_PDF_STORAGE_PATH` env var, atau `ImDigital:PdfStoragePath`, default `App_Data/im-spec-pdfs`).
- **Struktur File:** `{YYYY}/{MM}/{SPECCODE}_{pallet|fgspec}_{uuid}.pdf`
- **Validasi & Keamanan:**
  - Wajib lolos pemeriksaan magic bytes `%PDF-` dan ukuran maksimal **30 MB** per file (`64 MB` limit multipart request).
  - Nama file disanitasi, path divalidasi terhadap *path traversal*, dan checksum **SHA-256** + ukuran byte dihitung sebelum file dipindahkan secara atomik ke lokasi final.
  - File fisik lama otomatis dihapus ketika file diganti, dihapus dari form, atau record Spec Code dihapus (`DELETE /api/speccode/{id}`).

## 2. Skema PostgreSQL (`IM-Digital` &rarr; `public.ppi_spec_code_masters`)
`DbInitializer` menambahkan kolom metadata berikut secara idempoten saat startup serta memigrasikan data Base64 lama (`*_pdf_data`) ke storage fisik lalu mengosongkannya (`NULL`):
- `pallet_pdf_path` (`VARCHAR(500)`), `pallet_pdf_size` (`BIGINT`), `pallet_pdf_sha256` (`VARCHAR(64)`)
- `fg_spec_pdf_path` (`VARCHAR(500)`), `fg_spec_pdf_size` (`BIGINT`), `fg_spec_pdf_sha256` (`VARCHAR(64)`)
- Unique constraint `ppi_spec_code_masters_spec_code_key` pada `spec_code`.

## 3. Endpoint API `SpecCodeController` (`/api/speccode`)
- `GET /api/speccode` &amp; `GET /api/speccode/{specCode}`: mengembalikan metadata tanpa menarik blob Base64, dilengkapi `PalletPdfUrl` dan `FgSpecPdfUrl`.
- `POST /api/speccode/save` (`multipart/form-data`): menyimpan data Spec Code dan file biner `palletPdfFile` / `fgSpecFile`.
  - **Create (`id` kosong/`null`):** menolak `spec_code` duplikat dengan **`409 Conflict`** agar data existing tidak tertimpa.
  - **Edit (`id > 0`):** menolak `spec_code` yang bentrok dengan `id` lain dengan **`409 Conflict`**.
- `POST /api/speccode`: fallback kompatibel JSON (tetap menolak duplikat `409 Conflict` dan menyimpan Base64 ke file storage bila ada).
- `GET /api/speccode/{idOrCode}/pdf/{pallet|fgSpec}?download=true|false`: men-stream `application/pdf` langsung dari `FileStream` dengan `enableRangeProcessing: true` (`HTTP 206`), `ETag` SHA-256, dan fallback sementara untuk data Base64 lama.
- `DELETE /api/speccode/{id}`: menghapus baris database beserta file PDF fisiknya di disk.

## 4. Verifikasi Password Hapus Data & Pemetaan Seksi LipEye
- **`POST /api/auth/verify-password`** (`[Authorize]` pada `AuthController` + `AuthService.VerifyUserPasswordAsync`): memvalidasi password milik `User.Identity.Name` yang sedang login (`PasswordSecurityHelper` + fallback akun SSO UPMS di `UPMS.Web`). Digunakan oleh modal konfirmasi hapus bersama (`window.imVerifyDeleteWithPassword` di `_DashboardLayout.cshtml`) dan seluruh modal hapus/batal tanda tangan di menu IM Digital.
- **Template `LipEye` (`LIP EYE MAKE UP REMOVER`):** Seksi `A.2. Appearance Assembly` berada di kolom kiri (`A.2`, diisi oleh **POLE**) dan `A.3. Appearance Packing` berada di kolom kanan (`A.3_MSC`, diisi oleh **MSC ADM**), dengan fallback baca kompatibel di `im-sheet-shared.js` dan `POLE.cshtml` untuk dokumen LipEye lama.
