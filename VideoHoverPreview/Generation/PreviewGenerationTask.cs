using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;
using VideoHoverPreview.Api;
using VideoHoverPreview.Configuration;
using VideoHoverPreview.Storage;

namespace VideoHoverPreview.Generation;

public class PreviewGenerationTask : IScheduledTask
{
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<PreviewGenerationTask> _logger;

    private readonly DatabaseManager _database;
    private readonly FrameExtractor _extractor;
    private readonly PluginConfiguration _config;

    public string Name => "Generate Video Hover Previews";
    public string Key => "VideoHoverPreview";
    public string Description => "Extract keyframes from videos without previews using FFmpeg.";
    public string Category => "Video Hover Preview";

    public PreviewGenerationTask(
        ILibraryManager libraryManager,
        ILogger<PreviewGenerationTask> logger)
    {
        _libraryManager = libraryManager;
        _logger = logger;

        // Emby 4.8 does not support registering custom services in DI,
        // so we access them through the Plugin singleton
        var plugin = Plugin.Instance;
        _database = plugin.Database;
        _extractor = plugin.Extractor;
        _config = plugin.PluginConfig;
    }

    public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
    {
        if (!_config.IsEnabled)
        {
            _logger.LogWarning("Storage path not configured, skipping generation");
            return;
        }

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
        _logger.LogInformation("Scanning {Count} videos", total);

        for (int i = 0; i < total; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var video = videos[i];
            var itemId = video.Id.ToString("N");

            var record = await _database.GetRecordAsync(itemId);
            if (record is { Status: PreviewStatus.Ready })
            {
                progress.Report((double)(i + 1) / total);
                continue;
            }

            _logger.LogInformation("[{I}/{Total}] Generating preview: {Path}", i + 1, total, video.Path);
            var result = await _extractor.ExtractFramesAsync(itemId, video.Path, _config);

            if (result.Success)
                await _database.UpsertStatusAsync(itemId, PreviewStatus.Ready, result.FrameCount);
            else
            {
                _logger.LogWarning("Preview generation failed: {ItemId} - {Error}", itemId, result.Error);
                await _database.UpsertStatusAsync(itemId, PreviewStatus.Failed, errorMsg: result.Error);
            }
            progress.Report((double)(i + 1) / total);
        }
        _logger.LogInformation("Preview generation task completed");
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return new[]
        {
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfo.TriggerDaily,
                TimeOfDayTicks = TimeSpan.FromHours(3).Ticks
            }
        };
    }
}
