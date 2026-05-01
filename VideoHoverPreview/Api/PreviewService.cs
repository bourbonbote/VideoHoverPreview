using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Services;
using VideoHoverPreview.Generation;
using VideoHoverPreview.Storage;

namespace VideoHoverPreview.Api;

// === Request/Response DTOs ===

[Route("/Plugin/VideoHoverPreview/{ItemId}/Frames", "GET")]
public class GetFramesRequest : IReturn<GetFramesResponse>
{
    public string ItemId { get; set; } = string.Empty;
}

public class GetFramesResponse
{
    public string ItemId { get; set; } = string.Empty;
    public int FrameCount { get; set; }
    public int FrameWidth { get; set; }
    public double Duration { get; set; }
    public int IntervalMs { get; set; }
    public List<string> Frames { get; set; } = new();
}

[Route("/Plugin/VideoHoverPreview/Script", "GET")]
public class GetScriptRequest : IReturn<string> { }

[Route("/Plugin/VideoHoverPreview/Style", "GET")]
public class GetStyleRequest : IReturn<string> { }

[Route("/Plugin/VideoHoverPreview/{ItemId}/Status", "GET")]
public class GetStatusRequest : IReturn<StatusResponse>
{
    public string ItemId { get; set; } = string.Empty;
}

public class StatusResponse
{
    public string ItemId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int FrameCount { get; set; }
}

[Route("/Plugin/VideoHoverPreview/{ItemId}/Generate", "POST")]
public class GenerateRequest : IReturn<StatusResponse>
{
    public string ItemId { get; set; } = string.Empty;
}

// === Config DTOs ===
[Route("/Plugin/VideoHoverPreview/Config", "GET")]
public class GetConfigRequest : IReturn<object> { }

[Route("/Plugin/VideoHoverPreview/Config", "POST")]
public class SetConfigRequest : IReturn<object>
{
    public string StoragePath { get; set; } = string.Empty;
}

// === Frame endpoint DTO ===
[Route("/Plugin/VideoHoverPreview/{ItemId}/Frame/{Index}", "GET")]
public class GetFrameRequest : IReturn<byte[]>
{
    public string ItemId { get; set; } = string.Empty;
    public int Index { get; set; }
}

// === Helper: wraps string/byte content with content type for IHttpResult ===
internal class HttpContentResult : IHttpResult, IAsyncStreamWriter
{
    private readonly byte[] _data;

    public HttpContentResult(string content, string contentType)
        : this(Encoding.UTF8.GetBytes(content ?? string.Empty), contentType) { }

    public HttpContentResult(byte[] data, string contentType)
    {
        _data = data;
        ContentType = contentType;
        Status = 200;
        StatusCode = HttpStatusCode.OK;
    }

    public int Status { get; set; }
    public HttpStatusCode StatusCode { get; set; }
    public string ContentType { get; set; } = string.Empty;
    public IRequest? RequestContext { get; set; }
    public IDictionary<string, string> Headers { get; set; } = new Dictionary<string, string>();

    public async Task WriteToAsync(IResponse response, CancellationToken cancellationToken)
    {
        if (_data.Length > 0)
        {
            response.SetContentLength(_data.Length);
            await response.OutputWriter.WriteAsync(_data, cancellationToken);
        }
    }
}

// === Service ===

public class PreviewService : BaseApiService
{
    private StorageManager Storage => Plugin.Instance.Storage;
    private DatabaseManager Database => Plugin.Instance.Database;
    private FrameExtractor Extractor => Plugin.Instance.Extractor;
    private Configuration.PluginConfiguration Config => Plugin.Instance.PluginConfig;

    public object Get(GetFramesRequest request)
    {
        if (!Config.IsEnabled)
            return Error(HttpStatusCode.ServiceUnavailable, "Preview feature not enabled. Configure storage path first.");

        var meta = Storage.ReadMetaAsync(request.ItemId).GetAwaiter().GetResult();
        if (meta == null)
            return Error(HttpStatusCode.NotFound, "No preview generated for this video");

        var framePaths = Storage.GetFramePaths(request.ItemId);
        var frames = framePaths.Select((_, i) =>
            $"/Plugin/VideoHoverPreview/{request.ItemId}/Frame/{i + 1}").ToList();

        return new GetFramesResponse
        {
            ItemId = meta.ItemId,
            FrameCount = meta.FrameCount,
            FrameWidth = meta.Width,
            Duration = meta.DurationSeconds,
            IntervalMs = meta.IntervalMs,
            Frames = frames
        };
    }

    public object Get(GetScriptRequest request)
    {
        var content = GetEmbeddedResource("Web.hover-preview.js");
        if (content == null)
            return Error(HttpStatusCode.NotFound, "Script not found");
        return new HttpContentResult(content, "application/javascript");
    }

    public object Get(GetStyleRequest request)
    {
        var content = GetEmbeddedResource("Web.hover-preview.css");
        if (content == null)
            return Error(HttpStatusCode.NotFound, "Style not found");
        return new HttpContentResult(content, "text/css");
    }

    public async Task<object> Get(GetFrameRequest request)
    {
        var path = Storage.GetFramePath(request.ItemId, request.Index);
        if (!File.Exists(path))
            return Error(HttpStatusCode.NotFound, "Frame not found");

        var response = Request.Response;
        response.ContentType = "image/jpeg";
        await response.TransmitFile(path, 0, -1, FileShareMode.Read, Request.CancellationToken);
        // Return empty result after TransmitFile to prevent double-write
        return new HttpContentResult(Array.Empty<byte>(), "image/jpeg");
    }

    public object Get(GetStatusRequest request)
    {
        var record = Database.GetRecordAsync(request.ItemId).GetAwaiter().GetResult();
        if (record == null)
            return Error(HttpStatusCode.NotFound, "Unknown video");
        return new StatusResponse
        {
            ItemId = request.ItemId,
            Status = record.Status.ToString(),
            FrameCount = record.FrameCount
        };
    }

    public object Post(GenerateRequest request)
    {
        if (!Config.IsEnabled)
            return Error(HttpStatusCode.BadRequest, "Configure storage path first");

        var video = LibraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { "Movie", "Episode", "Video" },
            IsVirtualItem = false
        }).FirstOrDefault(v => v.Id.ToString("N") == request.ItemId);

        if (video == null || string.IsNullOrEmpty(video.Path))
            return Error(HttpStatusCode.NotFound, "Video not found");

        Logger.Info("Manual generation triggered: {0}", request.ItemId);
        var result = Extractor.ExtractFramesAsync(request.ItemId, video.Path, Config).GetAwaiter().GetResult();

        if (result.Success)
        {
            Database.UpsertStatusAsync(request.ItemId, PreviewStatus.Ready, result.FrameCount).GetAwaiter().GetResult();
            return new StatusResponse { ItemId = request.ItemId, Status = "Ready", FrameCount = result.FrameCount };
        }

        Database.UpsertStatusAsync(request.ItemId, PreviewStatus.Failed, errorMsg: result.Error).GetAwaiter().GetResult();
        return Error(HttpStatusCode.InternalServerError, result.Error ?? "Generation failed");
    }

    public object Get(GetConfigRequest request)
    {
        var config = Plugin.Instance.PluginConfig;
        return new
        {
            storagePath = config.StoragePath,
            preset = config.Preset.ToString(),
            frameCount = config.FrameCount,
            frameWidth = config.FrameWidth,
            jpegQuality = config.JpegQuality,
            isEnabled = config.IsEnabled
        };
    }

    public object Post(SetConfigRequest request)
    {
        var plugin = Plugin.Instance;
        var config = plugin.PluginConfig;
        config.StoragePath = request.StoragePath;

        // Persist to XML
        plugin.SaveConfiguration();

        // Re-initialize storage/database with new path
        plugin.ResetStorage();

        return new { storagePath = config.StoragePath, isEnabled = config.IsEnabled };
    }

    // --- helpers ---

    private static object Error(HttpStatusCode statusCode, string message)
    {
        var json = JsonSerializer.Serialize(new { error = message });
        return new HttpContentResult(json, "application/json")
        {
            Status = (int)statusCode,
            StatusCode = statusCode
        };
    }

    private string? GetEmbeddedResource(string name)
    {
        var assembly = typeof(Plugin).Assembly;
        var resourceName = $"{assembly.GetName().Name}.{name}";
        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream == null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
