using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace VideoHoverPreview.Generation;

public class FfmpegService
{
    private readonly string _ffmpegPath;

    public FfmpegService(string ffmpegPath = "ffmpeg")
    {
        _ffmpegPath = ffmpegPath;
    }

    public async Task<bool> IsAvailableAsync()
    {
        try
        {
            var result = await RunAsync("-version", timeoutMs: 5000);
            return result.ExitCode == 0;
        }
        catch { return false; }
    }

    public async Task<FrameResult> ExtractClipAsync(
        string videoPath, string outputPath,
        TimeSpan startTime, double durationSeconds, int width)
    {
        var args = $"-ss {startTime.TotalSeconds:F3} -t {durationSeconds:F3} -i \"{videoPath}\" " +
                   $"-vf \"scale={width}:-2:flags=lanczos,format=yuv420p\" " +
                   $"-an -c:v libx264 -preset ultrafast -crf 28 " +
                   $"-movflags +faststart \"{outputPath}\" -y";
        return await RunAsync(args, timeoutMs: 60000);
    }

    public async Task<FrameResult> ConcatClipsAsync(
        List<string> clipPaths, string outputPath)
    {
        var listPath = outputPath + ".txt";
        var lines = new List<string>();
        foreach (var p in clipPaths)
            lines.Add($"file '{p.Replace("'", "'\\''")}'");
        await File.WriteAllTextAsync(listPath, string.Join("\n", lines));

        var args = $"-f concat -safe 0 -i \"{listPath}\" -c copy \"{outputPath}\" -y";
        var result = await RunAsync(args, timeoutMs: 120000);

        try { File.Delete(listPath); } catch { }
        return result;
    }

    public async Task<double?> GetDurationAsync(string videoPath)
    {
        var args = $"-v error -show_entries format=duration " +
                   $"-of csv=p=0 \"{videoPath}\"";
        var ffprobePath = _ffmpegPath == "ffmpeg"
            ? "ffprobe"
            : Path.Combine(Path.GetDirectoryName(_ffmpegPath)!, "ffprobe");
        var result = await RunAsync(args, timeoutMs: 15000, executable: ffprobePath);
        if (result.ExitCode == 0 && double.TryParse(result.StdOut?.Trim(), out var d))
            return d;
        return null;
    }

    private async Task<FrameResult> RunAsync(string arguments, int timeoutMs,
        string? executable = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = executable ?? _ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = new Process { StartInfo = psi };
        process.Start();
        var outTask = process.StandardOutput.ReadToEndAsync();
        var errTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeoutMs))
        {
            process.Kill();
            return new FrameResult(-1, string.Empty, $"FFmpeg timeout ({timeoutMs}ms)");
        }
        return new FrameResult(process.ExitCode, await outTask, await errTask);
    }
}

public record FrameResult(int ExitCode, string StdOut, string StdError);
