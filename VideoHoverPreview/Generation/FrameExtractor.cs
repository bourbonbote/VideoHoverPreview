using System;
using System.Collections.Generic;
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

    public async Task<ExtractResult> ExtractFramesAsync(
        string itemId, string videoPath, PluginConfiguration config)
    {
        config.ApplyPreset();
        var frameCount = config.FrameCount;
        var width = config.FrameWidth;
        var quality = config.JpegQuality;

        var duration = await _ffmpeg.GetDurationAsync(videoPath);
        if (duration == null)
            return ExtractResult.Fail(itemId, "Cannot get video duration");

        var effectiveStart = duration.Value * (config.SkipStartPercent / 100.0);
        var effectiveEnd = duration.Value * (1.0 - config.SkipEndPercent / 100.0);
        if (effectiveEnd - effectiveStart <= 0)
            return ExtractResult.Fail(itemId, "Effective duration is zero");

        var timestamps = config.Sampling switch
        {
            SamplingStrategy.Uniform => UniformTimestamps(effectiveStart, effectiveEnd, frameCount),
            SamplingStrategy.FixedInterval => FixedIntervalTimestamps(effectiveStart, effectiveEnd, config.FixedIntervalSeconds),
            _ => UniformTimestamps(effectiveStart, effectiveEnd, frameCount)
        };

        _storage.EnsureItemDir(itemId);
        for (int i = 0; i < timestamps.Count; i++)
        {
            var outPath = _storage.GetFramePath(itemId, i + 1);
            var result = await _ffmpeg.ExtractFrameAsync(
                videoPath, outPath, TimeSpan.FromSeconds(timestamps[i]), width, quality);
            if (result.ExitCode != 0)
                return ExtractResult.Fail(itemId, $"Frame {i + 1}/{timestamps.Count} extraction failed: {result.StdError}");
        }

        var meta = new FrameMetadata(itemId, DateTime.UtcNow.ToString("o"),
            timestamps.Count, width, 0, duration.Value, 120);
        await _storage.SaveMetaAsync(itemId, meta);
        return ExtractResult.Ok(itemId, timestamps.Count);
    }

    private static List<double> UniformTimestamps(double start, double end, int count)
    {
        var list = new List<double>(count);
        var step = (end - start) / count;
        for (int i = 0; i < count; i++)
            list.Add(start + step * (i + 0.5));
        return list;
    }

    private static List<double> FixedIntervalTimestamps(double start, double end, int intervalSeconds)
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
