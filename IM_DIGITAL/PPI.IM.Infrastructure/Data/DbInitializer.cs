using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Dapper;
using PPI.IM.Infrastructure.Storage;
using Serilog;

namespace PPI.IM.Infrastructure.Data
{
    public class DbInitializer
    {
        private readonly DbConnectionFactory _dbFactory;
        private readonly SpecPdfStorageService _pdfStorage;

        public DbInitializer(DbConnectionFactory dbFactory, SpecPdfStorageService pdfStorage)
        {
            _dbFactory = dbFactory;
            _pdfStorage = pdfStorage;
        }

        public static string HashPassword(string password)
        {
            return PasswordSecurityHelper.HashPassword(password);
        }

        public async Task EnsureDatabaseExistsAsync()
        {
            try
            {
                using var masterConn = _dbFactory.CreateMasterConnection();
                await masterConn.OpenAsync();
                var exists = await masterConn.ExecuteScalarAsync<int>(
                    "SELECT 1 FROM pg_database WHERE datname = @DbName;",
                    new { DbName = _dbFactory.DatabaseName });
                if (exists != 1)
                {
                    await masterConn.ExecuteAsync($"CREATE DATABASE \"{_dbFactory.DatabaseName}\";");
                    Log.Information("[DB] Database '{DbName}' dipastikan siap di PostgreSQL.", _dbFactory.DatabaseName);
                }
            }
            catch (Exception ex)
            {
                Log.Debug("[DB] EnsureDatabaseExistsAsync notice: {Msg}", ex.Message);
            }
        }

        public async Task InitializeAsync()
        {
            try
            {
                await EnsureDatabaseExistsAsync();
            }
            catch { }

            Log.Information("[DB] Checking and verifying PostgreSQL database schema...");

            try
            {
                using var conn = await _dbFactory.OpenConnectionWithRetryAsync();

                // Ensure column length supports PBKDF2 hash
                try
                {
                    await conn.ExecuteAsync("ALTER TABLE ppi_users ALTER COLUMN password TYPE VARCHAR(255);");
                }
                catch { }

                // Ensure GETDATE() and DATALENGTH() compatibility functions
                await conn.ExecuteAsync(@"
                CREATE OR REPLACE FUNCTION GETDATE() RETURNS timestamp AS $$
                BEGIN
                    RETURN CURRENT_TIMESTAMP;
                END;
                $$ LANGUAGE plpgsql;

                CREATE OR REPLACE FUNCTION DATALENGTH(b bytea) RETURNS integer AS $$
                BEGIN
                    RETURN octet_length(b);
                END;
                $$ LANGUAGE plpgsql;

                CREATE OR REPLACE FUNCTION DATALENGTH(t text) RETURNS integer AS $$
                BEGIN
                    RETURN octet_length(t);
                END;
                $$ LANGUAGE plpgsql;");

                // Ensure default admin exists
                await conn.ExecuteAsync(@"
                INSERT INTO ppi_users (
                    username, password, full_name, nik, role, is_active,
                    launch_co, up, pole, msc_adm, iq, up_filling_spv, up_filling_manager,
                    packaging_pole, qa_lab, lihat_im, histori_pengisian, settings, input_spec_code, spec_code_pdf
                ) VALUES (
                    'admin', 
                    '8c6976e5b5410415bde908bd4dee15dfb167a9c873fc4bb8a81f6f2ab448a918', 
                    'System Administrator', 
                    '000000', 
                    'ADMIN', 
                    1,
                    1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1
                )
                ON CONFLICT (username) DO NOTHING;");

                Log.Information("[DB] PostgreSQL database schema & default admin verified.");

                // Ensure enterprise PDF metadata columns exist on ppi_spec_code_masters & migrate any legacy Base64 PDFs to disk storage
                try
                {
                    await conn.ExecuteAsync(@"
                        ALTER TABLE ppi_spec_code_masters ADD COLUMN IF NOT EXISTS pallet_pdf_path VARCHAR(500);
                        ALTER TABLE ppi_spec_code_masters ADD COLUMN IF NOT EXISTS pallet_pdf_size BIGINT;
                        ALTER TABLE ppi_spec_code_masters ADD COLUMN IF NOT EXISTS pallet_pdf_sha256 VARCHAR(64);
                        ALTER TABLE ppi_spec_code_masters ADD COLUMN IF NOT EXISTS fg_spec_pdf_path VARCHAR(500);
                        ALTER TABLE ppi_spec_code_masters ADD COLUMN IF NOT EXISTS fg_spec_pdf_size BIGINT;
                        ALTER TABLE ppi_spec_code_masters ADD COLUMN IF NOT EXISTS fg_spec_pdf_sha256 VARCHAR(64);
                    ");

                    await MigrateLegacySpecCodeBase64PdfsAsync(conn);
                }
                catch (Exception migEx)
                {
                    Log.Warning(migEx, "[DB] SpecCode PDF schema/migration warning: {Msg}", migEx.Message);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[DB] Database initialization warning: {Msg}", ex.Message);
            }
        }

        private class LegacySpecPdfRow
        {
            public int Id { get; set; }
            public string SpecCode { get; set; } = string.Empty;
            public string? PalletPdfName { get; set; }
            public string? PalletPdfData { get; set; }
            public string? PalletPdfPath { get; set; }
            public string? FgSpecPdfName { get; set; }
            public string? FgSpecPdfData { get; set; }
            public string? FgSpecPdfPath { get; set; }
        }

        private async Task MigrateLegacySpecCodeBase64PdfsAsync(System.Data.IDbConnection conn)
        {
            const string findSql = @"
                SELECT id, spec_code AS SpecCode,
                       pallet_pdf_name AS PalletPdfName, pallet_pdf_data AS PalletPdfData, pallet_pdf_path AS PalletPdfPath,
                       fg_spec_pdf_name AS FgSpecPdfName, fg_spec_pdf_data AS FgSpecPdfData, fg_spec_pdf_path AS FgSpecPdfPath
                FROM ppi_spec_code_masters
                WHERE (pallet_pdf_data IS NOT NULL AND pallet_pdf_data <> '' AND (pallet_pdf_path IS NULL OR pallet_pdf_path = ''))
                   OR (fg_spec_pdf_data IS NOT NULL AND fg_spec_pdf_data <> '' AND (fg_spec_pdf_path IS NULL OR fg_spec_pdf_path = ''));";

            var legacyRows = await conn.QueryAsync<LegacySpecPdfRow>(findSql);
            foreach (var row in legacyRows)
            {
                if (!string.IsNullOrWhiteSpace(row.PalletPdfData) && string.IsNullOrWhiteSpace(row.PalletPdfPath))
                {
                    try
                    {
                        var stored = await _pdfStorage.SaveFromDataUriAsync(row.PalletPdfData, row.PalletPdfName, row.SpecCode, "pallet");
                        if (stored != null)
                        {
                            await conn.ExecuteAsync(@"
                                UPDATE ppi_spec_code_masters
                                SET pallet_pdf_name = @Name,
                                    pallet_pdf_path = @Path,
                                    pallet_pdf_size = @Size,
                                    pallet_pdf_sha256 = @Sha,
                                    pallet_pdf_data = NULL
                                WHERE id = @Id;",
                                new { Id = row.Id, Name = stored.FileName, Path = stored.RelativePath, Size = stored.FileSize, Sha = stored.Sha256Hex });
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "[SpecPdfMigration] Failed migrating Pallet PDF for SpecCode #{Id} ({Spec}).", row.Id, row.SpecCode);
                    }
                }

                if (!string.IsNullOrWhiteSpace(row.FgSpecPdfData) && string.IsNullOrWhiteSpace(row.FgSpecPdfPath))
                {
                    try
                    {
                        var stored = await _pdfStorage.SaveFromDataUriAsync(row.FgSpecPdfData, row.FgSpecPdfName, row.SpecCode, "fgSpec");
                        if (stored != null)
                        {
                            await conn.ExecuteAsync(@"
                                UPDATE ppi_spec_code_masters
                                SET fg_spec_pdf_name = @Name,
                                    fg_spec_pdf_path = @Path,
                                    fg_spec_pdf_size = @Size,
                                    fg_spec_pdf_sha256 = @Sha,
                                    fg_spec_pdf_data = NULL
                                WHERE id = @Id;",
                                new { Id = row.Id, Name = stored.FileName, Path = stored.RelativePath, Size = stored.FileSize, Sha = stored.Sha256Hex });
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "[SpecPdfMigration] Failed migrating FG Spec PDF for SpecCode #{Id} ({Spec}).", row.Id, row.SpecCode);
                    }
                }
            }
        }
    }
}
