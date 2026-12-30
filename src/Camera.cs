using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SpinCounter;

public static class Camera
{
    public const string WindowSource = "iVCam window (camera driver fallback)";

    static string IVCamWindow()
    {
        foreach (var proc in Process.GetProcessesByName("iVCam"))
        {
            using (proc)
            {
                var handle = proc.MainWindowHandle;
                if (handle != IntPtr.Zero) return "hwnd=" + handle.ToInt64();
            }
        }
        throw new IOException("Open the iVCam window and keep it visible while counting.");
    }

    static string Executable()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            @"chocolatey\lib\ffmpeg-full\tools\ffmpeg\bin\ffmpeg.exe");
        if (File.Exists(local)) return local;
        return File.Exists(installed) ? installed : "ffmpeg.exe";
    }

    static Process Run(params string[] args)
    {
        var info = new ProcessStartInfo(Executable())
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("Could not start FFmpeg.");
    }

    static void Stop(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public static IEnumerable<string> ParseDevices(string text)
    {
        var matches = Regex.Matches(text, "\"([^\"]+)\" \\((video|audio|none)\\)");
        for (int i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            string name = m.Groups[1].Value;
            string kind = m.Groups[2].Value;
            if (kind == "audio") continue;
            // Some video drivers can't be opened during enumeration but
            // still advertise a video capture category in the device path.
            int end = i+1 < matches.Count ? matches[i+1].Index : text.Length;
            string details = text[m.Index..end];
            if (kind == "video" || name.Contains("ivcam", StringComparison.OrdinalIgnoreCase)
                || details.Contains("{860BB310-5D01-11D0-BD3B-00A0C911CE86}",StringComparison.OrdinalIgnoreCase)
                || details.Contains("{65e8773d-8f56-11d0-a3b9-00a0c9223196}",StringComparison.OrdinalIgnoreCase))
                yield return name;
        }
    }

    public static async Task<string[]> Devices()
    {
        using var p = Run("-nostdin", "-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy");
        using var limit = new CancellationTokenSource(6500);
        using var cancel = limit.Token.Register(() => Stop(p));
        string output = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (limit.IsCancellationRequested) throw new TimeoutException("Camera search timed out. Try again.");
        return ParseDevices(output).Distinct().OrderByDescending(n => n.Contains("ivcam", StringComparison.OrdinalIgnoreCase))
            .Append(WindowSource).ToArray();
    }

    // No audio, no recording. Read complete frames into a reusable buffer.
    public static async Task Stream(string name, Action<byte[]> consume, CancellationToken token, bool test = false)
    {
        string[] input = test ? ["-f", "lavfi", "-i", "testsrc2=size=480x360:rate=30:duration=1"] :
            name == WindowSource ? ["-f", "gdigrab", "-framerate", "15", "-draw_mouse", "0", "-i", IVCamWindow()] :
            ["-rtbufsize", "48M", "-f", "dshow", "-i", "video=" + name];
        using var p = Run(["-nostdin", "-hide_banner", "-loglevel", "error", "-filter_threads", "1",
            "-threads", "2", .. input, "-an", "-vf",
            "fps=15,scale=640:360:force_original_aspect_ratio=decrease:flags=fast_bilinear,pad=640:360:(ow-iw)/2:(oh-ih)/2,format=bgr24",
            "-threads", "1", "-f", "rawvideo", "pipe:1"]);
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var cancel = guard.Token.Register(() => Stop(p));
        var errors = p.StandardError.ReadToEndAsync();
        try
        {
            var bytes = new byte[Vision.Bytes];
            guard.CancelAfter(9000);
            while (!token.IsCancellationRequested)
            {
                try { await p.StandardOutput.BaseStream.ReadExactlyAsync(bytes, guard.Token); }
                catch (EndOfStreamException) { break; }
                guard.CancelAfter(3500);
                consume(bytes);
            }
            await p.WaitForExitAsync(guard.Token);
            var reason = await errors;
            if (!test && !token.IsCancellationRequested)
                throw new IOException(name == WindowSource
                    ? "Keep the iVCam window open and reconnect."
                    : name.Contains("ivcam", StringComparison.OrdinalIgnoreCase) && (reason.Contains("BindToObject") || reason.Contains("Could not find video device"))
                    ? "Driver unavailable. Select the iVCam window and keep it open."
                    : "Check camera permissions and close other camera apps.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("No video. Check your camera connection.");
        }
        finally { Stop(p); }
    }
}

