using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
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

    public async Task<ExtractResult> GeneratePreviewAsync(
        string itemId, string videoPath, AppConfig config)
    {
        var width = config.FrameWidth;
        if (width <= 0) width = 480;
        var clipInterval = config.ClipIntervalMinutes * 60.0;
        var clipDuration = (double)config.ClipDurationSeconds;
        if (clipInterval <= 0) clipInterval = 300;
        if (clipDuration <= 0) clipDuration = 2;

        var duration = await _ffmpeg.GetDurationAsync(videoPath);
        if (duration == null)
            return ExtractResult.Fail(itemId, "Cannot get video duration");

        var effectiveStart = duration.Value * (config.SkipStartPercent / 100.0);
        var effectiveEnd = duration.Value * (1.0 - config.SkipEndPercent / 100.0);
        var effectiveDuration = effectiveEnd - effectiveStart;
        if (effectiveDuration <= 0)
            return ExtractResult.Fail(itemId, "Effective duration is zero");

        var clipCount = Math.Max(1, (int)Math.Ceiling(duration.Value / clipInterval));
        var step = effectiveDuration / clipCount;

        _storage.EnsureItemDir(itemId);
        var tempDir = _storage.GetItemDir(itemId);
        var clipPaths = new List<string>();

        for (int i = 0; i < clipCount; i++)
        {
            var startTime = effectiveStart + step * i + (step - clipDuration) / 2.0;
            if (startTime + clipDuration > effectiveEnd)
                startTime = effectiveEnd - clipDuration;
            if (startTime < effectiveStart)
                startTime = effectiveStart;

            var clipPath = Path.Combine(tempDir, $"clip_{i:D2}.mp4");
            var result = await _ffmpeg.ExtractClipAsync(
                videoPath, clipPath, TimeSpan.FromSeconds(startTime), clipDuration, width);
            if (result.ExitCode != 0)
                return ExtractResult.Fail(itemId, $"Clip {i + 1}/{clipCount} failed: {result.StdError}");
            clipPaths.Add(clipPath);
        }

        // Concat clips into preview.mp4
        var previewPath = Path.Combine(tempDir, "preview.mp4");
        var concatResult = await _ffmpeg.ConcatClipsAsync(clipPaths, previewPath);
        if (concatResult.ExitCode != 0)
            return ExtractResult.Fail(itemId, $"Concat failed: {concatResult.StdError}");

        // Clean up temp clips
        foreach (var p in clipPaths)
        {
            try { File.Delete(p); } catch { }
        }

        var meta = new FrameMetadata(itemId, DateTime.UtcNow.ToString("o"),
            clipCount, width, 0, duration.Value, 300);
        await _storage.SaveMetaAsync(itemId, meta);
        return ExtractResult.Ok(itemId, clipCount);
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
