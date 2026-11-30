using System.Text.Json;
using Stp.Core.Collaboration;

namespace Stp.Core.Storage;

/// <summary>
/// Penyimpanan berbasis file JSON untuk development / uji lokal (tanpa database).
/// Produksi memakai PostgresStpStore.
/// </summary>
public sealed class FileStpStore : IStpStore
{
    private readonly string _root;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public FileStpStore(string root) => _root = root;

    private string IndexPath => Path.Combine(_root, "datasets.json");
    private string UsersPath => Path.Combine(_root, "users.json");
    private string PayloadPath(long id) => Path.Combine(_root, "payloads", $"{id}.json");
    private string FeedbackPath => Path.Combine(_root, "feedback.json");
    private string NotifPath => Path.Combine(_root, "notifications.json");

    public Task InitializeAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.Combine(_root, "payloads"));
        return Task.CompletedTask;
    }

    public async Task<long> SaveDatasetAsync(DatasetInfo info, string payloadJson, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var all = await ReadAsync<List<DatasetInfo>>(IndexPath, ct) ?? new();
            info.Id = all.Count == 0 ? 1 : all.Max(d => d.Id) + 1;
            await File.WriteAllTextAsync(PayloadPath(info.Id), payloadJson, ct);
            all.Add(info);
            await WriteAsync(IndexPath, all, ct);
            return info.Id;
        }
        finally { _lock.Release(); }
    }

    public async Task<DatasetInfo?> GetLatestAsync(string kind, string period, CancellationToken ct = default) =>
        (await ReadAsync<List<DatasetInfo>>(IndexPath, ct) ?? new())
            .Where(d => d.Kind == kind && d.Period == period)
            .OrderByDescending(d => d.UploadedAtUtc).ThenByDescending(d => d.Id).FirstOrDefault();

    public async Task<string?> GetPayloadAsync(long id, CancellationToken ct = default) =>
        File.Exists(PayloadPath(id)) ? await File.ReadAllTextAsync(PayloadPath(id), ct) : null;

    public async Task<IReadOnlyList<DatasetInfo>> ListDatasetsAsync(int take = 50, CancellationToken ct = default) =>
        (await ReadAsync<List<DatasetInfo>>(IndexPath, ct) ?? new())
            .OrderByDescending(d => d.UploadedAtUtc).Take(take).ToList();

    public async Task<IReadOnlyList<string>> ListPeriodsAsync(string kind, CancellationToken ct = default) =>
        (await ReadAsync<List<DatasetInfo>>(IndexPath, ct) ?? new())
            .Where(d => d.Kind == kind).Select(d => d.Period).Distinct().OrderByDescending(p => p).ToList();

    public async Task<int> DeleteDatasetsOlderThanAsync(DateTime utc, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var all = await ReadAsync<List<DatasetInfo>>(IndexPath, ct) ?? new();
            // versi terakhir tiap jenis+periode selalu disimpan (kalender/BOM bisa jarang diupload)
            var latest = all.GroupBy(d => (d.Kind, d.Period)).Select(g => g.MaxBy(d => d.UploadedAtUtc)!.Id).ToHashSet();
            var old = all.Where(d => d.UploadedAtUtc < utc && !latest.Contains(d.Id)).ToList();
            foreach (var d in old) File.Delete(PayloadPath(d.Id));
            await WriteAsync(IndexPath, all.Except(old).ToList(), ct);
            return old.Count;
        }
        finally { _lock.Release(); }
    }

    public async Task<UserAccount?> GetUserAsync(string username, CancellationToken ct = default) =>
        (await ReadAsync<List<UserAccount>>(UsersPath, ct) ?? new())
            .FirstOrDefault(u => u.Username.Equals(username, StringComparison.OrdinalIgnoreCase));

    public async Task<IReadOnlyList<UserAccount>> ListUsersAsync(CancellationToken ct = default) =>
        (await ReadAsync<List<UserAccount>>(UsersPath, ct) ?? new()).OrderBy(u => u.Username).ToList();

    public async Task UpsertUserAsync(UserAccount user, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var all = await ReadAsync<List<UserAccount>>(UsersPath, ct) ?? new();
            all.RemoveAll(u => u.Username.Equals(user.Username, StringComparison.OrdinalIgnoreCase));
            all.Add(user);
            await WriteAsync(UsersPath, all, ct);
        }
        finally { _lock.Release(); }
    }

    public async Task<int> CountUsersAsync(CancellationToken ct = default) =>
        (await ReadAsync<List<UserAccount>>(UsersPath, ct) ?? new()).Count;

    public async Task<long> SaveFeedbackAsync(FeedbackItem item, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var all = await ReadAsync<List<FeedbackItem>>(FeedbackPath, ct) ?? new();
            if (item.Id == 0) item.Id = all.Count == 0 ? 1 : all.Max(f => f.Id) + 1;
            all.RemoveAll(f => f.Id == item.Id);
            all.Add(item);
            await WriteAsync(FeedbackPath, all, ct);
            return item.Id;
        }
        finally { _lock.Release(); }
    }

    public async Task<FeedbackItem?> GetFeedbackAsync(long id, CancellationToken ct = default) =>
        (await ReadAsync<List<FeedbackItem>>(FeedbackPath, ct) ?? new()).FirstOrDefault(f => f.Id == id);

    public async Task<IReadOnlyList<FeedbackItem>> ListFeedbackAsync(int take = 300, CancellationToken ct = default) =>
        (await ReadAsync<List<FeedbackItem>>(FeedbackPath, ct) ?? new()).OrderByDescending(f => f.CreatedAtUtc).Take(take).ToList();

    public async Task AddNotificationAsync(Notification n, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var all = await ReadAsync<List<Notification>>(NotifPath, ct) ?? new();
            n.Id = all.Count == 0 ? 1 : all.Max(x => x.Id) + 1;
            all.Add(n);
            // simpan 2.000 notifikasi terakhir saja
            await WriteAsync(NotifPath, all.OrderByDescending(x => x.Id).Take(2000).ToList(), ct);
        }
        finally { _lock.Release(); }
    }

    public async Task<IReadOnlyList<Notification>> ListNotificationsAsync(string user, string role, int take = 50, CancellationToken ct = default) =>
        (await ReadAsync<List<Notification>>(NotifPath, ct) ?? new())
            .Where(n => n.IsFor(user, role)).OrderByDescending(n => n.Id).Take(take).ToList();

    public async Task MarkNotificationsReadAsync(string user, string role, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var all = await ReadAsync<List<Notification>>(NotifPath, ct) ?? new();
            foreach (var n in all.Where(n => n.IsFor(user, role) && !n.IsReadBy(user))) n.ReadBy.Add(user);
            await WriteAsync(NotifPath, all, ct);
        }
        finally { _lock.Release(); }
    }

    private static async Task<T?> ReadAsync<T>(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return default;
        await using var s = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<T>(s, Json, ct);
    }

    private static async Task WriteAsync<T>(string path, T value, CancellationToken ct)
    {
        var tmp = path + ".tmp";
        await using (var s = File.Create(tmp)) await JsonSerializer.SerializeAsync(s, value, Json, ct);
        File.Move(tmp, path, overwrite: true);
    }
}
