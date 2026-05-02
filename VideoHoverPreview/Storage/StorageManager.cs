using System;
using System.IO;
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
    public string RootPath => _rootPath;

    public StorageManager(string rootPath)
    {
        _rootPath = rootPath;
    }

    public string GetItemDir(string itemId) =>
        Path.Combine(_rootPath, itemId);

    public string GetPreviewPath(string itemId) =>
        Path.Combine(GetItemDir(itemId), "preview.mp4");

    public string GetMetaPath(string itemId) =>
        Path.Combine(GetItemDir(itemId), "meta.json");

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

    public bool PreviewExists(string itemId) =>
        File.Exists(GetPreviewPath(itemId));

    public void RemoveItemDir(string itemId)
    {
        var dir = GetItemDir(itemId);
        if (Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);
    }
}
