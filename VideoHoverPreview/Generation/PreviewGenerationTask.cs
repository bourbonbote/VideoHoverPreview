using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Tasks;
using VideoHoverPreview.Configuration;
using VideoHoverPreview.Storage;

namespace VideoHoverPreview.Generation;

public class PreviewGenerationTask : IScheduledTask
{
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger _logger;

    public string Name => "Generate Video Hover Previews";
    public string Key => "VideoHoverPreview";
    public string Description => "Extract keyframes from videos without previews using FFmpeg.";
    public string Category => "Video Hover Preview";

    public PreviewGenerationTask(
        ILibraryManager libraryManager,
        ILogManager logManager)
    {
        _libraryManager = libraryManager;
        _logger = logManager.GetLogger("VideoHoverPreview");

        // Emby can't inject custom plugin services; access via Plugin.Instance
    }

    public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
    {
        var plugin = Plugin.Instance;
        var config = plugin.PluginConfig;
        var database = plugin.Database;
        var extractor = plugin.Extractor;

        if (!config.IsEnabled)
        {
            _logger.Info("Storage path not configured, skipping generation");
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
        _logger.Info("Scanning {0} videos", total);

        for (int i = 0; i < total; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var video = videos[i];
            var itemId = video.Id.ToString("N");

            var record = await database.GetRecordAsync(itemId);
            if (record is { Status: PreviewStatus.Ready })
            {
                progress.Report((double)(i + 1) / total);
                continue;
            }

            _logger.Info("[{0}/{1}] Generating preview: {2}", i + 1, total, video.Path);
            var result = await extractor.ExtractFramesAsync(itemId, video.Path, config);

            if (result.Success)
                await database.UpsertStatusAsync(itemId, PreviewStatus.Ready, result.FrameCount);
            else
            {
                _logger.Warn("Preview generation failed: {0} - {1}", itemId, result.Error);
                await database.UpsertStatusAsync(itemId, PreviewStatus.Failed, errorMsg: result.Error);
            }
            progress.Report((double)(i + 1) / total);
        }
        _logger.Info("Preview generation task completed");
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
