using System.Text.Json;
using Stp.Core.Realization;
using Stp.Core.Storage;

namespace Stp.Web.Services;

/// <summary>Lembur manual: line tertentu boleh jalan di tanggal libur/weekend (menambah hari kerja line itu).</summary>
public sealed class OvertimeService(IStpStore store)
{
    private static readonly JsonSerializerOptions Json = new();
    private IReadOnlyList<OvertimeDay>? _cache;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IReadOnlyList<OvertimeDay>> ListAsync(CancellationToken ct)
    {
        if (_cache is not null) return _cache;
        var info = await store.GetLatestAsync(DatasetKinds.Overtime, "all", ct);
        var list = info is null ? new List<OvertimeDay>()
            : JsonSerializer.Deserialize<List<OvertimeDay>>(await store.GetPayloadAsync(info.Id, ct) ?? "[]", Json) ?? new();
        return _cache = list.OrderBy(o => o.Date).ThenBy(o => o.Line).ToList();
    }

    public async Task<string?> AddAsync(DateOnly date, string line, int shifts, string user, CancellationToken ct)
    {
        line = line.Trim().ToUpperInvariant();
        if (line.Length == 0) return "Line wajib diisi.";
        await _gate.WaitAsync(ct);
        try
        {
            var list = (await ListAsync(ct)).Where(o => !(o.Date == date && o.Line == line)).ToList();
            list.Add(new OvertimeDay(date, line, Math.Clamp(shifts, 1, 3)));
            await SaveAsync(list, user, ct);
            return null;
        }
        finally { _gate.Release(); }
    }

    public async Task RemoveAsync(DateOnly date, string line, string user, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var list = (await ListAsync(ct)).Where(o => !(o.Date == date && o.Line.Equals(line, StringComparison.OrdinalIgnoreCase))).ToList();
            await SaveAsync(list, user, ct);
        }
        finally { _gate.Release(); }
    }

    private async Task SaveAsync(List<OvertimeDay> list, string user, CancellationToken ct)
    {
        await store.SaveDatasetAsync(new DatasetInfo
        {
            Kind = DatasetKinds.Overtime, Period = "all", FileName = "input manual", UploadedBy = user,
            UploadedAtUtc = DateTime.UtcNow, RowCount = list.Count
        }, JsonSerializer.Serialize(list, Json), ct);
        _cache = list.OrderBy(o => o.Date).ThenBy(o => o.Line).ToList();
    }
}
