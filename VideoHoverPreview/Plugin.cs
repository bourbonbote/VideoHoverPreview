using System;
using System.IO;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using VideoHoverPreview.Configuration;

namespace VideoHoverPreview;

public class Plugin : BasePlugin<PluginConfiguration>, IHasPluginConfiguration
{
    public const string PluginName = "Video Hover Preview";
    public const string PluginGuid = "a1b2c3d4-e5f6-7890-abcd-ef1234567890";

    public override string Name => PluginName;
    public override string Description => "Auto-play video frame carousel preview on hover.";
    public override Guid Id => Guid.Parse(PluginGuid);

    public static Plugin Instance { get; private set; } = null!;
    private readonly IApplicationPaths _appPaths;

    // Lazy-initialized services — Configuration (StoragePath) is not available in constructor
    private Storage.StorageManager? _storage;
    private Storage.DatabaseManager? _database;
    private Generation.FfmpegService? _ffmpeg;
    private Generation.FrameExtractor? _extractor;

    public Storage.StorageManager Storage => _storage ??= CreateStorage();
    public Storage.DatabaseManager Database => _database ??= CreateDatabase();
    public Generation.FfmpegService Ffmpeg => _ffmpeg ??= new Generation.FfmpegService();
    public Generation.FrameExtractor Extractor => _extractor ??= new Generation.FrameExtractor(Ffmpeg, Storage);
    public PluginConfiguration PluginConfig => Configuration;

    public Plugin(
        IApplicationPaths appPaths,
        IXmlSerializer xmlSerializer)
        : base(appPaths, xmlSerializer)
    {
        Instance = this;
        _appPaths = appPaths;
        InjectWebScript();
    }

    private Storage.StorageManager CreateStorage()
    {
        var path = !string.IsNullOrWhiteSpace(Configuration.StoragePath)
            ? Configuration.StoragePath
            : Path.Combine(Path.GetTempPath(), "VideoHoverPreview");
        return new Storage.StorageManager(path);
    }

    private Storage.DatabaseManager CreateDatabase()
    {
        var path = !string.IsNullOrWhiteSpace(Configuration.StoragePath)
            ? Configuration.StoragePath
            : Path.Combine(Path.GetTempPath(), "VideoHoverPreview");
        var db = new Storage.DatabaseManager(path);
        db.InitializeAsync().GetAwaiter().GetResult();
        return db;
    }

    public void ResetStorage()
    {
        _database?.Dispose();
        _database = null;
        _storage = null;
    }

    public new void SaveConfiguration() => base.SaveConfiguration();

    private void InjectWebScript()
    {
        try
        {
            var webDir = Path.Combine(_appPaths.ProgramSystemPath, "dashboard-ui");
            var indexPath = Path.Combine(webDir, "index.html");
            if (!File.Exists(indexPath)) return;

            // Write static files from embedded resources
            WriteEmbeddedResource("Web.hover-preview.js", Path.Combine(webDir, "hover-preview.js"));
            WriteEmbeddedResource("Web.hover-preview.css", Path.Combine(webDir, "hover-preview.css"));
            WriteEmbeddedResource("Web.config.html", Path.Combine(webDir, "vhp-config.html"));

            var html = File.ReadAllText(indexPath);

            // Clean up old-style injection if present
            if (html.Contains("/Plugin/VideoHoverPreview/Script"))
            {
                html = html.Replace("<script src=\"/Plugin/VideoHoverPreview/Script\"></script>\n", "")
                           .Replace("<link rel=\"stylesheet\" href=\"/Plugin/VideoHoverPreview/Style\">\n", "");
            }

            // Inject script/style tags into index.html
            const string scriptTag = "<script src=\"/web/hover-preview.js\"></script>";
            const string styleTag = "<link rel=\"stylesheet\" href=\"/web/hover-preview.css\">";

            if (html.Contains(scriptTag)) return;

            var injected = html.Replace("</head>", $"{scriptTag}\n{styleTag}\n</head>");
            File.WriteAllText(indexPath, injected);
        }
        catch { }
    }

    private void WriteEmbeddedResource(string resourceName, string outputPath)
    {
        if (File.Exists(outputPath)) return; // Don't overwrite - users may customize
        var assembly = GetType().Assembly;
        var fullName = $"{assembly.GetName().Name}.{resourceName}";
        using var stream = assembly.GetManifestResourceStream(fullName);
        if (stream == null) return;
        using var reader = new StreamReader(stream);
        File.WriteAllText(outputPath, reader.ReadToEnd());
    }
}
