using MediaBrowser.Model.Attributes;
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
    [EditFolderPicker]
    [Required]
    public string StoragePath { get; set; } = string.Empty;

    public PresetType Preset { get; set; } = PresetType.Standard;

    [IsAdvanced]
    public int FrameCount { get; set; } = 20;

    [IsAdvanced]
    public int FrameWidth { get; set; } = 320;

    [IsAdvanced]
    public int JpegQuality { get; set; } = 75;

    [IsAdvanced]
    public int SkipStartPercent { get; set; } = 0;

    [IsAdvanced]
    public int SkipEndPercent { get; set; } = 0;

    [IsAdvanced]
    public SamplingStrategy Sampling { get; set; } = SamplingStrategy.Uniform;

    [IsAdvanced]
    public int FixedIntervalSeconds { get; set; } = 60;

    public bool IsEnabled => !string.IsNullOrWhiteSpace(StoragePath);

    public void ApplyPreset()
    {
        if (Preset == PresetType.Custom) return;
        (FrameCount, FrameWidth, JpegQuality) = Preset switch
        {
            PresetType.Fast => (12, 240, 65),
            PresetType.HighQuality => (30, 480, 85),
            _ => (20, 320, 75)
        };
    }
}
