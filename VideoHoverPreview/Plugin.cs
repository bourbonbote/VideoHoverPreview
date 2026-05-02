using System;
using System.Diagnostics;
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
    public override string Description => "MP4 video hover preview on media cards.";
    public override Guid Id => Guid.Parse(PluginGuid);

    public static Plugin Instance { get; private set; } = null!;
    internal readonly IApplicationPaths AppPaths;

    private Storage.StorageManager? _storage;
    private Storage.DatabaseManager? _database;
    private Generation.FfmpegService? _ffmpeg;
    private Generation.FrameExtractor? _extractor;
    private AppConfig? _config;

    public AppConfig Config => _config ??= AppConfig.Load(AppPaths.ProgramDataPath);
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
        AppPaths = appPaths;
        InjectWebScript();
        EnsureFrameLink();
    }

    private string StoragePath =>
        !string.IsNullOrWhiteSpace(Config.StoragePath)
            ? Config.StoragePath
            : @"D:\embyserver-win-x64-4.8.11.0\preView";

    private Storage.StorageManager CreateStorage() => new(StoragePath);
    private Storage.DatabaseManager CreateDatabase()
    {
        var db = new Storage.DatabaseManager(StoragePath);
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

    private void EnsureFrameLink()
    {
        try
        {
            var webDir = Path.Combine(AppPaths.ProgramSystemPath, "dashboard-ui");
            var linkPath = Path.Combine(webDir, "vhp-frames");
            var targetPath = StoragePath;
            Directory.CreateDirectory(targetPath);

            try
            {
                using var rm = Process.Start(new ProcessStartInfo("cmd.exe", $"/c rmdir \"{linkPath}\"")
                { UseShellExecute = false, CreateNoWindow = true });
                rm?.WaitForExit(3000);
            }
            catch { }

            using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
            { UseShellExecute = false, CreateNoWindow = true });
            p?.WaitForExit(5000);
        }
        catch { }
    }

    private void InjectWebScript()
    {
        try
        {
            var webDir = Path.Combine(AppPaths.ProgramSystemPath, "dashboard-ui");
            var indexPath = Path.Combine(webDir, "index.html");
            if (!File.Exists(indexPath)) return;

            WriteEmbeddedResource("Web.hover-preview.js", Path.Combine(webDir, "hover-preview.js"));
            WriteEmbeddedResource("Web.hover-preview.css", Path.Combine(webDir, "hover-preview.css"));

            var html = File.ReadAllText(indexPath);

            html = html.Replace("<script src=\"/Plugin/VideoHoverPreview/Script\"></script>\n", "")
                       .Replace("<link rel=\"stylesheet\" href=\"/Plugin/VideoHoverPreview/Style\">\n", "");

            const string scriptTag = "<script src=\"/web/hover-preview.js\"></script>";
            const string styleTag = "<link rel=\"stylesheet\" href=\"/web/hover-preview.css\">";

            html = html.Replace(scriptTag, "").Replace(styleTag, "");
            while (html.Contains("\n\n\n")) html = html.Replace("\n\n\n", "\n\n");

            var injected = html.Replace("</head>", $"\n{scriptTag}\n{styleTag}\n</head>");
            File.WriteAllText(indexPath, injected);
        }
        catch { }
    }

    private void WriteEmbeddedResource(string resourceName, string outputPath)
    {
        var assembly = GetType().Assembly;
        var fullName = $"{assembly.GetName().Name}.{resourceName}";
        using var stream = assembly.GetManifestResourceStream(fullName);
        if (stream == null) return;
        using var reader = new StreamReader(stream);
        var content = reader.ReadToEnd();

        if (File.Exists(outputPath))
        {
            var existing = File.ReadAllText(outputPath);
            if (existing == content) return;
        }
        File.WriteAllText(outputPath, content);
    }

    public static void CleanupWebInjection(IApplicationPaths appPaths)
    {
        try
        {
            var webDir = Path.Combine(appPaths.ProgramSystemPath, "dashboard-ui");
            var files = new[] { "hover-preview.js", "hover-preview.css" };
            foreach (var f in files)
            {
                var path = Path.Combine(webDir, f);
                if (File.Exists(path)) File.Delete(path);
            }

            var linkPath = Path.Combine(webDir, "vhp-frames");
            try
            {
                if (Directory.Exists(linkPath))
                    Directory.Delete(linkPath, false);
            }
            catch
            {
                try { Process.Start("cmd.exe", $"/c rmdir \"{linkPath}\""); } catch { }
            }

            var indexPath = Path.Combine(webDir, "index.html");
            if (File.Exists(indexPath))
            {
                var html = File.ReadAllText(indexPath);
                html = html.Replace("<script src=\"/web/hover-preview.js\"></script>", "")
                           .Replace("<link rel=\"stylesheet\" href=\"/web/hover-preview.css\">", "")
                           .Replace("<script src=\"/Plugin/VideoHoverPreview/Script\"></script>\n", "")
                           .Replace("<link rel=\"stylesheet\" href=\"/Plugin/VideoHoverPreview/Style\">\n", "");
                while (html.Contains("\n\n\n")) html = html.Replace("\n\n\n", "\n\n");
                File.WriteAllText(indexPath, html);
            }
        }
        catch { }
    }
}
