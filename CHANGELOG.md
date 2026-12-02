# Changelog

| Versi | Tanggal | Tiket Jira | Modul | Ringkasan Perubahan | Migrasi DB | Rollback Tag |
|---|---|---|---|---|---|---|
| v1.2.0 | 2026-12-02 | UPMS-34, UPMS-35, UPMS-36 | SMS | Menyeragamkan tampilan nilai `Overhoul` pada Riwayat Stock Out, memperbaiki lookup/scan barcode di Stock In & Stock Out agar case-insensitive dan toleran karakter pemisah via `SparepartService` + anti-submit `Enter` scanner, serta menghadirkan all-column multi-term search (`SearchHelper`) beserta kotak pencarian Riwayat Stock In/Out dan Approvals Queue di seluruh 8 menu SMS. | Tidak | `v1.2.0` |
| v1.1.0 | 2026-12-02 | UPMS-29, UPMS-33 | SMS | Mewajibkan input PU/PO Number, Harga Beli Satuan, dan Budget Code (terhubung dan tersinkronisasi dua arah dengan Sparepart Catalog `Master_Data`) pada form Stock In (`BarangMasuk`), menambahkan kolom `budget_code` pada `Barang_Masuk`, serta menghapus tombol Return di Stock In sehingga Return transaksi hanya dilakukan via Transaction Logs (`History`). | Ya | `v1.1.0` |
| v1.0.0 | 2026-12-01 | - | Platform | Baseline rilis awal portal terintegrasi UPMS (SMS, IM Digital, STP Yasulor). | Tidak | `v1.0.0` |
