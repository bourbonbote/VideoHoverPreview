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

    private void InjectWebScript()
    {
        try
        {
            // _appPaths.ProgramSystemPath = D:\...\system\
            var indexPath = Path.Combine(_appPaths.ProgramSystemPath, "dashboard-ui", "index.html");

            if (!File.Exists(indexPath)) return;

            var html = File.ReadAllText(indexPath);
            const string scriptTag = "<script src=\"/Plugin/VideoHoverPreview/Script\"></script>";
            const string styleTag = "<link rel=\"stylesheet\" href=\"/Plugin/VideoHoverPreview/Style\">";

            if (html.Contains(scriptTag)) return;

            var injected = html.Replace("</head>", $"{scriptTag}\n{styleTag}\n</head>");
            File.WriteAllText(indexPath, injected);
        }
        catch
        {
            // Best-effort injection
        }
    }
}
