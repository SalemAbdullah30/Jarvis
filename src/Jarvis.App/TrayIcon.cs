using System.Runtime.InteropServices;
using Jarvis.Core.Infrastructure;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>The orb in the notification area. Its colour shows the state; its tooltip says it in words.</summary>
internal sealed class TrayIcon : IDisposable
{
    public const uint CallbackMessage = WM_APP + 1;
    private const uint IconId = 1;

    private readonly IntPtr _window;
    private readonly Dictionary<OrbState, IntPtr> _icons = [];
    private OrbState _state = OrbState.Ready;
    private string _tooltip = "JARVIS";
    private bool _added;

    public TrayIcon(IntPtr window)
    {
        _window = window;
        var size = Math.Max(16, GetSystemMetrics(SM_CXSMICON));
        foreach (var state in Enum.GetValues<OrbState>())
        {
            var bits = OrbIcon.Build(size, state);
            _icons[state] = CreateIconFromResourceEx(bits, (uint)bits.Length, true, 0x00030000, size, size, 0);
        }
    }

    public void Show()
    {
        var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        _added = Shell_NotifyIconW(NIM_ADD, ref data);
        data.uTimeoutOrVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIconW(NIM_SETVERSION, ref data);
    }

    /// <summary>Explorer restarted and lost every tray icon; add ours again.</summary>
    public void Recreate()
    {
        _added = false;
        Show();
    }

    public void Update(OrbState state, string tooltip)
    {
        _state = state;
        _tooltip = tooltip;
        if (!_added) return;
        var data = Data(NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    /// <summary>
    /// A quiet notification with JARVIS's reply. No sound, and Windows holds it back during
    /// fullscreen games and Focus Assist, so it never interrupts a game.
    /// </summary>
    public bool ShowMessage(string title, string text, Action? onClick = null)
    {
        if (!_added) return false;
        _onClick = onClick; // a newer notification replaces the old one, and what clicking it did
        var data = Data(NIF_INFO);
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = text.Length > 255 ? text[..254] + "…" : text;
        data.dwInfoFlags = NIIF_NOSOUND;
        return Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    private Action? _onClick;

    /// <summary>Windows says the notification was clicked: run what it offered (installing an update), once.</summary>
    public void Clicked()
    {
        var action = _onClick;
        _onClick = null;
        action?.Invoke();
    }

    private NOTIFYICONDATA Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _window,
        uID = IconId,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icons[_state],
        szTip = _tooltip.Length > 127 ? _tooltip[..127] : _tooltip,
        szInfo = "",
        szInfoTitle = "",
    };

    public void Dispose()
    {
        if (_added)
        {
            var data = Data(0);
            Shell_NotifyIconW(NIM_DELETE, ref data);
            _added = false;
        }
        foreach (var icon in _icons.Values) DestroyIcon(icon);
        _icons.Clear();
    }
}
