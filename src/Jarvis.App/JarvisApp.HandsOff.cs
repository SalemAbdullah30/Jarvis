using Jarvis.Core.Gaming;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>
/// Hands off for games with a kernel anti-cheat. Call of Duty sat at "Connecting to online services" while JARVIS
/// ran and connected once he was closed. Anti-cheats (Ricochet, Vanguard, Easy Anti-Cheat, BattlEye) refuse to go
/// online when another program reaches into the PC, so for those games JARVIS lets go of everything until the game
/// closes: the mouse button and keyboard (Raw Input), the shortcuts, the clipboard listener, the microphone and
/// the wake word, and every window read. He keeps only the handle-free check for whether the game is still running.
/// "Play Call of Duty" lets go before the game even starts.
/// </summary>
internal sealed partial class JarvisApp
{
    /// <summary>The game JARVIS is keeping his hands off for, or null.</summary>
    private string? _handsOffFor;

    /// <summary>Set when he launched a hands-off game: hands off from that moment, until it's seen running and closes (or never starts).</summary>
    private DateTime _handsOffArmedUntil = DateTime.MinValue;

    private bool IsHandsOffGame(string pathOrName)
    {
        if (!_config.Gaming.HandsOff) return false;
        if (HandsOff.Matches(pathOrName, _config.Gaming.HandsOffGames)) return true;
        // A game with Easy Anti-Cheat or BattlEye in its folder has one too.
        try
        {
            if (Path.GetDirectoryName(pathOrName) is not { } dir || !Directory.Exists(dir)) return false;
            for (var d = new DirectoryInfo(dir); d is not null && d.Parent is not null && !d.Name.Equals("common", StringComparison.OrdinalIgnoreCase); d = d.Parent)
                if (HandsOff.AntiCheatFolders.Any(f => Directory.Exists(Path.Combine(d.FullName, f)))) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        return false;
    }

    /// <summary>"Play Call of Duty": hands off right away, before the game and its anti-cheat start.</summary>
    private void OnGameLaunched(string words)
    {
        if (!IsHandsOffGame(words)) return;
        _ = OnUi(() =>
        {
            _handsOffArmedUntil = DateTime.UtcNow.AddMinutes(3);
            EnterHandsOff(GameName(words));
            return true;
        });
    }

    private void CheckHandsOff(IReadOnlyList<string> games)
    {
        var game = games.FirstOrDefault(IsHandsOffGame);
        if (game is not null) _handsOffArmedUntil = DateTime.MinValue; // it's running: hands off until it closes
        if (game is not null) EnterHandsOff(GameName(game));
        else if (_handsOffFor is not null && DateTime.UtcNow >= _handsOffArmedUntil) LeaveHandsOff();
    }

    private static string GameName(string pathOrWords)
    {
        foreach (var name in new[] { "Call of Duty", "Valorant", "Fortnite", "Apex Legends", "Rainbow Six", "Battlefield", "Escape from Tarkov", "PUBG", "Destiny 2", "Overwatch", "Marvel Rivals" })
            if (pathOrWords.Contains(name, StringComparison.OrdinalIgnoreCase)) return name;
        var folder = Path.GetFileName(Path.GetDirectoryName(pathOrWords) ?? "");
        return folder.Length > 0 && !folder.StartsWith('_') ? folder : Path.GetFileNameWithoutExtension(pathOrWords);
    }

    private void EnterHandsOff(string game)
    {
        if (_handsOffFor is not null) return;
        _handsOffFor = game;
        // The turn that launched the game ("play Battlefield 6") is finishing: it isn't stopped, so its reply still
        // comes and it ends normally. Only listening stops, below.
        EndGuide();
        EndTalkMode($"{game} has an anti-cheat");
        Handle(_ptt.Cancel(DateTime.UtcNow)); // stop listening, nothing heard is used: the mic closes
        // Let go of the input JARVIS listens to. Raw Input is read-only, but an anti-cheat counts any listener.
        var remove = new RAWINPUTDEVICE
        {
            usUsagePage = 0x01,
            usUsage = _key.Device == Jarvis.Core.Input.InputDevice.Mouse ? (ushort)0x02 : (ushort)0x06,
            dwFlags = RIDEV_REMOVE,
            hwndTarget = IntPtr.Zero,
        };
        var released = RegisterRawInputDevices([remove], 1, (uint)System.Runtime.InteropServices.Marshal.SizeOf<RAWINPUTDEVICE>());
        ReleaseEveryday();
        MaintainWakeWord();
        MaintainSpeechServer();
        _log.Write($"Hands off: {game} has an anti-cheat, so JARVIS lets go until it closes: no {_key.DisplayName}" +
                   $"{(released ? "" : " (Windows didn't release it)")}, no shortcuts, no clipboard, no mic, no window reading. Push-to-talk is back when the game closes.");
        RefreshTray($"Hands off while {game} runs");
        // Said so it doesn't look broken: the button makes no sound in the game because JARVIS isn't listening to it.
        _tray?.ShowMessage("JARVIS hands off", HandsOff.Started(game, _key.DisplayName));
    }

    private void LeaveHandsOff()
    {
        var game = _handsOffFor;
        if (game is null) return;
        _handsOffFor = null;
        _handsOffArmedUntil = DateTime.MinValue;
        RegisterRawInput();
        RestoreEveryday();
        MaintainWakeWord();
        _log.Write($"Hands off over ({game} closed): {_key.DisplayName}, shortcuts and the clipboard are back.");
        RefreshTray();
        // Back: a notification, and one short line once nothing else is going on.
        var back = HandsOff.Over(game, _key.DisplayName);
        if (_mode != Jarvis.Core.Modes.PerformanceMode.Gaming && !_busy && _ptt.State == Jarvis.Core.Input.PttState.Idle) SpeakAside(back, chime: true);
        else _tray?.ShowMessage("JARVIS", back);
    }
}
