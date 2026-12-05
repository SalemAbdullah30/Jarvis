using System.Diagnostics;
using static Jarvis.App.Native;

namespace Jarvis.App.Hud;

/// <summary>
/// Opens the HUD as a frameless Edge app window with its own private profile (data/hud-profile),
/// so it never mixes with the owner's Brave tabs and JARVIS can close it cleanly (e.g. when a game starts).
/// </summary>
internal sealed class HudWindow(string profileFolder, Action<string> log)
{
    private Process? _process;

    public bool IsOpen => _process is { HasExited: false };
    public int? ProcessId => IsOpen ? _process!.Id : null;

    public string? Open(string url, int width = 1600, int height = 920)
    {
        if (IsOpen)
        {
            _process!.Refresh();
            var hwnd = _process.MainWindowHandle;
            if (hwnd != IntPtr.Zero)
            {
                if (IsIconic(hwnd)) ShowWindowAsync(hwnd, SW_RESTORE);
                SetForegroundWindow(hwnd); // Salem just clicked the orb or asked for it
            }
            return null;
        }
        var edge = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe"),
        }.FirstOrDefault(File.Exists);
        if (edge is null) return "Microsoft Edge isn't installed, and the HUD opens in an Edge app window.";
        Directory.CreateDirectory(profileFolder);
        var info = new ProcessStartInfo(edge) { UseShellExecute = false };
        foreach (var arg in new[]
                 {
                     $"--app={url}", $"--user-data-dir={profileFolder}", $"--window-size={width},{height}",
                     "--no-first-run", "--no-default-browser-check", "--disable-extensions", "--disable-sync",
                     "--disable-features=Translate,msEdgeSidebarV2,EdgeCollections", "--force-dark-mode",
                 })
            info.ArgumentList.Add(arg);
        try
        {
            _process = Process.Start(info);
            log($"HUD opened (Edge app window, pid {_process?.Id}).");
            return _process is null ? "the HUD window didn't start." : null;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return $"the HUD window couldn't start: {ex.Message}";
        }
    }

    public void Close(string why)
    {
        if (!IsOpen) return;
        try
        {
            _process!.CloseMainWindow();
            if (!_process.WaitForExit(2500)) _process.Kill(entireProcessTree: true);
            log($"HUD closed ({why}).");
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            _process?.Dispose();
            _process = null;
        }
    }
}
