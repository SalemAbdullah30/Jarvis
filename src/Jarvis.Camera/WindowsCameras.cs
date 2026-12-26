using System.Runtime.InteropServices.WindowsRuntime;
using Jarvis.Core.Vision;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace Jarvis.Camera;

/// <param name="Usb">"046d:086b": the USB maker and model. A camera keeps its role on any port.</param>
public sealed record CameraJob(string Role, string Name, string Usb);

/// <summary>This PC's webcams. Opened for one picture when the server asks, closed right after; nothing is kept.</summary>
internal sealed class WindowsCameras(IReadOnlyList<CameraJob> jobs) : ICameraSource
{
    private readonly SemaphoreSlim _one = new(1, 1);

    public sealed record Plugged(string Id, string Name, string Usb);

    /// <summary>What's plugged in now. Built-in and virtual cameras without a USB identity are left out: they have nothing stable to be known by.</summary>
    public static async Task<List<Plugged>> FindAsync()
    {
        var found = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        return [.. found.Where(d => d.IsEnabled && UsbOf(d.Id) is not null).Select(d => new Plugged(d.Id, d.Name, UsbOf(d.Id)!))];
    }

    /// <summary>"\\?\USB#VID_046D&PID_086B&MI_00#…" → "046d:086b".</summary>
    public static string? UsbOf(string id)
    {
        var m = System.Text.RegularExpressions.Regex.Match(id, "VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? $"{m.Groups[1].Value}:{m.Groups[2].Value}".ToLowerInvariant() : null;
    }

    public IReadOnlyList<CameraInfo> Cameras()
    {
        var plugged = FindAsync().GetAwaiter().GetResult();
        return [.. jobs.Select(j => new CameraInfo(j.Role, j.Role, j.Name, "", plugged.Any(p => p.Usb == j.Usb) ? null : $"the {j.Name} camera isn't connected"))];
    }

    public async Task<CameraShot> TakeAsync(string id, bool fine, CancellationToken ct)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var job = jobs.First(j => j.Role == id);
            if ((await FindAsync().ConfigureAwait(false)).Find(p => p.Usb == job.Usb) is not { } camera) return CameraShot.Failed($"the {job.Name} camera isn't connected");
            using var capture = new MediaCapture();
            await capture.InitializeAsync(new MediaCaptureInitializationSettings { VideoDeviceId = camera.Id, StreamingCaptureMode = StreamingCaptureMode.Video, PhotoCaptureSource = PhotoCaptureSource.VideoPreview });
            var (width, height) = fine ? (1920u, 1080u) : (1280u, 720u);
            var control = capture.VideoDeviceController;
            var best = control.GetAvailableMediaStreamProperties(MediaStreamType.VideoPreview).OfType<VideoEncodingProperties>()
                .Where(v => v.Width <= width && v.Height <= height).OrderByDescending(v => v.Width * v.Height).FirstOrDefault();
            if (best is not null) await control.SetMediaStreamPropertiesAsync(MediaStreamType.VideoPreview, best);
            // The first picture starts the camera; its light and focus settle before the one that counts.
            await PhotoAsync(capture).ConfigureAwait(false);
            await Task.Delay(1000, ct).ConfigureAwait(false);
            return new CameraShot(await PhotoAsync(capture).ConfigureAwait(false), null);
        }
        catch (UnauthorizedAccessException) { return CameraShot.Failed("Windows doesn't let apps use the camera (Settings, Privacy and security, Camera, \"Let desktop apps access your camera\")"); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or IOException)
        {
            return CameraShot.Failed((uint)ex.HResult is 0xC00D3704 or 0xC00D3EA3 or 0x80070020 ? "the camera is in use by another program" : $"the camera didn't work (0x{ex.HResult:X8})");
        }
        finally { _one.Release(); }
    }

    private static async Task<byte[]> PhotoAsync(MediaCapture capture)
    {
        using var stream = new InMemoryRandomAccessStream();
        await capture.CapturePhotoToStreamAsync(ImageEncodingProperties.CreateJpeg(), stream);
        var bytes = new byte[stream.Size];
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }
}
