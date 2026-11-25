using System.Runtime.InteropServices;
using static Jarvis.App.Native;

namespace Jarvis.App.Tools;

/// <summary>
/// The default speaker's volume (Windows Core Audio), and media play/pause/next/previous sent as the
/// standard WM_APPCOMMAND message to the shell, the same command a keyboard's media keys turn into.
/// </summary>
internal sealed class SoundControl(IntPtr window)
{
    public (bool Ok, string Message) Volume(string action, double? percent)
    {
        var endpoint = Endpoint();
        if (endpoint is null) return (false, "I couldn't reach the default speaker or headset.");
        try
        {
            var context = Guid.Empty;
            endpoint.GetMasterVolumeLevelScalar(out var level);
            endpoint.GetMute(out var muted);
            var now = (int)Math.Round(level * 100);
            switch (action)
            {
                case "get":
                    return (true, $"Volume is {now}%{(muted ? " and muted" : "")}.");
                case "mute":
                    endpoint.SetMute(true, ref context);
                    return (true, "Muted.");
                case "unmute":
                    endpoint.SetMute(false, ref context);
                    return (true, $"Unmuted. Volume is {now}%.");
                case "set" or "up" or "down":
                    var target = action switch
                    {
                        "set" => percent ?? now,
                        "up" => now + (percent ?? 10),
                        _ => now - (percent ?? 10),
                    };
                    target = Math.Clamp(Math.Round(target), 0, 100);
                    endpoint.SetMasterVolumeLevelScalar((float)(target / 100.0), ref context);
                    if (muted && target > 0) endpoint.SetMute(false, ref context);
                    endpoint.GetMasterVolumeLevelScalar(out var after);
                    return (true, $"Volume {Math.Round(after * 100)}%.");
                default:
                    return (false, "Volume actions are get, set, up, down, mute and unmute.");
            }
        }
        finally
        {
            Marshal.ReleaseComObject(endpoint);
        }
    }

    public (bool Ok, string Message) Media(string action)
    {
        int? command = action switch
        {
            "play_pause" or "play" or "pause" => 14,
            "next" => 11,
            "previous" => 12,
            "stop" => 13,
            _ => null,
        };
        if (command is null) return (false, "Media actions are play_pause, next, previous and stop.");
        SendMessageW(window, WM_APPCOMMAND, window, (IntPtr)(command.Value << 16));
        return (true, action switch
        {
            "next" => "Next track.",
            "previous" => "Previous track.",
            "stop" => "Stopped.",
            _ => "Done.",
        });
    }

    private static IAudioEndpointVolume? Endpoint()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out device) != 0 || device is null) return null; // render, multimedia
            var iid = typeof(IAudioEndpointVolume).GUID;
            return device.Activate(ref iid, 23, IntPtr.Zero, out var volume) == 0 ? (IAudioEndpointVolume)volume : null;
        }
        catch (COMException)
        {
            return null;
        }
        finally
        {
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
