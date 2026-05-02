using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace VideoHoverPreview.Storage;

public enum PreviewStatus
{
    Pending = 0,
    Ready = 1,
    Failed = 2
}

public record PreviewRecord(
    string ItemId,
    PreviewStatus Status,
    int FrameCount,
    string? GeneratedAt,
    string? ErrorMsg
);

public class DatabaseManager : IDisposable
{
    private readonly string _filePath;
    private Dictionary<string, PreviewRecord> _records = new();

    public DatabaseManager(string storagePath)
    {
        _filePath = Path.Combine(storagePath, "preview_status.json");
    }

    public Task InitializeAsync()
    {
        var dir = Path.GetDirectoryName(_filePath)!;
        Directory.CreateDirectory(dir);
        if (File.Exists(_filePath))
        {
            try
            {
                var json = File.ReadAllText(_filePath);
                var list = JsonSerializer.Deserialize<List<PreviewRecord>>(json);
                if (list != null)
                {
                    _records = new Dictionary<string, PreviewRecord>();
                    foreach (var r in list) _records[r.ItemId] = r;
                }
            }
            catch { _records = new Dictionary<string, PreviewRecord>(); }
        }
        return Task.CompletedTask;
    }

    public Task UpsertStatusAsync(string itemId, PreviewStatus status,
        int frameCount = 0, string? errorMsg = null)
    {
        var generatedAt = status == PreviewStatus.Ready
            ? DateTime.UtcNow.ToString("o") : null;
        _records[itemId] = new PreviewRecord(itemId, status, frameCount, generatedAt, errorMsg);
        Save();
        return Task.CompletedTask;
    }

    public Task<PreviewRecord?> GetRecordAsync(string itemId)
    {
        return Task.FromResult(_records.TryGetValue(itemId, out var r) ? r : null);
    }

    public Task<List<string>> GetPendingOrFailedItemIdsAsync()
    {
        var ids = new List<string>();
        foreach (var kv in _records)
        {
            if (kv.Value.Status is PreviewStatus.Pending or PreviewStatus.Failed)
                ids.Add(kv.Key);
        }
        return Task.FromResult(ids);
    }

    private void Save()
    {
        try
        {
            var list = new List<PreviewRecord>(_records.Values);
            var json = JsonSerializer.Serialize(list);
            File.WriteAllText(_filePath, json);
        }
        catch { }
    }

    public void Dispose() { }
}
