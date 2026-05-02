using MediaBrowser.Model.Attributes;
using MediaBrowser.Model.Plugins;

namespace VideoHoverPreview.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    // Minimal config for Emby's auto-form compatibility.
    // Actual configuration is in plugins/configurations/VideoHoverPreview.json.

    [EditFolderPicker]
    public string StoragePath { get; set; } = string.Empty;

    public bool IsEnabled => true;
}
