using System;
using System.Collections.Generic;
using System.IO;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.Logging;
using VideoHoverPreview.Api;
using VideoHoverPreview.Configuration;
using VideoHoverPreview.Generation;
using VideoHoverPreview.Storage;

namespace VideoHoverPreview;

public class Plugin : BasePlugin<PluginConfiguration>, IHasPluginConfiguration, IServerEntryPoint
{
    private readonly IHttpServer _httpServer;

    public const string PluginName = "Video Hover Preview";
    public const string PluginGuid = "a1b2c3d4-e5f6-7890-abcd-ef1234567890";

    public override string Name => PluginName;
    public override string Description => "Auto-play video frame carousel preview on hover.";
    public override Guid Id => Guid.Parse(PluginGuid);

    public static Plugin Instance { get; private set; } = null!;

    // Service properties for access by other components
    public StorageManager Storage { get; private set; } = null!;
    public DatabaseManager Database { get; private set; } = null!;
    public FfmpegService Ffmpeg { get; private set; } = null!;
    public FrameExtractor Extractor { get; private set; } = null!;
    public PluginConfiguration PluginConfig => Configuration;

    public Plugin(
        IApplicationPaths appPaths,
        IXmlSerializer xmlSerializer,
        ILogManager logManager,
        IHttpServer httpServer)
        : base(appPaths, xmlSerializer)
    {
        Instance = this;
        _httpServer = httpServer;

        var config = Configuration;
        var storagePath = !string.IsNullOrWhiteSpace(config.StoragePath)
            ? config.StoragePath
            : Path.Combine(Path.GetTempPath(), "VideoHoverPreview");

        Storage = new StorageManager(storagePath);
        Database = new DatabaseManager(storagePath);
        Database.InitializeAsync().GetAwaiter().GetResult();
        Ffmpeg = new FfmpegService();
        Extractor = new FrameExtractor(Ffmpeg, Storage);
    }

    public void Run()
    {
        if (_httpServer is Emby.Server.Implementations.HttpServer.HttpListenerHost httpHost)
        {
            httpHost.AddParts(
                new[]
                {
                    typeof(Api.PreviewService),
                    typeof(Generation.PreviewGenerationTask)
                },
                Array.Empty<IWebSocketListener>());
        }
    }

    public void Dispose()
    {
    }
}
