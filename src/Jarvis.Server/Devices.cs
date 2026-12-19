using System.Text.Json;
using Jarvis.Core.Phone;

namespace Jarvis.Server;

/// <summary>A device paired with the server: the iPhone app ("phone") or the Windows JARVIS using the server as its brain ("pc").</summary>
internal sealed record Device(string Id, string Name, string Token, DateTime AddedUtc, string Kind)
{
    public PairedPhone AsPhone() => new(Id, Name, Token, AddedUtc);
}

/// <summary>The paired devices, in data/devices.json, readable by the jarvis account only.</summary>
internal sealed class DeviceStore(string file)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly Lock _gate = new();
    private List<Device> _devices = [];

    public IReadOnlyList<Device> All
    {
        get { lock (_gate) return [.. _devices]; }
    }

    public void Load()
    {
        lock (_gate)
        {
            try
            {
                _devices = File.Exists(file) ? JsonSerializer.Deserialize<List<Device>>(File.ReadAllText(file), Options) ?? [] : [];
            }
            catch (JsonException)
            {
                Log.Write($"Paired devices: {file} couldn't be read; starting with none.");
                _devices = [];
            }
        }
    }

    public Device? Find(string? id)
    {
        lock (_gate) return _devices.FirstOrDefault(d => d.Id == id);
    }

    public Device Add(string name, string kind)
    {
        var device = new Device(PhoneAuth.NewId(), PhoneStore.CleanName(name), PhoneAuth.NewToken(), DateTime.UtcNow, kind);
        lock (_gate)
        {
            _devices.Add(device);
            Save();
        }
        return device;
    }

    public bool Forget(string id)
    {
        lock (_gate)
        {
            var removed = _devices.RemoveAll(d => d.Id == id) > 0;
            if (removed) Save();
            return removed;
        }
    }

    private void Save() => ServerPaths.WritePrivate(file, JsonSerializer.Serialize(_devices, Options));
}
