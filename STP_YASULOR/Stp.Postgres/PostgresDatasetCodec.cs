using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Stp.Core.CallOff;
using Stp.Core.Capacity;
using Stp.Core.Collaboration;
using Stp.Core.Feasibility;
using Stp.Core.Models;
using Stp.Core.Realization;
using Stp.Core.Storage;

namespace Stp.Postgres;

/// <summary>
/// Menyimpan dan membaca 17 jenis dataset ke/dari tabel relasional PostgreSQL (tanpa blob JSON).
/// </summary>
internal static class PostgresDatasetCodec
{
    private static readonly JsonSerializerOptions Json = new();

    private sealed record FeasitoolPayloadDto(List<FeasWeek> Weeks, List<FeasGroup> Groups);

    public static async Task SaveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long datasetId, string kind, string payloadJson, CancellationToken ct)
    {
        switch (kind)
        {
            case DatasetKinds.Plan:
                await WriteRowsAsync(conn, "COPY stp.plan_rows (dataset_id, row_no, production_unit, resource_code, line, material_code, description, industrial_format, eqv, cat_line, plan_m0, plan_m1, plan_m2) FROM STDIN (FORMAT BINARY)",
                    Deserialize<PlanRow>(payloadJson), async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.ProductionUnit, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.ResourceCode, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Line, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.MaterialCode, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Description, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.IndustrialFormat, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Eqv, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.CatLine, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.PlanM0, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.PlanM1, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.PlanM2, NpgsqlDbType.Double, ct);
                    }, ct);
                break;

            case DatasetKinds.Mb51:
                await WriteRowsAsync(conn, "COPY stp.mb51_rows (dataset_id, row_no, material, description, quantity, movement_type, posting_date, time_of_entry, order_no, storage_location, material_document, material_doc_item, entry_date) FROM STDIN (FORMAT BINARY)",
                    Deserialize<Mb51Row>(payloadJson), async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Material, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Description, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Quantity, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.MovementType, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(DateOnly.FromDateTime(r.PostingDate), NpgsqlDbType.Date, ct);
                        if (r.TimeOfEntry is { } t)
                            await w.WriteAsync(TimeOnly.FromTimeSpan(t), NpgsqlDbType.Time, ct);
                        else
                            await w.WriteNullAsync(ct);
                        await w.WriteAsync(r.Order, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.StorageLocation, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.MaterialDocument, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.MaterialDocItem, NpgsqlDbType.Text, ct);
                        if (r.EntryDate is { } ed)
                            await w.WriteAsync(DateOnly.FromDateTime(ed), NpgsqlDbType.Date, ct);
                        else
                            await w.WriteNullAsync(ct);
                    }, ct);
                break;

            case DatasetKinds.Calendar:
                await WriteRowsAsync(conn, "COPY stp.calendar_days (dataset_id, row_no, cal_date, status) FROM STDIN (FORMAT BINARY)",
                    Deserialize<CalendarDay>(payloadJson), async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Date, NpgsqlDbType.Date, ct);
                        await w.WriteAsync(r.Status, NpgsqlDbType.Text, ct);
                    }, ct);
                break;

            case DatasetKinds.Overtime:
                await WriteRowsAsync(conn, "COPY stp.overtime_days (dataset_id, row_no, overtime_date, line, shifts) FROM STDIN (FORMAT BINARY)",
                    Deserialize<OvertimeDay>(payloadJson), async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Date, NpgsqlDbType.Date, ct);
                        await w.WriteAsync(r.Line, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Shifts, NpgsqlDbType.Integer, ct);
                    }, ct);
                break;

            case DatasetKinds.VupProd:
                await WriteRowsAsync(conn, "COPY stp.vup_prod_rows (dataset_id, row_no, order_no, line, product) FROM STDIN (FORMAT BINARY)",
                    Deserialize<VupProdRow>(payloadJson), async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Order, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Line, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Product, NpgsqlDbType.Text, ct);
                    }, ct);
                break;

            case DatasetKinds.PoMitrapak:
                await WriteRowsAsync(conn, "COPY stp.mitrapak_pos (dataset_id, row_no, vendor, po_number, material, description, order_qty, delivery_date, open_qty) FROM STDIN (FORMAT BINARY)",
                    Deserialize<MitrapakPo>(payloadJson), async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Vendor, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.PoNumber, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Material, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Description, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.OrderQty, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.DeliveryDate, NpgsqlDbType.Date, ct);
                        await w.WriteAsync(r.OpenQty, NpgsqlDbType.Double, ct);
                    }, ct);
                break;

            case DatasetKinds.Bom:
                await WriteRowsAsync(conn, "COPY stp.bom_lines (dataset_id, row_no, header, header_description, alternative, base_qty, item, item_description, qty, unit, item_type, loss_pct) FROM STDIN (FORMAT BINARY)",
                    Deserialize<BomLine>(payloadJson), async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Header, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.HeaderDescription, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Alternative, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.BaseQty, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.Item, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.ItemDescription, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Qty, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.Unit, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.ItemType, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.LossPct, NpgsqlDbType.Double, ct);
                    }, ct);
                break;

            case DatasetKinds.FormatCode:
            {
                var fc = JsonSerializer.Deserialize<FormatCodeData>(payloadJson, Json) ?? new FormatCodeData([], []);
                await WriteRowsAsync(conn, "COPY stp.format_items (dataset_id, row_no, item, line, format_name, format_code, eqv, mod, speed, eem) FROM STDIN (FORMAT BINARY)",
                    fc.Items, async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Item, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Line, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.FormatName, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.FormatCode, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Eqv, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.Mod, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.Speed, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.Eem, NpgsqlDbType.Double, ct);
                    }, ct);

                var monthlyFlat = fc.Monthly
                    .SelectMany(m => m.ByMonth.Select(kv => (m.FormatCode, Period: kv.Key, kv.Value)))
                    .GroupBy(x => (x.FormatCode, x.Period))
                    .Select(g => g.Last())
                    .ToList();
                await WriteRowsAsync(conn, "COPY stp.format_monthly (dataset_id, row_no, format_code, period_ym, mod, speed, eem) FROM STDIN (FORMAT BINARY)",
                    monthlyFlat, async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.FormatCode, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Period, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Value.Mod, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.Value.Speed, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.Value.Eem, NpgsqlDbType.Double, ct);
                    }, ct);
                break;
            }

            case DatasetKinds.PmSchedule:
                await WriteRowsAsync(conn, "COPY stp.pm_schedule_entries (dataset_id, row_no, pm_date, area, sms_line, line, machine, status_code, status_text, technician, note) FROM STDIN (FORMAT BINARY)",
                    Deserialize<PmScheduleEntry>(payloadJson), async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Date, NpgsqlDbType.Date, ct);
                        await w.WriteAsync(r.Area, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.SmsLine, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Line, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Machine, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.StatusCode, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.StatusText, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Technician, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Note, NpgsqlDbType.Text, ct);
                    }, ct);
                break;

            case DatasetKinds.Feasitool:
            {
                var fp = JsonSerializer.Deserialize<FeasitoolPayloadDto>(payloadJson, Json) ?? new FeasitoolPayloadDto([], []);
                await WriteRowsAsync(conn, "COPY stp.feas_weeks (dataset_id, week_idx, label, start_date) FROM STDIN (FORMAT BINARY)",
                    fp.Weeks, async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Label, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Start, NpgsqlDbType.Date, ct);
                    }, ct);

                var compRows = new List<(long GroupId, int CompIdx, FeasComponent Comp)>();
                for (var gIdx = 0; gIdx < fp.Groups.Count; gIdx++)
                {
                    var g = fp.Groups[gIdx];
                    await using var gCmd = new NpgsqlCommand(
                        "INSERT INTO stp.feas_groups (dataset_id, row_no, material, description, line, production_version, plan_weeks) VALUES ($1, $2, $3, $4, $5, $6, $7) RETURNING id",
                        conn, tx);
                    gCmd.Parameters.AddWithValue(datasetId);
                    gCmd.Parameters.AddWithValue(gIdx);
                    gCmd.Parameters.AddWithValue(g.Material);
                    gCmd.Parameters.AddWithValue(g.Description);
                    gCmd.Parameters.AddWithValue(g.Line);
                    gCmd.Parameters.AddWithValue(g.ProductionVersion);
                    gCmd.Parameters.Add(new NpgsqlParameter { Value = g.Plan, NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Double });
                    var groupId = (long)(await gCmd.ExecuteScalarAsync(ct))!;
                    for (var cIdx = 0; cIdx < g.Components.Count; cIdx++)
                        compRows.Add((groupId, cIdx, g.Components[cIdx]));
                }
                await WriteRowsAsync(conn, "COPY stp.feas_components (dataset_id, group_id, comp_idx, code, description, vendor, sap_status_icon, sap_projection) FROM STDIN (FORMAT BINARY)",
                    compRows, async (w, r, _) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(r.GroupId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(r.CompIdx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Comp.Code, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Comp.Description, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Comp.Vendor, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Comp.SapStatusIcon, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Comp.SapProjection, NpgsqlDbType.Array | NpgsqlDbType.Double, ct);
                    }, ct);
                break;
            }

            case DatasetKinds.Ppds:
                await WriteRowsAsync(conn, "COPY stp.ppds_orders (dataset_id, row_no, resource, start_at, end_at, order_number, product, description, quantity, unit, released, fixed) FROM STDIN (FORMAT BINARY)",
                    Deserialize<PpdsOrder>(payloadJson), async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Resource, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(DateTime.SpecifyKind(r.Start, DateTimeKind.Unspecified), NpgsqlDbType.Timestamp, ct);
                        await w.WriteAsync(DateTime.SpecifyKind(r.End, DateTimeKind.Unspecified), NpgsqlDbType.Timestamp, ct);
                        await w.WriteAsync(r.OrderNumber, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Product, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Description, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Quantity, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.Unit, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Released, NpgsqlDbType.Boolean, ct);
                        await w.WriteAsync(r.Fixed, NpgsqlDbType.Boolean, ct);
                    }, ct);
                break;

            case DatasetKinds.Stock:
                await WriteRowsAsync(conn, "COPY stp.stock_items (dataset_id, row_no, material, description, material_type, unrestricted, quality_inspection, blocked, restricted) FROM STDIN (FORMAT BINARY)",
                    Deserialize<StockItem>(payloadJson), async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Material, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Description, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.MaterialType, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Unrestricted, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.QualityInspection, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.Blocked, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.Restricted, NpgsqlDbType.Double, ct);
                    }, ct);
                break;

            case DatasetKinds.PmException:
                await WriteRowsAsync(conn, "COPY stp.pm_exceptions (dataset_id, row_no, component) FROM STDIN (FORMAT BINARY)",
                    Deserialize<string>(payloadJson), async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r, NpgsqlDbType.Text, ct);
                    }, ct);
                break;

            case DatasetKinds.Procockpit:
            {
                var items = Deserialize<ProcockpitItem>(payloadJson);
                await WriteRowsAsync(conn, "COPY stp.procockpit_items (dataset_id, row_no, material, description, vendor, mrp_group, stock_ok, supplier_stock, lead_time_days, rounding_value, min_order_qty) FROM STDIN (FORMAT BINARY)",
                    items, async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Material, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Description, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Vendor, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.MrpGroup, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.StockOk, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.SupplierStock, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.LeadTimeDays, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.RoundingValue, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.MinOrderQty, NpgsqlDbType.Double, ct);
                    }, ct);

                var buckets = new List<(int RowNo, string Type, string Week, double Qty)>();
                for (var i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    foreach (var kv in it.Projected) buckets.Add((i, "projected", kv.Key, kv.Value));
                    foreach (var kv in it.Requirements) buckets.Add((i, "requirements", kv.Key, kv.Value));
                    if (it.ScheduledLines is not null)
                        foreach (var kv in it.ScheduledLines) buckets.Add((i, "scheduled_lines", kv.Key, kv.Value));
                }
                await WriteRowsAsync(conn, "COPY stp.procockpit_buckets (dataset_id, item_row_no, bucket_type, week_label, qty) FROM STDIN (FORMAT BINARY)",
                    buckets, async (w, b, _) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(b.RowNo, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(b.Type, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(b.Week, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(b.Qty, NpgsqlDbType.Double, ct);
                    }, ct);
                break;
            }

            case DatasetKinds.ProcessPlan:
                await WriteRowsAsync(conn, "COPY stp.process_plan_entries (dataset_id, row_no, plan_date, skid, row_in_skid, bulk, description, qty_kg, order_no, shifts_assigned, done, ready_at) FROM STDIN (FORMAT BINARY)",
                    Deserialize<ProcessPlanEntry>(payloadJson), async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Date, NpgsqlDbType.Date, ct);
                        await w.WriteAsync(r.Skid, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.RowInSkid, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Bulk, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Description, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.QtyKg, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.Order, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.ShiftsAssigned, NpgsqlDbType.Array | NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Done, NpgsqlDbType.Boolean, ct);
                        await w.WriteAsync(DateTime.SpecifyKind(r.ReadyAt, DateTimeKind.Unspecified), NpgsqlDbType.Timestamp, ct);
                    }, ct);
                break;

            case DatasetKinds.CallOff:
                await WriteRowsAsync(conn, "COPY stp.call_off_records (dataset_id, row_no, record_id, material, request_date, arrival_date, qty_kg, reference, note, status, created_by, created_at_utc) FROM STDIN (FORMAT BINARY)",
                    Deserialize<CallOffRecord>(payloadJson), async (w, r, idx) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(idx, NpgsqlDbType.Integer, ct);
                        await w.WriteAsync(r.Id, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Material, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.RequestDate, NpgsqlDbType.Date, ct);
                        await w.WriteAsync(r.ArrivalDate, NpgsqlDbType.Date, ct);
                        await w.WriteAsync(r.QtyKg, NpgsqlDbType.Double, ct);
                        await w.WriteAsync(r.Reference, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Note, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.Status.ToString(), NpgsqlDbType.Text, ct);
                        await w.WriteAsync(r.CreatedBy, NpgsqlDbType.Text, ct);
                        await w.WriteAsync(DateTime.SpecifyKind(r.CreatedAtUtc, DateTimeKind.Utc), NpgsqlDbType.TimestampTz, ct);
                    }, ct);
                break;

            case DatasetKinds.CallOffSettings:
            {
                var s = JsonSerializer.Deserialize<CallOffSettings>(payloadJson, Json) ?? new CallOffSettings();
                await using var cmd = new NpgsqlCommand(
                    "INSERT INTO stp.call_off_settings (dataset_id, lead_days, buffer_days, keep_tank_full, extend_with_ppds, materials) VALUES ($1, $2, $3, $4, $5, $6)",
                    conn, tx);
                cmd.Parameters.AddWithValue(datasetId);
                cmd.Parameters.AddWithValue(s.LeadDays);
                cmd.Parameters.AddWithValue(s.BufferDays);
                cmd.Parameters.AddWithValue(s.KeepTankFull);
                cmd.Parameters.AddWithValue(s.ExtendWithPpds);
                cmd.Parameters.Add(new NpgsqlParameter { Value = s.Materials.ToArray(), NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text });
                await cmd.ExecuteNonQueryAsync(ct);

                var mats = s.Materials.Union(s.SafetyKg.Keys).Union(s.RoundingKg.Keys).Union(s.TankKg.Keys).Distinct().ToList();
                await WriteRowsAsync(conn, "COPY stp.call_off_material_settings (dataset_id, material, safety_kg, rounding_kg, tank_kg) FROM STDIN (FORMAT BINARY)",
                    mats, async (w, m, _) =>
                    {
                        await w.WriteAsync(datasetId, NpgsqlDbType.Bigint, ct);
                        await w.WriteAsync(m, NpgsqlDbType.Text, ct);
                        if (s.SafetyKg.TryGetValue(m, out var sf)) await w.WriteAsync(sf, NpgsqlDbType.Double, ct); else await w.WriteNullAsync(ct);
                        if (s.RoundingKg.TryGetValue(m, out var rd)) await w.WriteAsync(rd, NpgsqlDbType.Double, ct); else await w.WriteNullAsync(ct);
                        if (s.TankKg.TryGetValue(m, out var tk)) await w.WriteAsync(tk, NpgsqlDbType.Double, ct); else await w.WriteNullAsync(ct);
                    }, ct);
                break;
            }

            default:
                throw new NotSupportedException($"Dataset kind '{kind}' belum didukung.");
        }
    }

    public static async Task<string?> LoadJsonAsync(NpgsqlConnection conn, long datasetId, string kind, CancellationToken ct)
    {
        return kind switch
        {
            DatasetKinds.Plan => JsonSerializer.Serialize(await ReadListAsync(conn,
                "SELECT production_unit, resource_code, line, material_code, description, industrial_format, eqv, cat_line, plan_m0, plan_m1, plan_m2 FROM stp.plan_rows WHERE dataset_id = $1 ORDER BY row_no",
                datasetId, r => new PlanRow(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetDouble(6), r.GetString(7), r.GetDouble(8), r.GetDouble(9), r.GetDouble(10)), ct), Json),

            DatasetKinds.Mb51 => JsonSerializer.Serialize(await ReadListAsync(conn,
                "SELECT material, description, quantity, movement_type, posting_date, time_of_entry, order_no, storage_location, material_document, material_doc_item, entry_date FROM stp.mb51_rows WHERE dataset_id = $1 ORDER BY row_no",
                datasetId, r => new Mb51Row(
                    r.GetString(0), r.GetString(1), r.GetDouble(2), r.GetString(3),
                    r.GetFieldValue<DateOnly>(4).ToDateTime(TimeOnly.MinValue),
                    r.IsDBNull(5) ? null : r.GetFieldValue<TimeOnly>(5).ToTimeSpan(),
                    r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9),
                    r.IsDBNull(10) ? null : r.GetFieldValue<DateOnly>(10).ToDateTime(TimeOnly.MinValue)), ct), Json),

            DatasetKinds.Calendar => JsonSerializer.Serialize(await ReadListAsync(conn,
                "SELECT cal_date, status FROM stp.calendar_days WHERE dataset_id = $1 ORDER BY row_no",
                datasetId, r => new CalendarDay(r.GetFieldValue<DateOnly>(0), r.GetString(1)), ct), Json),

            DatasetKinds.Overtime => JsonSerializer.Serialize(await ReadListAsync(conn,
                "SELECT overtime_date, line, shifts FROM stp.overtime_days WHERE dataset_id = $1 ORDER BY row_no",
                datasetId, r => new OvertimeDay(r.GetFieldValue<DateOnly>(0), r.GetString(1), r.GetInt32(2)), ct), Json),

            DatasetKinds.VupProd => JsonSerializer.Serialize(await ReadListAsync(conn,
                "SELECT order_no, line, product FROM stp.vup_prod_rows WHERE dataset_id = $1 ORDER BY row_no",
                datasetId, r => new VupProdRow(r.GetString(0), r.GetString(1), r.GetString(2)), ct), Json),

            DatasetKinds.PoMitrapak => JsonSerializer.Serialize(await ReadListAsync(conn,
                "SELECT vendor, po_number, material, description, order_qty, delivery_date, open_qty FROM stp.mitrapak_pos WHERE dataset_id = $1 ORDER BY row_no",
                datasetId, r => new MitrapakPo(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetDouble(4), r.GetFieldValue<DateOnly>(5), r.GetDouble(6)), ct), Json),

            DatasetKinds.Bom => JsonSerializer.Serialize(await ReadListAsync(conn,
                "SELECT header, header_description, alternative, base_qty, item, item_description, qty, unit, item_type, loss_pct FROM stp.bom_lines WHERE dataset_id = $1 ORDER BY row_no",
                datasetId, r => new BomLine(r.GetString(0), r.GetString(1), r.GetString(2), r.GetDouble(3), r.GetString(4), r.GetString(5), r.GetDouble(6), r.GetString(7), r.GetString(8), r.GetDouble(9)), ct), Json),

            DatasetKinds.FormatCode => await LoadFormatCodeJsonAsync(conn, datasetId, ct),

            DatasetKinds.PmSchedule => JsonSerializer.Serialize(await ReadListAsync(conn,
                "SELECT pm_date, area, sms_line, line, machine, status_code, status_text, technician, note FROM stp.pm_schedule_entries WHERE dataset_id = $1 ORDER BY row_no",
                datasetId, r => new PmScheduleEntry(r.GetFieldValue<DateOnly>(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8)), ct), Json),

            DatasetKinds.Feasitool => await LoadFeasitoolJsonAsync(conn, datasetId, ct),

            DatasetKinds.Ppds => JsonSerializer.Serialize(await ReadListAsync(conn,
                "SELECT resource, start_at, end_at, order_number, product, description, quantity, unit, released, fixed FROM stp.ppds_orders WHERE dataset_id = $1 ORDER BY row_no",
                datasetId, r => new PpdsOrder(r.GetString(0), r.GetDateTime(1), r.GetDateTime(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetDouble(6), r.GetString(7), r.GetBoolean(8), r.GetBoolean(9)), ct), Json),

            DatasetKinds.Stock => JsonSerializer.Serialize(await ReadListAsync(conn,
                "SELECT material, description, material_type, unrestricted, quality_inspection, blocked, restricted FROM stp.stock_items WHERE dataset_id = $1 ORDER BY row_no",
                datasetId, r => new StockItem(r.GetString(0), r.GetString(1), r.GetString(2), r.GetDouble(3), r.GetDouble(4), r.GetDouble(5), r.GetDouble(6)), ct), Json),

            DatasetKinds.PmException => JsonSerializer.Serialize(await ReadListAsync(conn,
                "SELECT component FROM stp.pm_exceptions WHERE dataset_id = $1 ORDER BY row_no",
                datasetId, r => r.GetString(0), ct), Json),

            DatasetKinds.Procockpit => await LoadProcockpitJsonAsync(conn, datasetId, ct),

            DatasetKinds.ProcessPlan => JsonSerializer.Serialize(await ReadListAsync(conn,
                "SELECT plan_date, skid, row_in_skid, bulk, description, qty_kg, order_no, shifts_assigned, done, ready_at FROM stp.process_plan_entries WHERE dataset_id = $1 ORDER BY row_no",
                datasetId, r => new ProcessPlanEntry(r.GetFieldValue<DateOnly>(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetString(4), r.GetDouble(5), r.GetString(6), r.GetFieldValue<int[]>(7), r.GetBoolean(8), r.GetDateTime(9)), ct), Json),

            DatasetKinds.CallOff => JsonSerializer.Serialize(await ReadListAsync(conn,
                "SELECT record_id, material, request_date, arrival_date, qty_kg, reference, note, status, created_by, created_at_utc FROM stp.call_off_records WHERE dataset_id = $1 ORDER BY row_no",
                datasetId, r => new CallOffRecord(r.GetString(0), r.GetString(1), r.GetFieldValue<DateOnly>(2), r.GetFieldValue<DateOnly>(3), r.GetDouble(4), r.GetString(5), r.GetString(6), Enum.Parse<CallOffStatus>(r.GetString(7)), r.GetString(8), r.GetDateTime(9)), ct), Json),

            DatasetKinds.CallOffSettings => await LoadCallOffSettingsJsonAsync(conn, datasetId, ct),

            _ => null
        };
    }

    private static async Task<string> LoadFormatCodeJsonAsync(NpgsqlConnection conn, long datasetId, CancellationToken ct)
    {
        var items = await ReadListAsync(conn,
            "SELECT item, line, format_name, format_code, eqv, mod, speed, eem FROM stp.format_items WHERE dataset_id = $1 ORDER BY row_no",
            datasetId, r => new FormatItem(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetDouble(4), r.GetDouble(5), r.GetDouble(6), r.GetDouble(7)), ct);

        var monthlyRows = await ReadListAsync(conn,
            "SELECT format_code, period_ym, mod, speed, eem FROM stp.format_monthly WHERE dataset_id = $1 ORDER BY row_no",
            datasetId, r => (Code: r.GetString(0), Period: r.GetString(1), Params: new MonthParams(r.GetDouble(2), r.GetDouble(3), r.GetDouble(4))), ct);

        var monthly = monthlyRows
            .GroupBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
            .Select(g => new FormatMonthly(
                g.Key,
                g.GroupBy(x => x.Period)
                 .ToDictionary(pg => pg.Key, pg => pg.Last().Params)))
            .ToList();

        return JsonSerializer.Serialize(new FormatCodeData(items, monthly), Json);
    }

    private static async Task<string> LoadFeasitoolJsonAsync(NpgsqlConnection conn, long datasetId, CancellationToken ct)
    {
        var weeks = await ReadListAsync(conn,
            "SELECT label, start_date FROM stp.feas_weeks WHERE dataset_id = $1 ORDER BY week_idx",
            datasetId, r => new FeasWeek(r.GetString(0), r.GetFieldValue<DateOnly>(1)), ct);

        var compByGroup = new Dictionary<long, List<FeasComponent>>();
        await using (var cmd = new NpgsqlCommand(
            "SELECT group_id, code, description, vendor, sap_status_icon, sap_projection FROM stp.feas_components WHERE dataset_id = $1 ORDER BY group_id, comp_idx", conn))
        {
            cmd.Parameters.AddWithValue(datasetId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var gid = r.GetInt64(0);
                if (!compByGroup.TryGetValue(gid, out var list))
                    compByGroup[gid] = list = new List<FeasComponent>();
                list.Add(new FeasComponent(r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetFieldValue<double[]>(5)));
            }
        }

        var groups = await ReadListAsync(conn,
            "SELECT id, material, description, line, production_version, plan_weeks FROM stp.feas_groups WHERE dataset_id = $1 ORDER BY row_no",
            datasetId, r =>
            {
                var gid = r.GetInt64(0);
                return new FeasGroup(r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetFieldValue<double[]>(5),
                    compByGroup.TryGetValue(gid, out var cl) ? cl : new List<FeasComponent>());
            }, ct);

        return JsonSerializer.Serialize(new FeasitoolPayloadDto(weeks, groups), Json);
    }

    private static async Task<string> LoadProcockpitJsonAsync(NpgsqlConnection conn, long datasetId, CancellationToken ct)
    {
        var buckets = new Dictionary<(int RowNo, string Type), Dictionary<string, double>>();
        await using (var cmd = new NpgsqlCommand(
            "SELECT item_row_no, bucket_type, week_label, qty FROM stp.procockpit_buckets WHERE dataset_id = $1", conn))
        {
            cmd.Parameters.AddWithValue(datasetId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var key = (r.GetInt32(0), r.GetString(1));
                if (!buckets.TryGetValue(key, out var dict))
                    buckets[key] = dict = new Dictionary<string, double>();
                dict[r.GetString(2)] = r.GetDouble(3);
            }
        }

        var items = await ReadListAsync(conn,
            "SELECT row_no, material, description, vendor, mrp_group, stock_ok, supplier_stock, lead_time_days, rounding_value, min_order_qty FROM stp.procockpit_items WHERE dataset_id = $1 ORDER BY row_no",
            datasetId, r =>
            {
                var rowNo = r.GetInt32(0);
                return new ProcockpitItem(
                    r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                    r.GetDouble(5), r.GetDouble(6), r.GetDouble(7),
                    buckets.TryGetValue((rowNo, "projected"), out var p) ? p : new Dictionary<string, double>(),
                    buckets.TryGetValue((rowNo, "requirements"), out var req) ? req : new Dictionary<string, double>(),
                    r.GetDouble(8), r.GetDouble(9),
                    buckets.TryGetValue((rowNo, "scheduled_lines"), out var sl) ? sl : null);
            }, ct);

        return JsonSerializer.Serialize(items, Json);
    }

    private static async Task<string> LoadCallOffSettingsJsonAsync(NpgsqlConnection conn, long datasetId, CancellationToken ct)
    {
        var s = new CallOffSettings();
        await using (var cmd = new NpgsqlCommand(
            "SELECT lead_days, buffer_days, keep_tank_full, extend_with_ppds, materials FROM stp.call_off_settings WHERE dataset_id = $1", conn))
        {
            cmd.Parameters.AddWithValue(datasetId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                s.LeadDays = r.GetInt32(0);
                s.BufferDays = r.GetInt32(1);
                s.KeepTankFull = r.GetBoolean(2);
                s.ExtendWithPpds = r.GetBoolean(3);
                s.Materials = r.GetFieldValue<string[]>(4).ToList();
                s.TankKg.Clear();
            }
        }

        await using (var cmd = new NpgsqlCommand(
            "SELECT material, safety_kg, rounding_kg, tank_kg FROM stp.call_off_material_settings WHERE dataset_id = $1", conn))
        {
            cmd.Parameters.AddWithValue(datasetId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var m = r.GetString(0);
                if (!r.IsDBNull(1)) s.SafetyKg[m] = r.GetDouble(1);
                if (!r.IsDBNull(2)) s.RoundingKg[m] = r.GetDouble(2);
                if (!r.IsDBNull(3)) s.TankKg[m] = r.GetDouble(3);
            }
        }

        return JsonSerializer.Serialize(s, Json);
    }

    private static List<T> Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<List<T>>(json, Json) ?? new List<T>();

    private static async Task WriteRowsAsync<T>(
        NpgsqlConnection conn, string copySql, IReadOnlyList<T> rows,
        Func<NpgsqlBinaryImporter, T, int, Task> writeRow, CancellationToken ct)
    {
        if (rows.Count == 0) return;
        await using var writer = await conn.BeginBinaryImportAsync(copySql, ct);
        for (var i = 0; i < rows.Count; i++)
        {
            await writer.StartRowAsync(ct);
            await writeRow(writer, rows[i], i);
        }
        await writer.CompleteAsync(ct);
    }

    private static async Task<List<T>> ReadListAsync<T>(
        NpgsqlConnection conn, string sql, long datasetId, Func<NpgsqlDataReader, T> map, CancellationToken ct)
    {
        var list = new List<T>();
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue(datasetId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(map(r));
        return list;
    }
}
