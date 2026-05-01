using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace VideoHoverPreview.Storage;

public record FrameMetadata(
    string ItemId,
    string GeneratedAt,
    int FrameCount,
    int Width,
    int Height,
    double DurationSeconds,
    int IntervalMs
);

public class StorageManager
{
    private readonly string _rootPath;

    public StorageManager(string rootPath)
    {
        _rootPath = rootPath;
    }

    public string GetItemDir(string itemId) =>
        Path.Combine(_rootPath, itemId);

    public string GetFramePath(string itemId, int index) =>
        Path.Combine(GetItemDir(itemId), $"{index:D3}.jpg");

    public string GetMetaPath(string itemId) =>
        Path.Combine(GetItemDir(itemId), "meta.json");

    public string[] GetFramePaths(string itemId)
    {
        var dir = GetItemDir(itemId);
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        return Directory.GetFiles(dir, "*.jpg")
            .OrderBy(f => f)
            .ToArray();
    }

    public void EnsureItemDir(string itemId) =>
        Directory.CreateDirectory(GetItemDir(itemId));

    public async Task SaveMetaAsync(string itemId, FrameMetadata meta)
    {
        EnsureItemDir(itemId);
        var json = JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(GetMetaPath(itemId), json);
    }

    public async Task<FrameMetadata?> ReadMetaAsync(string itemId)
    {
        var path = GetMetaPath(itemId);
        if (!File.Exists(path)) return null;
        var json = await File.ReadAllTextAsync(path);
        return JsonSerializer.Deserialize<FrameMetadata>(json);
    }

    public void RemoveItemDir(string itemId)
    {
        var dir = GetItemDir(itemId);
        if (Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);
    }
}
