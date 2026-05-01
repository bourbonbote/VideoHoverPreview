# Emby VideoHoverPreview 插件实现计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 构建 Emby Server 插件，鼠标悬停视频卡片时自动轮播 FFmpeg 生成的预览帧。

**Architecture:** 单体 .NET 6.0 插件，通过 Emby 四大扩展点 (IPlugin, IScheduledTask, IServerWebApiController, IServerWebResourceProvider) 实现定时生成 → API 暴露 → Web 注入 → 前端轮播的完整链路。

**Tech Stack:** C# / .NET 6.0, SQLite (Microsoft.Data.Sqlite), FFmpeg (外部), Vanilla JS/CSS (零依赖注入)

**前置条件:** Emby Server 4.8.11.0 运行在 `http://localhost:8096/`，FFmpeg 已安装并在 PATH 中。

---

## 文件结构

```
VideoHoverPreview/
├── VideoHoverPreview.csproj
├── Plugin.cs
├── Configuration/
│   └── PluginConfiguration.cs
├── Storage/
│   ├── DatabaseManager.cs
│   └── StorageManager.cs
├── Generation/
│   ├── FfmpegService.cs
│   ├── FrameExtractor.cs
│   └── PreviewGenerationTask.cs
├── Api/
│   └── PreviewController.cs
└── Web/
    ├── hover-preview.js
    └── hover-preview.css
```

---

### Task 1: 项目脚手架 + 配置模型

**Files:**
- Create: `VideoHoverPreview/VideoHoverPreview.csproj`
- Create: `VideoHoverPreview/Configuration/PluginConfiguration.cs`

- [ ] **Step 1: 创建 .NET 项目文件**

```xml
<!-- VideoHoverPreview/VideoHoverPreview.csproj -->
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net6.0</TargetFramework>
    <AssemblyName>VideoHoverPreview</AssemblyName>
    <RootNamespace>VideoHoverPreview</RootNamespace>
    <Version>1.0.0.0</Version>
    <CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.Data.Sqlite" Version="6.0.*" />
  </ItemGroup>

  <ItemGroup>
    <!-- Emby server DLLs — 从 Emby 安装目录引用 -->
    <Reference Include="MediaBrowser.Common">
      <HintPath>$(EmbyServerPath)\MediaBrowser.Common.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="MediaBrowser.Server.Core">
      <HintPath>$(EmbyServerPath)\MediaBrowser.Server.Core.dll</HintPath>
      <Private>false</Private>
    </Reference>
  </ItemGroup>

  <ItemGroup>
    <EmbeddedResource Include="Web\hover-preview.js" />
    <EmbeddedResource Include="Web\hover-preview.css" />
  </ItemGroup>

</Project>
```

- [ ] **Step 2: 验证项目可还原**

Run: `dotnet restore VideoHoverPreview/VideoHoverPreview.csproj /p:EmbyServerPath="<Emby安装路径>"`
Expected: 成功，无错误。

- [ ] **Step 3: 创建配置模型**

```csharp
// VideoHoverPreview/Configuration/PluginConfiguration.cs
using MediaBrowser.Model.Plugins;

namespace VideoHoverPreview.Configuration;

public enum PresetType
{
    Fast,
    Standard,
    HighQuality,
    Custom
}

public enum SamplingStrategy
{
    Uniform,
    FixedInterval,
    SceneDetection
}

public class PluginConfiguration : BasePluginConfiguration
{
    public string StoragePath { get; set; } = string.Empty;
    public PresetType Preset { get; set; } = PresetType.Standard;

    // Advanced — applied when Preset == Custom, otherwise derived from preset
    public int FrameCount { get; set; } = 20;
    public int FrameWidth { get; set; } = 320;
    public int JpegQuality { get; set; } = 75;
    public int SkipStartPercent { get; set; } = 0;
    public int SkipEndPercent { get; set; } = 0;
    public SamplingStrategy Sampling { get; set; } = SamplingStrategy.Uniform;
    public int FixedIntervalSeconds { get; set; } = 60;

    public bool IsEnabled => !string.IsNullOrWhiteSpace(StoragePath);

    /// <summary>根据当前预设填充高级参数值。</summary>
    public void ApplyPreset()
    {
        if (Preset == PresetType.Custom) return;
        (FrameCount, FrameWidth, JpegQuality) = Preset switch
        {
            PresetType.Fast => (12, 240, 65),
            PresetType.HighQuality => (30, 480, 85),
            _ => (20, 320, 75) // Standard
        };
    }
}
```

- [ ] **Step 4: 编译验证**

Run: `dotnet build VideoHoverPreview/VideoHoverPreview.csproj`
Expected: 编译通过。

- [ ] **Step 5: Commit**

```bash
git add VideoHoverPreview/VideoHoverPreview.csproj VideoHoverPreview/Configuration/PluginConfiguration.cs
git commit -m "feat: scaffold project with configuration model"
```

---

### Task 2: SQLite 数据库管理器

**Files:**
- Create: `VideoHoverPreview/Storage/DatabaseManager.cs`

- [ ] **Step 1: 编写 DatabaseManager**

```csharp
// VideoHoverPreview/Storage/DatabaseManager.cs
using Microsoft.Data.Sqlite;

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
    private readonly string _dbPath;
    private SqliteConnection? _connection;

    public DatabaseManager(string storagePath)
    {
        _dbPath = Path.Combine(storagePath, "plugin.db");
    }

    public async Task InitializeAsync()
    {
        var dir = Path.GetDirectoryName(_dbPath)!;
        Directory.CreateDirectory(dir);

        _connection = new SqliteConnection($"Data Source={_dbPath}");
        await _connection.OpenAsync();

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS ItemPreview (
                ItemId      TEXT PRIMARY KEY,
                Status      INTEGER NOT NULL DEFAULT 0,
                FrameCount  INTEGER,
                GeneratedAt TEXT,
                ErrorMsg    TEXT
            )
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task UpsertStatusAsync(string itemId, PreviewStatus status,
        int frameCount = 0, string? errorMsg = null)
    {
        var generatedAt = status == PreviewStatus.Ready
            ? DateTime.UtcNow.ToString("o") : (string?)null;

        using var cmd = _connection!.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ItemPreview (ItemId, Status, FrameCount, GeneratedAt, ErrorMsg)
            VALUES (@id, @status, @count, @gen, @err)
            ON CONFLICT(ItemId) DO UPDATE SET
                Status = @status,
                FrameCount = @count,
                GeneratedAt = @gen,
                ErrorMsg = @err
            """;
        cmd.Parameters.AddWithValue("@id", itemId);
        cmd.Parameters.AddWithValue("@status", (int)status);
        cmd.Parameters.AddWithValue("@count", frameCount);
        cmd.Parameters.AddWithValue("@gen", generatedAt ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@err", errorMsg ?? (object)DBNull.Value);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<PreviewRecord?> GetRecordAsync(string itemId)
    {
        using var cmd = _connection!.CreateCommand();
        cmd.CommandText = "SELECT Status, FrameCount, GeneratedAt, ErrorMsg FROM ItemPreview WHERE ItemId = @id";
        cmd.Parameters.AddWithValue("@id", itemId);

        using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return null;

        return new PreviewRecord(
            itemId,
            (PreviewStatus)reader.GetInt32(0),
            reader.IsDBNull(1) ? 0 : reader.GetInt32(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3)
        );
    }

    public async Task<List<string>> GetPendingOrFailedItemIdsAsync()
    {
        var ids = new List<string>();
        using var cmd = _connection!.CreateCommand();
        cmd.CommandText = "SELECT ItemId FROM ItemPreview WHERE Status IN (0, 2)";
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            ids.Add(reader.GetString(0));
        return ids;
    }

    public void Dispose() => _connection?.Dispose();
}
```

- [ ] **Step 2: 编译验证**

Run: `dotnet build VideoHoverPreview/VideoHoverPreview.csproj`
Expected: 编译通过。

- [ ] **Step 3: Commit**

```bash
git add VideoHoverPreview/Storage/DatabaseManager.cs
git commit -m "feat: add SQLite database manager"
```

---

### Task 3: 存储管理器（文件系统操作）

**Files:**
- Create: `VideoHoverPreview/Storage/StorageManager.cs`

- [ ] **Step 1: 编写 StorageManager**

```csharp
// VideoHoverPreview/Storage/StorageManager.cs
using System.Text.Json;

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
        var json = JsonSerializer.Serialize(meta, new JsonSerializerOptions
        {
            WriteIndented = true
        });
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
```

- [ ] **Step 2: 编译验证**

Run: `dotnet build VideoHoverPreview/VideoHoverPreview.csproj`
Expected: 编译通过。

- [ ] **Step 3: Commit**

```bash
git add VideoHoverPreview/Storage/StorageManager.cs
git commit -m "feat: add file system storage manager"
```

---

### Task 4: FFmpeg 服务封装

**Files:**
- Create: `VideoHoverPreview/Generation/FfmpegService.cs`

- [ ] **Step 1: 编写 FfmpegService**

```csharp
// VideoHoverPreview/Generation/FfmpegService.cs
using System.Diagnostics;

namespace VideoHoverPreview.Generation;

public class FfmpegService
{
    private readonly string _ffmpegPath;

    public FfmpegService(string ffmpegPath = "ffmpeg")
    {
        _ffmpegPath = ffmpegPath;
    }

    /// <summary>检查 FFmpeg 是否可用。</summary>
    public async Task<bool> IsAvailableAsync()
    {
        try
        {
            var result = await RunAsync("-version", timeoutMs: 5000);
            return result.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>从视频中提取单帧。</summary>
    public async Task<FrameResult> ExtractFrameAsync(
        string videoPath, string outputPath,
        TimeSpan timestamp, int width, int quality)
    {
        // -ss 放在 -i 之前做快速 seek
        // -vframes 1 只取一帧
        // -s {width}x-1 设定宽度，高度自动等比缩放
        var args = $"-ss {timestamp.TotalSeconds:F3} -i \"{videoPath}\" " +
                   $"-vframes 1 -s {width}x-1 -q:v {quality} " +
                   $"\"{outputPath}\" -y";

        return await RunAsync(args, timeoutMs: 30000);
    }

    /// <summary>获取视频时长（秒）。</summary>
    public async Task<double?> GetDurationAsync(string videoPath)
    {
        // ffprobe 获取时长
        var args = $"-v error -show_entries format=duration " +
                   $"-of csv=p=0 \"{videoPath}\"";

        var ffprobePath = _ffmpegPath == "ffmpeg"
            ? "ffprobe"
            : Path.Combine(Path.GetDirectoryName(_ffmpegPath)!, "ffprobe");

        var result = await RunAsync(args, timeoutMs: 15000, executable: ffprobePath);
        if (result.ExitCode == 0 && double.TryParse(result.StdOut?.Trim(), out var d))
            return d;
        return null;
    }

    private async Task<FrameResult> RunAsync(string arguments, int timeoutMs,
        string? executable = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = executable ?? _ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var process = new Process { StartInfo = psi };
        process.Start();

        var outTask = process.StandardOutput.ReadToEndAsync();
        var errTask = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(timeoutMs))
        {
            process.Kill();
            return new FrameResult(-1, string.Empty,
                $"FFmpeg 超时 ({timeoutMs}ms)");
        }

        return new FrameResult(
            process.ExitCode,
            await outTask,
            await errTask
        );
    }
}

public record FrameResult(int ExitCode, string StdOut, string StdError);
```

- [ ] **Step 2: 编译验证**

Run: `dotnet build VideoHoverPreview/VideoHoverPreview.csproj`
Expected: 编译通过。

- [ ] **Step 3: Commit**

```bash
git add VideoHoverPreview/Generation/FfmpegService.cs
git commit -m "feat: add FFmpeg service wrapper"
```

---

### Task 5: 帧提取逻辑（均匀分布 + 场景检测策略）

**Files:**
- Create: `VideoHoverPreview/Generation/FrameExtractor.cs`

- [ ] **Step 1: 编写 FrameExtractor**

```csharp
// VideoHoverPreview/Generation/FrameExtractor.cs
using VideoHoverPreview.Configuration;
using VideoHoverPreview.Storage;

namespace VideoHoverPreview.Generation;

public class FrameExtractor
{
    private readonly FfmpegService _ffmpeg;
    private readonly StorageManager _storage;

    public FrameExtractor(FfmpegService ffmpeg, StorageManager storage)
    {
        _ffmpeg = ffmpeg;
        _storage = storage;
    }

    public async Task<ExtractResult> ExtractFramesAsync(
        string itemId, string videoPath,
        PluginConfiguration config)
    {
        // 1. 应用预设
        config.ApplyPreset();
        var frameCount = config.FrameCount;
        var width = config.FrameWidth;
        var quality = config.JpegQuality;

        // 2. 获取时长
        var duration = await _ffmpeg.GetDurationAsync(videoPath);
        if (duration == null)
            return ExtractResult.Fail(itemId, "无法获取视频时长");

        // 3. 计算有效区间
        var effectiveStart = duration.Value * (config.SkipStartPercent / 100.0);
        var effectiveEnd = duration.Value * (1.0 - config.SkipEndPercent / 100.0);
        var effectiveDuration = effectiveEnd - effectiveStart;

        if (effectiveDuration <= 0)
            return ExtractResult.Fail(itemId, "有效时长为零");

        // 4. 计算采样时间点
        var timestamps = config.Sampling switch
        {
            SamplingStrategy.Uniform => UniformTimestamps(
                effectiveStart, effectiveEnd, frameCount),
            SamplingStrategy.FixedInterval => FixedIntervalTimestamps(
                effectiveStart, effectiveEnd, config.FixedIntervalSeconds),
            _ => UniformTimestamps(effectiveStart, effectiveEnd, frameCount)
        };

        // 5. 逐帧提取
        _storage.EnsureItemDir(itemId);
        for (int i = 0; i < timestamps.Count; i++)
        {
            var outPath = _storage.GetFramePath(itemId, i + 1);
            var result = await _ffmpeg.ExtractFrameAsync(
                videoPath, outPath,
                TimeSpan.FromSeconds(timestamps[i]),
                width, quality);

            if (result.ExitCode != 0)
                return ExtractResult.Fail(itemId,
                    $"帧 {i + 1}/{timestamps.Count} 提取失败: {result.StdError}");
        }

        // 6. 写入 metadata
        var meta = new FrameMetadata(
            itemId, DateTime.UtcNow.ToString("o"),
            timestamps.Count, width, 0, duration.Value,
            intervalMs: 120);

        await _storage.SaveMetaAsync(itemId, meta);

        return ExtractResult.Ok(itemId, timestamps.Count);
    }

    private static List<double> UniformTimestamps(
        double start, double end, int count)
    {
        var list = new List<double>(count);
        var step = (end - start) / count;
        for (int i = 0; i < count; i++)
            list.Add(start + step * (i + 0.5));
        return list;
    }

    private static List<double> FixedIntervalTimestamps(
        double start, double end, int intervalSeconds)
    {
        var list = new List<double>();
        for (double t = start; t < end; t += intervalSeconds)
            list.Add(t);
        return list;
    }
}

public record ExtractResult
{
    public bool Success { get; init; }
    public string ItemId { get; init; } = "";
    public int FrameCount { get; init; }
    public string? Error { get; init; }

    public static ExtractResult Ok(string id, int count) => new()
    { Success = true, ItemId = id, FrameCount = count };

    public static ExtractResult Fail(string id, string error) => new()
    { Success = false, ItemId = id, Error = error };
}
```

- [ ] **Step 2: 编译验证**

Run: `dotnet build VideoHoverPreview/VideoHoverPreview.csproj`
Expected: 编译通过。

- [ ] **Step 3: Commit**

```bash
git add VideoHoverPreview/Generation/FrameExtractor.cs
git commit -m "feat: add frame extraction logic"
```

---

### Task 6: 定时任务（PreviewGenerationTask）

**Files:**
- Create: `VideoHoverPreview/Generation/PreviewGenerationTask.cs`

- [ ] **Step 1: 编写 PreviewGenerationTask**

```csharp
// VideoHoverPreview/Generation/PreviewGenerationTask.cs
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;
using VideoHoverPreview.Configuration;
using VideoHoverPreview.Storage;

namespace VideoHoverPreview.Generation;

public class PreviewGenerationTask : IScheduledTask
{
    private readonly ILibraryManager _libraryManager;
    private readonly DatabaseManager _database;
    private readonly FrameExtractor _extractor;
    private readonly PluginConfiguration _config;
    private readonly ILogger<PreviewGenerationTask> _logger;

    public string Name => "生成视频悬停预览";
    public string Key => "VideoHoverPreview";
    public string Description => "对媒体库中未生成预览的视频，调用 FFmpeg 提取关键帧。";
    public string Category => "Video Hover Preview";

    public PreviewGenerationTask(
        ILibraryManager libraryManager,
        DatabaseManager database,
        FrameExtractor extractor,
        PluginConfiguration config,
        ILogger<PreviewGenerationTask> logger)
    {
        _libraryManager = libraryManager;
        _database = database;
        _extractor = extractor;
        _config = config;
        _logger = logger;
    }

    public async Task ExecuteAsync(IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        if (!_config.IsEnabled)
        {
            _logger.LogWarning("存储路径未配置，跳过生成");
            return;
        }

        // 获取所有视频类型的内部条目（不通过 User 可见性过滤）
        var videos = _libraryManager
            .GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { "Movie", "Episode", "Video" },
                IsVirtualItem = false,
                Recursive = true
            })
            .Where(v => !string.IsNullOrEmpty(v.Path) && File.Exists(v.Path))
            .ToList();

        var total = videos.Count;
        _logger.LogInformation("开始扫描 {Count} 个视频", total);

        for (int i = 0; i < total; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var video = videos[i];
            var itemId = video.Id.ToString("N");

            // 跳过已生成
            var record = await _database.GetRecordAsync(itemId);
            if (record is { Status: PreviewStatus.Ready })
            {
                progress.Report((double)(i + 1) / total);
                continue;
            }

            _logger.LogInformation("[{I}/{Total}] 生成预览: {Path}",
                i + 1, total, video.Path);

            var result = await _extractor.ExtractFramesAsync(
                itemId, video.Path, _config);

            if (result.Success)
            {
                await _database.UpsertStatusAsync(itemId,
                    PreviewStatus.Ready, result.FrameCount);
            }
            else
            {
                _logger.LogWarning("预览生成失败: {ItemId} — {Error}",
                    itemId, result.Error);
                await _database.UpsertStatusAsync(itemId,
                    PreviewStatus.Failed, errorMsg: result.Error);
            }

            progress.Report((double)(i + 1) / total);
        }

        _logger.LogInformation("预览生成任务完成");
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return new[]
        {
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfo.TriggerDaily,
                TimeOfDayTicks = TimeSpan.FromHours(3).Ticks // 凌晨3点
            }
        };
    }
}
```

- [ ] **Step 2: 编译验证**

Run: `dotnet build VideoHoverPreview/VideoHoverPreview.csproj`
Expected: 编译通过。

- [ ] **Step 3: Commit**

```bash
git add VideoHoverPreview/Generation/PreviewGenerationTask.cs
git commit -m "feat: add scheduled task for preview generation"
```

---

### Task 7: API Controller

**Files:**
- Create: `VideoHoverPreview/Api/PreviewController.cs`

- [ ] **Step 1: 编写 PreviewController**

```csharp
// VideoHoverPreview/Api/PreviewController.cs
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using VideoHoverPreview.Configuration;
using VideoHoverPreview.Generation;
using VideoHoverPreview.Storage;

namespace VideoHoverPreview.Api;

[Route("Plugin/VideoHoverPreview")]
[ApiController]
public class PreviewController : ControllerBase
{
    private readonly StorageManager _storage;
    private readonly DatabaseManager _database;
    private readonly FrameExtractor _extractor;
    private readonly PluginConfiguration _config;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<PreviewController> _logger;

    public PreviewController(
        StorageManager storage,
        DatabaseManager database,
        FrameExtractor extractor,
        PluginConfiguration config,
        ILibraryManager libraryManager,
        ILogger<PreviewController> logger)
    {
        _storage = storage;
        _database = database;
        _extractor = extractor;
        _config = config;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <summary>GET /Plugin/VideoHoverPreview/{itemId}/Frames</summary>
    [HttpGet("{itemId}/Frames")]
    public async Task<IActionResult> GetFrames(string itemId)
    {
        if (!_config.IsEnabled)
            return StatusCode(503, new { error = "预览功能未启用，请先配置存储路径" });

        var meta = await _storage.ReadMetaAsync(itemId);
        if (meta == null)
            return NotFound(new { error = "该视频尚未生成预览" });

        var framePaths = _storage.GetFramePaths(itemId);
        var frames = framePaths.Select((_, i) =>
            $"/Plugin/VideoHoverPreview/{itemId}/Frame/{i + 1}").ToList();

        return Ok(new
        {
            itemId = meta.ItemId,
            frameCount = meta.FrameCount,
            frameWidth = meta.Width,
            duration = meta.DurationSeconds,
            intervalMs = meta.IntervalMs,
            frames
        });
    }

    /// <summary>GET /Plugin/VideoHoverPreview/{itemId}/Frame/{index}</summary>
    [HttpGet("{itemId}/Frame/{index:int}")]
    public IActionResult GetFrame(string itemId, int index)
    {
        var path = _storage.GetFramePath(itemId, index);
        if (!System.IO.File.Exists(path))
            return NotFound();

        return PhysicalFile(path, "image/jpeg");
    }

    /// <summary>GET /Plugin/VideoHoverPreview/{itemId}/Status</summary>
    [HttpGet("{itemId}/Status")]
    public async Task<IActionResult> GetStatus(string itemId)
    {
        var record = await _database.GetRecordAsync(itemId);
        if (record == null)
            return NotFound(new { itemId, status = "Unknown" });

        return Ok(new
        {
            itemId,
            status = record.Status.ToString(),
            frameCount = record.FrameCount
        });
    }

    /// <summary>POST /Plugin/VideoHoverPreview/{itemId}/Generate</summary>
    [HttpPost("{itemId}/Generate")]
    public async Task<IActionResult> Generate(string itemId)
    {
        if (!_config.IsEnabled)
            return BadRequest(new { error = "请先配置存储路径" });

        // 查找视频路径
        var video = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { "Movie", "Episode", "Video" },
            IsVirtualItem = false
        }).FirstOrDefault(v => v.Id.ToString("N") == itemId);

        if (video == null || string.IsNullOrEmpty(video.Path))
            return NotFound(new { error = "找不到该视频" });

        _logger.LogInformation("手动触发生成: {ItemId}", itemId);
        var result = await _extractor.ExtractFramesAsync(
            itemId, video.Path, _config);

        if (result.Success)
        {
            await _database.UpsertStatusAsync(itemId,
                PreviewStatus.Ready, result.FrameCount);
            return Accepted(new { itemId, status = "Ready", frameCount = result.FrameCount });
        }

        await _database.UpsertStatusAsync(itemId,
            PreviewStatus.Failed, errorMsg: result.Error);
        return StatusCode(500, new { itemId, status = "Failed", error = result.Error });
    }
}
```

- [ ] **Step 2: 编译验证**

Run: `dotnet build VideoHoverPreview/VideoHoverPreview.csproj`
Expected: 编译通过。

- [ ] **Step 3: Commit**

```bash
git add VideoHoverPreview/Api/PreviewController.cs
git commit -m "feat: add API controller for preview frames"
```

---

### Task 8: 插件入口 + 依赖注册

**Files:**
- Create: `VideoHoverPreview/Plugin.cs`

- [ ] **Step 1: 编写 Plugin.cs**

```csharp
// VideoHoverPreview/Plugin.cs
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VideoHoverPreview.Api;
using VideoHoverPreview.Configuration;
using VideoHoverPreview.Generation;
using VideoHoverPreview.Storage;

namespace VideoHoverPreview;

public class Plugin : IPlugin, IHasWebResources
{
    public const string Name = "Video Hover Preview";
    public const string Guid = "a1b2c3d4-e5f6-7890-abcd-ef1234567890";

    public string PluginName => Name;
    public string Id => Guid;
    public string Description => "鼠标悬停视频卡片自动播放预览帧轮播。";

    public Plugin(
        IServiceCollection services,
        ILibraryManager libraryManager,
        ILogger<Plugin> logger)
    {
        // 注册配置（单例）
        var config = new PluginConfiguration();
        services.AddSingleton(config);

        // 注册存储层（单例，延迟初始化——依赖 config.StoragePath）
        services.AddSingleton(sp =>
        {
            var cfg = sp.GetRequiredService<PluginConfiguration>();
            return new StorageManager(
                string.IsNullOrWhiteSpace(cfg.StoragePath)
                    ? Path.Combine(Path.GetTempPath(), "VideoHoverPreview")
                    : cfg.StoragePath);
        });

        services.AddSingleton(sp =>
        {
            var cfg = sp.GetRequiredService<PluginConfiguration>();
            var db = new DatabaseManager(
                string.IsNullOrWhiteSpace(cfg.StoragePath)
                    ? Path.Combine(Path.GetTempPath(), "VideoHoverPreview")
                    : cfg.StoragePath);
            db.InitializeAsync().GetAwaiter().GetResult();
            return db;
        });

        // 注册 FFmpeg
        services.AddSingleton<FfmpegService>();

        // 注册提取器
        services.AddSingleton<FrameExtractor>();

        // 注册 API Controller
        services.AddSingleton<PreviewController>();

        // 注册定时任务
        services.AddSingleton<PreviewGenerationTask>();
    }

    public IEnumerable<WebResource> GetWebResources()
    {
        return new[]
        {
            new WebResource
            {
                Name = "hover-preview.js",
                Content = GetEmbeddedResource("Web.hover-preview.js"),
                ContentType = "application/javascript"
            },
            new WebResource
            {
                Name = "hover-preview.css",
                Content = GetEmbeddedResource("Web.hover-preview.css"),
                ContentType = "text/css"
            }
        };
    }

    private static string GetEmbeddedResource(string name)
    {
        var assembly = typeof(Plugin).Assembly;
        var fullName = $"{assembly.GetName().Name}.{name}";
        using var stream = assembly.GetManifestResourceStream(fullName);
        if (stream == null) return string.Empty;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
```

- [ ] **Step 2: 编译验证**

Run: `dotnet build VideoHoverPreview/VideoHoverPreview.csproj`
Expected: 编译通过。

- [ ] **Step 3: Commit**

```bash
git add VideoHoverPreview/Plugin.cs
git commit -m "feat: add plugin entry point with DI registration"
```

---

### Task 9: 前端 CSS

**Files:**
- Create: `VideoHoverPreview/Web/hover-preview.css`

- [ ] **Step 1: 编写 hover-preview.css**

```css
/* === Video Hover Preview Overlay === */

.vhp-overlay {
  position: absolute;
  top: 0;
  left: 0;
  right: 0;
  bottom: 0;
  z-index: 999;
  background: #000;
  overflow: hidden;
  border-radius: inherit;
  pointer-events: none;
}

.vhp-overlay canvas {
  width: 100%;
  height: 100%;
  object-fit: cover;
}

/* Loading spinner */
.vhp-loading {
  display: flex;
  align-items: center;
  justify-content: center;
  height: 100%;
  color: rgba(255,255,255,0.6);
  font-size: 13px;
}

.vhp-loading .vhp-spinner {
  width: 28px;
  height: 28px;
  border: 2px solid rgba(255,255,255,0.15);
  border-top-color: rgba(255,255,255,0.6);
  border-radius: 50%;
  animation: vhp-spin 0.7s linear infinite;
  margin-right: 8px;
}

@keyframes vhp-spin {
  to { transform: rotate(360deg); }
}

/* Progress bar */
.vhp-progress {
  position: absolute;
  bottom: 0;
  left: 0;
  right: 0;
  height: 3px;
  display: flex;
  gap: 1px;
  padding: 0 1px;
  box-sizing: border-box;
  background: rgba(0,0,0,0.3);
}

.vhp-progress-segment {
  flex: 1;
  height: 100%;
  background: rgba(255,255,255,0.25);
  border-radius: 1px;
  transition: background 0.1s;
}

.vhp-progress-segment.active {
  background: rgba(255,255,255,0.8);
  box-shadow: 0 0 3px rgba(255,255,255,0.4);
}

/* Timestamp badge */
.vhp-timestamp {
  position: absolute;
  top: 6px;
  right: 8px;
  font-size: 11px;
  color: #fff;
  background: rgba(0,0,0,0.6);
  border-radius: 3px;
  padding: 1px 6px;
  font-family: monospace;
}
```

- [ ] **Step 2: Commit**

```bash
git add VideoHoverPreview/Web/hover-preview.css
git commit -m "feat: add hover preview CSS"
```

---

### Task 10: 前端 JS

**Files:**
- Create: `VideoHoverPreview/Web/hover-preview.js`

- [ ] **Step 1: 编写 hover-preview.js**

```javascript
(function () {
  'use strict';

  const HOVER_DELAY = 200;
  const FRAME_INTERVAL = 120;
  const LOAD_TIMEOUT = 1500;

  const CARD_SELECTORS = [
    '.cardItem',
    '.itemCard',
    '.card',
    '[data-type="media"]',
    '.emby-naviagable-card',  // Emby 4.8 中的常见卡片类名
    '.cardImage',
    '.innerCardFooter'
  ];

  let hoverTimer = null;
  let activeOverlay = null;
  let activeAbort = null;

  // === 寻找包含 card 的父容器 ===
  function findCard(el) {
    let node = el;
    while (node && node !== document.body) {
      const cls = node.className || '';
      if (typeof cls === 'string' &&
          (cls.includes('card') || cls.includes('Card') ||
           cls.includes('item') || cls.includes('Item'))) {
        // 检查是否有 data-id 或类似属性
        return node;
      }
      node = node.parentElement;
    }
    return null;
  }

  // === 获取 itemId ===
  function getItemId(card) {
    return card.dataset.id || card.dataset.itemid ||
           card.dataset.itemId || card.getAttribute('data-itemid') ||
           card.getAttribute('data-serverid') || '';
  }

  // === 判断是否为视频卡片 ===
  function isVideoCard(card) {
    const text = (card.textContent || '').toLowerCase();
    const cls = (card.className || '');
    // 排除文件夹、人物、音乐等
    if (cls.includes('folder') || cls.includes('person') ||
        cls.includes('music') || cls.includes('audio') ||
        cls.includes('photo')) return false;
    return true;
  }

  // === 销毁浮层 ===
  function destroyOverlay() {
    if (activeOverlay) {
      activeOverlay.remove();
      activeOverlay = null;
    }
    if (activeAbort) {
      activeAbort.abort();
      activeAbort = null;
    }
  }

  // === 创建浮层 ===
  function createOverlay(card, data, frames) {
    destroyOverlay();

    // 确保卡片 relative 定位
    const pos = getComputedStyle(card).position;
    if (pos === 'static') card.style.position = 'relative';

    const overlay = document.createElement('div');
    overlay.className = 'vhp-overlay';

    // Canvas
    const canvas = document.createElement('canvas');
    canvas.width = data.frameWidth || 320;
    canvas.height = Math.round(canvas.width / 1.78); // 16:9
    overlay.appendChild(canvas);

    // Progress bar
    const progress = document.createElement('div');
    progress.className = 'vhp-progress';
    for (let i = 0; i < frames.length; i++) {
      const seg = document.createElement('div');
      seg.className = 'vhp-progress-segment';
      progress.appendChild(seg);
    }
    overlay.appendChild(progress);

    // Timestamp
    const ts = document.createElement('div');
    ts.className = 'vhp-timestamp';
    overlay.appendChild(ts);

    card.appendChild(overlay);
    activeOverlay = overlay;

    // Start carousel
    startCarousel(canvas, frames, data, progress, ts);
  }

  // === 轮播逻辑 ===
  function startCarousel(canvas, frameUrls, data, progressEl, tsEl) {
    const ctx = canvas.getContext('2d');
    const images = [];
    let loaded = 0;
    let currentIndex = 0;
    let timer = null;

    const segs = progressEl.querySelectorAll('.vhp-progress-segment');
    const totalDuration = data.duration || 0;
    const frameCount = data.frameCount || frameUrls.length;

    // 预加载
    frameUrls.forEach((url, i) => {
      const img = new Image();
      img.onload = () => {
        loaded++;
        if (loaded === 1) {
          // 第一帧就绪，立即开始
          drawFrame(0);
          schedule();
        }
      };
      img.onerror = () => { loaded++; };
      img.src = url;
      images[i] = img;
    });

    function drawFrame(index) {
      const img = images[index];
      if (!img || !img.complete) return;
      canvas.width = img.naturalWidth || canvas.width;
      canvas.height = img.naturalHeight || canvas.height;
      ctx.drawImage(img, 0, 0, canvas.width, canvas.height);

      // 更新进度条
      segs.forEach((s, i) => s.classList.toggle('active', i === index));

      // 更新时间戳
      if (totalDuration > 0) {
        const sec = (totalDuration / frameCount) * (index + 0.5);
        const m = Math.floor(sec / 60);
        const s = Math.floor(sec % 60);
        tsEl.textContent = `${m}:${String(s).padStart(2, '0')}`;
      }
    }

    function schedule() {
      timer = setInterval(() => {
        currentIndex = (currentIndex + 1) % frameUrls.length;
        drawFrame(currentIndex);
      }, data.intervalMs || FRAME_INTERVAL);
    }

    // 清理函数挂载到 overlay
    activeOverlay._destroy = () => {
      clearInterval(timer);
    };
  }

  // === 加载超时 ===
  function withTimeout(promise, ms) {
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error('timeout')), ms);
      promise.then(
        v => { clearTimeout(timer); resolve(v); },
        e => { clearTimeout(timer); reject(e); }
      );
    });
  }

  // === 主 entry: 卡片 hover ===
  async function onCardHover(card) {
    const itemId = getItemId(card);
    if (!itemId) return;

    const controller = new AbortController();
    activeAbort = controller;

    try {
      const resp = await withTimeout(
        fetch(`/Plugin/VideoHoverPreview/${itemId}/Frames`, {
          signal: controller.signal
        }),
        LOAD_TIMEOUT
      );

      if (!resp.ok) return; // 无预览数据，静默放弃

      const data = await resp.json();
      if (!data.frames || data.frames.length === 0) return;

      createOverlay(card, data, data.frames);
    } catch {
      // 超时或网络错误，静默放弃
      destroyOverlay();
    }
  }

  // === DOM 监听 ===
  function setupCard(card) {
    if (card._vhpSetup) return;
    card._vhpSetup = true;

    card.addEventListener('mouseenter', () => {
      if (!isVideoCard(card)) return;
      hoverTimer = setTimeout(() => onCardHover(card), HOVER_DELAY);
    });

    card.addEventListener('mouseleave', () => {
      clearTimeout(hoverTimer);
      hoverTimer = null;
      if (activeOverlay && activeOverlay._destroy) {
        activeOverlay._destroy();
      }
      destroyOverlay();
    });
  }

  function scanCards() {
    // Emby 4.8 卡片结构: cardContent / cardBox / cardImageContainer
    const allCards = document.querySelectorAll(
      '.card, [class*="card"], [class*="Card"], [class*="item"], [class*="Item"]'
    );
    allCards.forEach(el => {
      if (getItemId(el)) setupCard(el);
    });

    // 也尝试捕获图片容器
    document.querySelectorAll('.cardImageContainer, .cardContent, .cardBox')
      .forEach(el => {
        const card = findCard(el);
        if (card && getItemId(card)) setupCard(card);
      });
  }

  // === 启动 ===
  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', () => {
      scanCards();
      new MutationObserver(scanCards).observe(document.body, {
        childList: true, subtree: true
      });
    });
  } else {
    scanCards();
    new MutationObserver(scanCards).observe(document.body, {
      childList: true, subtree: true
    });
  }

})();
```

- [ ] **Step 2: Commit**

```bash
git add VideoHoverPreview/Web/hover-preview.js
git commit -m "feat: add hover preview JavaScript"
```

---

### Task 11: 集成验证

**Files:**
- Modify: `VideoHoverPreview/Plugin.cs` (微调)

- [ ] **Step 1: 构建插件 DLL**

Run: `dotnet publish VideoHoverPreview/VideoHoverPreview.csproj -c Release -o ./build`
Expected: 输出 `VideoHoverPreview.dll` 到 `build/` 目录。

- [ ] **Step 2: 部署到 Emby**

将插件 DLL 和相关文件复制到 Emby plugins 目录:
```bash
cp -r build/* "C:/Users/Bourbon/AppData/Roaming/Emby-Server/plugins/VideoHoverPreview/"
```
需要重启 Emby Server 使插件生效。

- [ ] **Step 3: 验证插件已加载**

Run: `curl -s "http://localhost:8096/System/Plugins" | python3 -m json.tool | grep -A3 "Video Hover"`

Expected: 插件列表中包含 "Video Hover Preview"。

- [ ] **Step 4: 配置存储路径 + 测试 API**

```bash
# 验证 API 返回（首次应返回 NotFound）
curl -s "http://localhost:8096/Plugin/VideoHoverPreview/test123/Frames"
# 手动触发生成
curl -s -X POST "http://localhost:8096/Plugin/VideoHoverPreview/test123/Generate"
```

- [ ] **Step 5: 在浏览器验证前端效果**

打开 `http://localhost:8096/`，导航到媒体库，悬停在视频卡片上观察预览效果。

- [ ] **Step 6: Commit**

```bash
git add -A
git commit -m "chore: build output and integration verification"
```

---

## 风险与注意事项

1. **Emby DOM 选择器适配**: Emby 4.8.x 的 CSS 类名可能跟代码中假设的不一致。部署后需在浏览器 DevTools 中检查实际卡片元素结构，按需调整 `CARD_SELECTORS` 和 `getItemId()` 逻辑。

2. **Emby 内部 API 接口**: `ILibraryManager.GetItemList(InternalItemsQuery)` 和 `IServerWebResourceProvider` 的具体签名可能在 Emby 4.8.11.0 上略有不同。如果编译报错，需要反编译查看 Emby 实际接口签名并调整。

3. **插件 GUID**: `a1b2c3d4...` 是占位符，Emby 要求唯一 GUID。可以用 `uuidgen` 生成一个真实的。

4. **Web 资源注入**: `IHasWebResources` 的具体注入机制（自动注入所有页面还是需要指定路径）需验证。如果接口实际是 `IHasHtmlResources` 或需要在 `ConfigurationPage` 中指定，则需要相应调整。
