using Jarvis.Core.Config;
using Jarvis.Core.Gaming;
using Microsoft.Win32;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>Checks every few seconds whether a game is running. Read-only: it only looks at process paths.</summary>
internal sealed class GameWatcher
{
    private readonly GameTracker _tracker;
    private readonly uint[] _ids = new uint[4096];
    private readonly char[] _path = new char[1024];

    public GameWatcher(GamingSettings settings, Action<string> log)
    {
        var folders = new List<string>(settings.GameFolders);
        if (settings.AutoFindSteamLibraries)
        {
            var steam = FindSteamFolders();
            folders.AddRange(steam);
            log(steam.Count > 0 ? $"Steam game folders: {string.Join("; ", steam)}" : "No Steam library found.");
        }
        _tracker = new GameTracker(folders.Where(Directory.Exists));
        log($"Watching {_tracker.Folders.Count} game folder(s) for running games.");
    }

    public IReadOnlyList<string> RunningGames()
    {
        if (!K32EnumProcesses(_ids, (uint)(_ids.Length * sizeof(uint)), out var bytes)) return [];
        var count = (int)(bytes / sizeof(uint));
        var ids = new HashSet<uint>(count);
        for (var i = 0; i < count; i++)
            if (_ids[i] != 0) ids.Add(_ids[i]);
        return _tracker.Update(ids, PathOf);
    }

    private string? PathOf(uint pid)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var size = (uint)_path.Length;
            return QueryFullProcessImageNameW(handle, 0, _path, ref size) ? new string(_path, 0, (int)size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static List<string> FindSteamFolders()
    {
        try
        {
            var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                        ?? @"C:\Program Files (x86)\Steam";
            var vdf = Path.Combine(steam.Replace('/', '\\'), "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf)) return [.. GameTracker.SteamGameFolders(File.ReadAllText(vdf))];
            var common = Path.Combine(steam, "steamapps", "common");
            return Directory.Exists(common) ? [common] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }
}
