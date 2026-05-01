using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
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
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<PreviewController> _logger;

    private readonly StorageManager _storage;
    private readonly DatabaseManager _database;
    private readonly FrameExtractor _extractor;
    private readonly PluginConfiguration _config;

    public PreviewController(
        ILibraryManager libraryManager,
        ILogger<PreviewController> logger)
    {
        _libraryManager = libraryManager;
        _logger = logger;

        // Emby 4.8 does not support registering custom services in DI,
        // so we access them through the Plugin singleton
        var plugin = Plugin.Instance;
        _storage = plugin.Storage;
        _database = plugin.Database;
        _extractor = plugin.Extractor;
        _config = plugin.PluginConfig;
    }

    [HttpGet("Script")]
    public IActionResult GetScript()
    {
        var assembly = typeof(Plugin).Assembly;
        var resourceName = $"{assembly.GetName().Name}.Web.hover-preview.js";
        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream == null) return NotFound();
        using var reader = new System.IO.StreamReader(stream);
        return Content(reader.ReadToEnd(), "application/javascript");
    }

    [HttpGet("Style")]
    public IActionResult GetStyle()
    {
        var assembly = typeof(Plugin).Assembly;
        var resourceName = $"{assembly.GetName().Name}.Web.hover-preview.css";
        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream == null) return NotFound();
        using var reader = new System.IO.StreamReader(stream);
        return Content(reader.ReadToEnd(), "text/css");
    }

    [HttpGet("{itemId}/Frames")]
    public async Task<IActionResult> GetFrames(string itemId)
    {
        if (!_config.IsEnabled)
            return StatusCode(503, new { error = "Preview feature not enabled. Configure storage path first." });

        var meta = await _storage.ReadMetaAsync(itemId);
        if (meta == null)
            return NotFound(new { error = "No preview generated for this video" });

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

    [HttpGet("{itemId}/Frame/{index:int}")]
    public IActionResult GetFrame(string itemId, int index)
    {
        var path = _storage.GetFramePath(itemId, index);
        if (!System.IO.File.Exists(path)) return NotFound();
        return PhysicalFile(path, "image/jpeg");
    }

    [HttpGet("{itemId}/Status")]
    public async Task<IActionResult> GetStatus(string itemId)
    {
        var record = await _database.GetRecordAsync(itemId);
        if (record == null)
            return NotFound(new { itemId, status = "Unknown" });
        return Ok(new { itemId, status = record.Status.ToString(), frameCount = record.FrameCount });
    }

    [HttpPost("{itemId}/Generate")]
    public async Task<IActionResult> Generate(string itemId)
    {
        if (!_config.IsEnabled)
            return BadRequest(new { error = "Configure storage path first" });

        var video = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { "Movie", "Episode", "Video" },
            IsVirtualItem = false
        }).FirstOrDefault(v => v.Id.ToString("N") == itemId);

        if (video == null || string.IsNullOrEmpty(video.Path))
            return NotFound(new { error = "Video not found" });

        _logger.LogInformation("Manual generation triggered: {ItemId}", itemId);
        var result = await _extractor.ExtractFramesAsync(itemId, video.Path, _config);

        if (result.Success)
        {
            await _database.UpsertStatusAsync(itemId, PreviewStatus.Ready, result.FrameCount);
            return Accepted(new { itemId, status = "Ready", frameCount = result.FrameCount });
        }

        await _database.UpsertStatusAsync(itemId, PreviewStatus.Failed, errorMsg: result.Error);
        return StatusCode(500, new { itemId, status = "Failed", error = result.Error });
    }
}
