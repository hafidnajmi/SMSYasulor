using Npgsql;
using Stp.Core.Collaboration;
using Stp.Core.Storage;

namespace Stp.Postgres;

/// <summary>
/// Penyimpanan PostgreSQL ternormalisasi di schema "stp" (tanpa blob JSON untuk data).
/// Semua dataset disimpan di tabel relasional per kind dengan FK ke stp.datasets(id).
/// </summary>
public sealed class PostgresStpStore : IStpStore
{
    private readonly string _connectionString;
    private readonly NpgsqlDataSource _db;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile bool _initialized;

    public PostgresStpStore(string connectionString)
    {
        _connectionString = connectionString;
        _db = NpgsqlDataSource.Create(connectionString);
    }

    private async Task EnsureDatabaseExistsAsync(CancellationToken ct)
    {
        try
        {
            var csb = new NpgsqlConnectionStringBuilder(_connectionString);
            var targetDb = csb.Database;
            if (string.IsNullOrWhiteSpace(targetDb) || string.Equals(targetDb, "postgres", StringComparison.OrdinalIgnoreCase))
                return;

            csb.Database = "postgres";
            await using var masterConn = new NpgsqlConnection(csb.ConnectionString);
            await masterConn.OpenAsync(ct);

            await using var checkCmd = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = $1", masterConn);
            checkCmd.Parameters.AddWithValue(targetDb);
            var exists = await checkCmd.ExecuteScalarAsync(ct);
            if (exists is null)
            {
                var safeDbName = targetDb.Replace("\"", "\"\"");
                await using var createCmd = new NpgsqlCommand($"CREATE DATABASE \"{safeDbName}\"", masterConn);
                await createCmd.ExecuteNonQueryAsync(ct);
            }
        }
        catch (PostgresException ex) when (ex.SqlState == "42P04")
        {
            // Database already created concurrently
        }
        catch
        {
            // Ignore if user lacks permission on 'postgres' DB; InitializeAsync will still validate target DB directly
        }
    }

    public async Task EnsureInitializedAsync(CancellationToken ct = default)
    {
        if (_initialized) return;
        await InitializeAsync(ct);
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized) return;
        await _initLock.WaitAsync(ct);
        try
        {
            if (_initialized) return;
            await EnsureDatabaseExistsAsync(ct);

            const string sql = """
            CREATE SCHEMA IF NOT EXISTS stp;

            CREATE TABLE IF NOT EXISTS stp.users (
                username        text        PRIMARY KEY,
                display_name    text        NOT NULL,
                role            text        NOT NULL,
                password_hash   text        NOT NULL,
                active          boolean     NOT NULL DEFAULT true,
                created_at_utc  timestamptz NOT NULL DEFAULT now()
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ux_users_username_lower ON stp.users (lower(username));

            CREATE TABLE IF NOT EXISTS stp.datasets (
                id              bigserial   PRIMARY KEY,
                kind            text        NOT NULL,
                period          text        NOT NULL,
                file_name       text        NOT NULL,
                uploaded_by     text        NOT NULL,
                uploaded_at_utc timestamptz NOT NULL DEFAULT now(),
                row_count       integer     NOT NULL CHECK (row_count >= 0),
                note            text
            );
            ALTER TABLE stp.datasets DROP COLUMN IF EXISTS payload;
            CREATE INDEX IF NOT EXISTS ix_datasets_kind_period ON stp.datasets (kind, period, uploaded_at_utc DESC, id DESC);
            CREATE INDEX IF NOT EXISTS ix_datasets_uploaded_at ON stp.datasets (uploaded_at_utc DESC);

            CREATE TABLE IF NOT EXISTS stp.feedback (
                id               bigserial   PRIMARY KEY,
                created_at_utc   timestamptz NOT NULL DEFAULT now(),
                author           text        NOT NULL DEFAULT '',
                author_name      text        NOT NULL DEFAULT '',
                author_role      text        NOT NULL DEFAULT '',
                type             text        NOT NULL DEFAULT 'comment',
                reason           text        NOT NULL DEFAULT '',
                order_number     text,
                material         text,
                line             text,
                message          text        NOT NULL DEFAULT '',
                eta_date         date,
                eta_qty          double precision,
                down_date        date,
                down_shifts      integer,
                status           text        NOT NULL,
                response         text,
                responded_by     text,
                responded_at_utc timestamptz
            );
            ALTER TABLE stp.feedback DROP COLUMN IF EXISTS data;
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS author text NOT NULL DEFAULT '';
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS author_name text NOT NULL DEFAULT '';
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS author_role text NOT NULL DEFAULT '';
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS type text NOT NULL DEFAULT 'comment';
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS reason text NOT NULL DEFAULT '';
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS order_number text;
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS material text;
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS line text;
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS message text NOT NULL DEFAULT '';
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS eta_date date;
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS eta_qty double precision;
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS down_date date;
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS down_shifts integer;
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS response text;
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS responded_by text;
            ALTER TABLE stp.feedback ADD COLUMN IF NOT EXISTS responded_at_utc timestamptz;
            CREATE INDEX IF NOT EXISTS ix_feedback_created ON stp.feedback (created_at_utc DESC);
            CREATE INDEX IF NOT EXISTS ix_feedback_status ON stp.feedback (status, created_at_utc DESC);

            CREATE TABLE IF NOT EXISTS stp.notifications (
                id              bigserial   PRIMARY KEY,
                created_at_utc  timestamptz NOT NULL DEFAULT now(),
                recipient       text        NOT NULL,
                title           text        NOT NULL,
                body            text        NOT NULL,
                link            text,
                read_by         text[]      NOT NULL DEFAULT '{}'
            );
            CREATE INDEX IF NOT EXISTS ix_notifications_recipient ON stp.notifications (recipient, id DESC);
            CREATE INDEX IF NOT EXISTS ix_notifications_recipient_lower ON stp.notifications (lower(recipient), id DESC);

            CREATE TABLE IF NOT EXISTS stp.plan_rows (
                dataset_id        bigint           NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no            integer          NOT NULL,
                production_unit   text             NOT NULL,
                resource_code     text             NOT NULL,
                line              text             NOT NULL,
                material_code     text             NOT NULL,
                description       text             NOT NULL,
                industrial_format text             NOT NULL,
                eqv               double precision NOT NULL,
                cat_line          text             NOT NULL,
                plan_m0           double precision NOT NULL,
                plan_m1           double precision NOT NULL,
                plan_m2           double precision NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );
            CREATE INDEX IF NOT EXISTS ix_plan_rows_material ON stp.plan_rows (dataset_id, material_code);

            CREATE TABLE IF NOT EXISTS stp.mb51_rows (
                dataset_id        bigint           NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no            integer          NOT NULL,
                material          text             NOT NULL,
                description       text             NOT NULL,
                quantity          double precision NOT NULL,
                movement_type     text             NOT NULL,
                posting_date      date             NOT NULL,
                time_of_entry     time,
                order_no          text             NOT NULL,
                storage_location  text             NOT NULL,
                material_document text             NOT NULL,
                material_doc_item text             NOT NULL,
                entry_date        date,
                PRIMARY KEY (dataset_id, row_no)
            );
            CREATE INDEX IF NOT EXISTS ix_mb51_rows_material ON stp.mb51_rows (dataset_id, material);
            CREATE INDEX IF NOT EXISTS ix_mb51_rows_order ON stp.mb51_rows (dataset_id, order_no);

            CREATE TABLE IF NOT EXISTS stp.calendar_days (
                dataset_id  bigint  NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no      integer NOT NULL,
                cal_date    date    NOT NULL,
                status      text    NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );

            CREATE TABLE IF NOT EXISTS stp.overtime_days (
                dataset_id    bigint  NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no        integer NOT NULL,
                overtime_date date    NOT NULL,
                line          text    NOT NULL,
                shifts        integer NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );

            CREATE TABLE IF NOT EXISTS stp.vup_prod_rows (
                dataset_id  bigint  NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no      integer NOT NULL,
                order_no    text    NOT NULL,
                line        text    NOT NULL,
                product     text    NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );
            CREATE INDEX IF NOT EXISTS ix_vup_prod_order ON stp.vup_prod_rows (dataset_id, order_no);

            CREATE TABLE IF NOT EXISTS stp.mitrapak_pos (
                dataset_id    bigint           NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no        integer          NOT NULL,
                vendor        text             NOT NULL,
                po_number     text             NOT NULL,
                material      text             NOT NULL,
                description   text             NOT NULL,
                order_qty     double precision NOT NULL,
                delivery_date date             NOT NULL,
                open_qty      double precision NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );
            CREATE INDEX IF NOT EXISTS ix_mitrapak_pos_material ON stp.mitrapak_pos (dataset_id, material);

            CREATE TABLE IF NOT EXISTS stp.bom_lines (
                dataset_id         bigint           NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no             integer          NOT NULL,
                header             text             NOT NULL,
                header_description text             NOT NULL,
                alternative        text             NOT NULL,
                base_qty           double precision NOT NULL,
                item               text             NOT NULL,
                item_description   text             NOT NULL,
                qty                double precision NOT NULL,
                unit               text             NOT NULL,
                item_type          text             NOT NULL,
                loss_pct           double precision NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );
            CREATE INDEX IF NOT EXISTS ix_bom_lines_header ON stp.bom_lines (dataset_id, header);
            CREATE INDEX IF NOT EXISTS ix_bom_lines_item ON stp.bom_lines (dataset_id, item);

            CREATE TABLE IF NOT EXISTS stp.format_items (
                dataset_id  bigint           NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no      integer          NOT NULL,
                item        text             NOT NULL,
                line        text             NOT NULL,
                format_name text             NOT NULL,
                format_code text             NOT NULL,
                eqv         double precision NOT NULL,
                mod         double precision NOT NULL,
                speed       double precision NOT NULL,
                eem         double precision NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );

            CREATE TABLE IF NOT EXISTS stp.format_monthly (
                dataset_id  bigint           NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no      integer          NOT NULL,
                format_code text             NOT NULL,
                period_ym   text             NOT NULL,
                mod         double precision NOT NULL,
                speed       double precision NOT NULL,
                eem         double precision NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );

            CREATE TABLE IF NOT EXISTS stp.pm_schedule_entries (
                dataset_id  bigint  NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no      integer NOT NULL,
                pm_date     date    NOT NULL,
                area        text    NOT NULL,
                sms_line    text    NOT NULL,
                line        text    NOT NULL,
                machine     text    NOT NULL,
                status_code text    NOT NULL,
                status_text text    NOT NULL,
                technician  text    NOT NULL,
                note        text    NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );

            CREATE TABLE IF NOT EXISTS stp.feas_weeks (
                dataset_id bigint  NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                week_idx   integer NOT NULL,
                label      text    NOT NULL,
                start_date date    NOT NULL,
                PRIMARY KEY (dataset_id, week_idx)
            );

            CREATE TABLE IF NOT EXISTS stp.feas_groups (
                id                 bigserial          PRIMARY KEY,
                dataset_id         bigint             NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no             integer            NOT NULL,
                material           text               NOT NULL,
                description        text               NOT NULL,
                line               text               NOT NULL,
                production_version text               NOT NULL,
                plan_weeks         double precision[] NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_feas_groups_dataset ON stp.feas_groups (dataset_id, row_no);

            CREATE TABLE IF NOT EXISTS stp.feas_components (
                dataset_id      bigint             NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                group_id        bigint             NOT NULL REFERENCES stp.feas_groups(id) ON DELETE CASCADE,
                comp_idx        integer            NOT NULL,
                code            text               NOT NULL,
                description     text               NOT NULL,
                vendor          text               NOT NULL,
                sap_status_icon text               NOT NULL,
                sap_projection  double precision[] NOT NULL,
                PRIMARY KEY (group_id, comp_idx)
            );
            CREATE INDEX IF NOT EXISTS ix_feas_components_dataset ON stp.feas_components (dataset_id, code);

            CREATE TABLE IF NOT EXISTS stp.ppds_orders (
                dataset_id   bigint           NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no       integer          NOT NULL,
                resource     text             NOT NULL,
                start_at     timestamp        NOT NULL,
                end_at       timestamp        NOT NULL,
                order_number text             NOT NULL,
                product      text             NOT NULL,
                description  text             NOT NULL,
                quantity     double precision NOT NULL,
                unit         text             NOT NULL,
                released     boolean          NOT NULL,
                fixed        boolean          NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );
            CREATE INDEX IF NOT EXISTS ix_ppds_orders_order ON stp.ppds_orders (dataset_id, order_number);
            CREATE INDEX IF NOT EXISTS ix_ppds_orders_product ON stp.ppds_orders (dataset_id, product);

            CREATE TABLE IF NOT EXISTS stp.stock_items (
                dataset_id         bigint           NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no             integer          NOT NULL,
                material           text             NOT NULL,
                description        text             NOT NULL,
                material_type      text             NOT NULL,
                unrestricted       double precision NOT NULL,
                quality_inspection double precision NOT NULL,
                blocked            double precision NOT NULL,
                restricted         double precision NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );
            CREATE INDEX IF NOT EXISTS ix_stock_items_material ON stp.stock_items (dataset_id, material);

            CREATE TABLE IF NOT EXISTS stp.pm_exceptions (
                dataset_id bigint  NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no     integer NOT NULL,
                component  text    NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );

            CREATE TABLE IF NOT EXISTS stp.procockpit_items (
                dataset_id     bigint           NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no         integer          NOT NULL,
                material       text             NOT NULL,
                description    text             NOT NULL,
                vendor         text             NOT NULL,
                mrp_group      text             NOT NULL,
                stock_ok       double precision NOT NULL,
                supplier_stock double precision NOT NULL,
                lead_time_days double precision NOT NULL,
                rounding_value double precision NOT NULL,
                min_order_qty  double precision NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );
            CREATE INDEX IF NOT EXISTS ix_procockpit_material ON stp.procockpit_items (dataset_id, material);

            CREATE TABLE IF NOT EXISTS stp.procockpit_buckets (
                dataset_id  bigint           NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                item_row_no integer          NOT NULL,
                bucket_type text             NOT NULL,
                week_label  text             NOT NULL,
                qty         double precision NOT NULL,
                PRIMARY KEY (dataset_id, item_row_no, bucket_type, week_label)
            );

            CREATE TABLE IF NOT EXISTS stp.process_plan_entries (
                dataset_id      bigint           NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no          integer          NOT NULL,
                plan_date       date             NOT NULL,
                skid            text             NOT NULL,
                row_in_skid     integer          NOT NULL,
                bulk            text             NOT NULL,
                description     text             NOT NULL,
                qty_kg          double precision NOT NULL,
                order_no        text             NOT NULL,
                shifts_assigned integer[]        NOT NULL,
                done            boolean          NOT NULL,
                ready_at        timestamp        NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );

            CREATE TABLE IF NOT EXISTS stp.call_off_records (
                dataset_id     bigint           NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                row_no         integer          NOT NULL,
                record_id      text             NOT NULL,
                material       text             NOT NULL,
                request_date   date             NOT NULL,
                arrival_date   date             NOT NULL,
                qty_kg         double precision NOT NULL,
                reference      text             NOT NULL,
                note           text             NOT NULL,
                status         text             NOT NULL,
                created_by     text             NOT NULL,
                created_at_utc timestamptz      NOT NULL,
                PRIMARY KEY (dataset_id, row_no)
            );

            CREATE TABLE IF NOT EXISTS stp.call_off_settings (
                dataset_id       bigint  PRIMARY KEY REFERENCES stp.datasets(id) ON DELETE CASCADE,
                lead_days        integer NOT NULL,
                buffer_days      integer NOT NULL,
                keep_tank_full   boolean NOT NULL,
                extend_with_ppds boolean NOT NULL,
                materials        text[]  NOT NULL
            );

            CREATE TABLE IF NOT EXISTS stp.call_off_material_settings (
                dataset_id  bigint           NOT NULL REFERENCES stp.datasets(id) ON DELETE CASCADE,
                material    text             NOT NULL,
                safety_kg   double precision,
                rounding_kg double precision,
                tank_kg     double precision,
                PRIMARY KEY (dataset_id, material)
            );
            """;
        await using var cmd = _db.CreateCommand(sql);
        cmd.CommandTimeout = 60;
        await cmd.ExecuteNonQueryAsync(ct);
        _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<long> SaveDatasetAsync(DatasetInfo info, string payloadJson, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO stp.datasets (kind, period, file_name, uploaded_by, uploaded_at_utc, row_count, note)
            VALUES ($1, $2, $3, $4, $5, $6, $7) RETURNING id
            """, conn, tx);
        cmd.CommandTimeout = 120;
        cmd.Parameters.AddWithValue(info.Kind);
        cmd.Parameters.AddWithValue(info.Period);
        cmd.Parameters.AddWithValue(info.FileName);
        cmd.Parameters.AddWithValue(info.UploadedBy);
        cmd.Parameters.AddWithValue(DateTime.SpecifyKind(info.UploadedAtUtc, DateTimeKind.Utc));
        cmd.Parameters.AddWithValue(info.RowCount);
        cmd.Parameters.AddWithValue((object?)info.Note ?? DBNull.Value);
        info.Id = (long)(await cmd.ExecuteScalarAsync(ct))!;

        await PostgresDatasetCodec.SaveAsync(conn, tx, info.Id, info.Kind, payloadJson, ct);
        await tx.CommitAsync(ct);
        return info.Id;
    }

    private const string InfoCols = "id, kind, period, file_name, uploaded_by, uploaded_at_utc, row_count, note";

    private static DatasetInfo ReadInfo(NpgsqlDataReader r) => new()
    {
        Id = r.GetInt64(0), Kind = r.GetString(1), Period = r.GetString(2), FileName = r.GetString(3),
        UploadedBy = r.GetString(4), UploadedAtUtc = r.GetDateTime(5), RowCount = r.GetInt32(6),
        Note = r.IsDBNull(7) ? null : r.GetString(7)
    };

    public async Task<DatasetInfo?> GetLatestAsync(string kind, string period, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(
            $"SELECT {InfoCols} FROM stp.datasets WHERE kind = $1 AND period = $2 ORDER BY uploaded_at_utc DESC, id DESC LIMIT 1");
        cmd.Parameters.AddWithValue(kind);
        cmd.Parameters.AddWithValue(period);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadInfo(r) : null;
    }

    public async Task<string?> GetPayloadAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var kindCmd = new NpgsqlCommand("SELECT kind FROM stp.datasets WHERE id = $1", conn);
        kindCmd.Parameters.AddWithValue(id);
        var kind = (string?)await kindCmd.ExecuteScalarAsync(ct);
        return kind is null ? null : await PostgresDatasetCodec.LoadJsonAsync(conn, id, kind, ct);
    }

    public async Task<IReadOnlyList<DatasetInfo>> ListDatasetsAsync(int take = 50, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        await using var cmd = _db.CreateCommand($"SELECT {InfoCols} FROM stp.datasets ORDER BY uploaded_at_utc DESC LIMIT $1");
        cmd.Parameters.AddWithValue(take);
        var list = new List<DatasetInfo>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadInfo(r));
        return list;
    }

    public async Task<IReadOnlyList<string>> ListPeriodsAsync(string kind, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("SELECT DISTINCT period FROM stp.datasets WHERE kind = $1 ORDER BY period DESC");
        cmd.Parameters.AddWithValue(kind);
        var list = new List<string>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
        return list;
    }

    public async Task<int> DeleteDatasetsOlderThanAsync(DateTime utc, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("""
            DELETE FROM stp.datasets d
            WHERE d.uploaded_at_utc < $1
              AND d.id <> (SELECT x.id FROM stp.datasets x WHERE x.kind = d.kind AND x.period = d.period
                           ORDER BY x.uploaded_at_utc DESC, x.id DESC LIMIT 1)
            """);
        cmd.Parameters.AddWithValue(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    private const string UserCols = "username, display_name, role, password_hash, active, created_at_utc";

    private static UserAccount ReadUser(NpgsqlDataReader r) => new()
    {
        Username = r.GetString(0), DisplayName = r.GetString(1), Role = r.GetString(2),
        PasswordHash = r.GetString(3), Active = r.GetBoolean(4), CreatedAtUtc = r.GetDateTime(5)
    };

    public async Task<UserAccount?> GetUserAsync(string username, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand($"SELECT {UserCols} FROM stp.users WHERE lower(username) = lower($1)");
        cmd.Parameters.AddWithValue(username);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadUser(r) : null;
    }

    public async Task<IReadOnlyList<UserAccount>> ListUsersAsync(CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand($"SELECT {UserCols} FROM stp.users ORDER BY username");
        var list = new List<UserAccount>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadUser(r));
        return list;
    }

    public async Task UpsertUserAsync(UserAccount u, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("""
            INSERT INTO stp.users (username, display_name, role, password_hash, active, created_at_utc)
            VALUES ($1, $2, $3, $4, $5, $6)
            ON CONFLICT (username) DO UPDATE SET display_name = EXCLUDED.display_name, role = EXCLUDED.role,
                password_hash = EXCLUDED.password_hash, active = EXCLUDED.active
            """);
        cmd.Parameters.AddWithValue(u.Username);
        cmd.Parameters.AddWithValue(u.DisplayName);
        cmd.Parameters.AddWithValue(u.Role);
        cmd.Parameters.AddWithValue(u.PasswordHash);
        cmd.Parameters.AddWithValue(u.Active);
        cmd.Parameters.AddWithValue(DateTime.SpecifyKind(u.CreatedAtUtc == default ? DateTime.UtcNow : u.CreatedAtUtc, DateTimeKind.Utc));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private const string FeedbackCols =
        "id, created_at_utc, author, author_name, author_role, type, reason, order_number, material, line, message, " +
        "eta_date, eta_qty, down_date, down_shifts, status, response, responded_by, responded_at_utc";

    private static FeedbackItem ReadFeedback(NpgsqlDataReader r) => new()
    {
        Id = r.GetInt64(0),
        CreatedAtUtc = r.GetDateTime(1),
        Author = r.GetString(2),
        AuthorName = r.GetString(3),
        AuthorRole = r.GetString(4),
        Type = r.GetString(5),
        Reason = r.GetString(6),
        OrderNumber = r.IsDBNull(7) ? null : r.GetString(7),
        Material = r.IsDBNull(8) ? null : r.GetString(8),
        Line = r.IsDBNull(9) ? null : r.GetString(9),
        Message = r.GetString(10),
        EtaDate = r.IsDBNull(11) ? null : r.GetFieldValue<DateOnly>(11),
        EtaQty = r.IsDBNull(12) ? null : r.GetDouble(12),
        DownDate = r.IsDBNull(13) ? null : r.GetFieldValue<DateOnly>(13),
        DownShifts = r.IsDBNull(14) ? null : r.GetInt32(14),
        Status = r.GetString(15),
        Response = r.IsDBNull(16) ? null : r.GetString(16),
        RespondedBy = r.IsDBNull(17) ? null : r.GetString(17),
        RespondedAtUtc = r.IsDBNull(18) ? null : r.GetDateTime(18)
    };

    public async Task<long> SaveFeedbackAsync(FeedbackItem item, CancellationToken ct = default)
    {
        if (item.Id == 0)
        {
            await using var ins = _db.CreateCommand("""
                INSERT INTO stp.feedback (
                    created_at_utc, author, author_name, author_role, type, reason, order_number, material, line,
                    message, eta_date, eta_qty, down_date, down_shifts, status, response, responded_by, responded_at_utc)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18)
                RETURNING id
                """);
            BindFeedbackParams(ins, item);
            item.Id = (long)(await ins.ExecuteScalarAsync(ct))!;
            return item.Id;
        }

        await using var upd = _db.CreateCommand("""
            UPDATE stp.feedback SET
                created_at_utc = $2, author = $3, author_name = $4, author_role = $5, type = $6, reason = $7,
                order_number = $8, material = $9, line = $10, message = $11, eta_date = $12, eta_qty = $13,
                down_date = $14, down_shifts = $15, status = $16, response = $17, responded_by = $18, responded_at_utc = $19
            WHERE id = $1
            """);
        upd.Parameters.AddWithValue(item.Id);
        BindFeedbackParams(upd, item);
        await upd.ExecuteNonQueryAsync(ct);
        return item.Id;
    }

    private static void BindFeedbackParams(NpgsqlCommand cmd, FeedbackItem item)
    {
        cmd.Parameters.AddWithValue(DateTime.SpecifyKind(item.CreatedAtUtc == default ? DateTime.UtcNow : item.CreatedAtUtc, DateTimeKind.Utc));
        cmd.Parameters.AddWithValue(item.Author);
        cmd.Parameters.AddWithValue(item.AuthorName);
        cmd.Parameters.AddWithValue(item.AuthorRole);
        cmd.Parameters.AddWithValue(item.Type);
        cmd.Parameters.AddWithValue(item.Reason);
        cmd.Parameters.AddWithValue((object?)item.OrderNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)item.Material ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)item.Line ?? DBNull.Value);
        cmd.Parameters.AddWithValue(item.Message);
        cmd.Parameters.AddWithValue(item.EtaDate.HasValue ? item.EtaDate.Value : DBNull.Value);
        cmd.Parameters.AddWithValue(item.EtaQty.HasValue ? item.EtaQty.Value : DBNull.Value);
        cmd.Parameters.AddWithValue(item.DownDate.HasValue ? item.DownDate.Value : DBNull.Value);
        cmd.Parameters.AddWithValue(item.DownShifts.HasValue ? item.DownShifts.Value : DBNull.Value);
        cmd.Parameters.AddWithValue(item.Status);
        cmd.Parameters.AddWithValue((object?)item.Response ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)item.RespondedBy ?? DBNull.Value);
        cmd.Parameters.AddWithValue(item.RespondedAtUtc.HasValue ? DateTime.SpecifyKind(item.RespondedAtUtc.Value, DateTimeKind.Utc) : DBNull.Value);
    }

    public async Task<FeedbackItem?> GetFeedbackAsync(long id, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand($"SELECT {FeedbackCols} FROM stp.feedback WHERE id = $1");
        cmd.Parameters.AddWithValue(id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadFeedback(r) : null;
    }

    public async Task<IReadOnlyList<FeedbackItem>> ListFeedbackAsync(int take = 300, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand($"SELECT {FeedbackCols} FROM stp.feedback ORDER BY created_at_utc DESC LIMIT $1");
        cmd.Parameters.AddWithValue(take);
        var list = new List<FeedbackItem>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadFeedback(r));
        return list;
    }

    public async Task AddNotificationAsync(Notification n, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(
            "INSERT INTO stp.notifications (created_at_utc, recipient, title, body, link) VALUES ($1, $2, $3, $4, $5) RETURNING id");
        cmd.Parameters.AddWithValue(DateTime.SpecifyKind(n.CreatedAtUtc, DateTimeKind.Utc));
        cmd.Parameters.AddWithValue(n.Recipient);
        cmd.Parameters.AddWithValue(n.Title);
        cmd.Parameters.AddWithValue(n.Body);
        cmd.Parameters.AddWithValue((object?)n.Link ?? DBNull.Value);
        n.Id = (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    public async Task<IReadOnlyList<Notification>> ListNotificationsAsync(string user, string role, int take = 50, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("""
            SELECT id, created_at_utc, recipient, title, body, link, read_by FROM stp.notifications
            WHERE lower(recipient) = lower($1) OR recipient = $2 ORDER BY id DESC LIMIT $3
            """);
        cmd.Parameters.AddWithValue(user);
        cmd.Parameters.AddWithValue(Notification.ForRole(role));
        cmd.Parameters.AddWithValue(take);
        var list = new List<Notification>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new Notification
            {
                Id = r.GetInt64(0), CreatedAtUtc = r.GetDateTime(1), Recipient = r.GetString(2), Title = r.GetString(3),
                Body = r.GetString(4), Link = r.IsDBNull(5) ? null : r.GetString(5), ReadBy = r.GetFieldValue<string[]>(6).ToList()
            });
        return list;
    }

    public async Task MarkNotificationsReadAsync(string user, string role, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("""
            UPDATE stp.notifications SET read_by = array_append(read_by, $1)
            WHERE (lower(recipient) = lower($1) OR recipient = $2) AND NOT ($1 = ANY(read_by))
            """);
        cmd.Parameters.AddWithValue(user);
        cmd.Parameters.AddWithValue(Notification.ForRole(role));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> CountUsersAsync(CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("SELECT count(*) FROM stp.users");
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }
}
