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

    /// <summary>Apply preset values to advanced params.</summary>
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
