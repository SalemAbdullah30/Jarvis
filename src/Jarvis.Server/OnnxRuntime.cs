using System.Runtime.InteropServices;
using System.Text;

namespace Jarvis.Server;

/// <summary>
/// The little of ONNX Runtime's C API that openWakeWord needs, from the library that is here already for the voice (tools/sherpa/libonnxruntime.so).
/// The API is a table of functions whose order never changes; the numbers below are their places in it (onnxruntime_c_api.h). Processor only, one thread.
/// </summary>
internal sealed unsafe class OnnxModel : IDisposable
{
    private const uint ApiVersion = 22;
    private static readonly Lock Loading = new();
    private static nint* _api;
    private static nint _env, _memory, _options;

    private readonly nint _session;
    private readonly byte[] _input, _output;

    private OnnxModel(nint session, string input, string output) => (_session, _input, _output) = (session, Zero(input), Zero(output));

    private static byte[] Zero(string s) => Encoding.UTF8.GetBytes(s + "\0");

    /// <summary>Loads a model with one input and one output, both 32-bit floats. Throws InvalidOperationException with the reason.</summary>
    public static OnnxModel Load(string nativeFolder, string file)
    {
        lock (Loading)
        {
            if (_api == null) Start(nativeFolder);
            nint session;
            fixed (byte* path = Zero(file)) Check(((delegate* unmanaged<nint, byte*, nint, nint*, nint>)_api[7])(_env, path, _options, &session));
            nint allocator;
            Check(((delegate* unmanaged<nint*, nint>)_api[78])(&allocator));
            return new OnnxModel(session, Name(36, session, allocator), Name(37, session, allocator));
        }
    }

    private static string Name(int function, nint session, nint allocator)
    {
        nint name;
        Check(((delegate* unmanaged<nint, nuint, nint, nint*, nint>)_api[function])(session, 0, allocator, &name));
        return Marshal.PtrToStringUTF8(name) ?? ""; // a few bytes, once for each model
    }

    private static void Start(string nativeFolder)
    {
        var library = NativeLibrary.Load(Path.Combine(nativeFolder, "libonnxruntime.so"));
        var apiBase = ((delegate* unmanaged<nint*>)NativeLibrary.GetExport(library, "OrtGetApiBase"))();
        var api = (nint*)((delegate* unmanaged<uint, nint>)apiBase[0])(ApiVersion);
        if (api == null) throw new InvalidOperationException("this ONNX Runtime is too old");
        _api = api;
        try
        {
            nint env, memory, options;
            fixed (byte* name = Zero("jarvis")) Check(((delegate* unmanaged<int, byte*, nint*, nint>)api[3])(3, name, &env)); // 3: errors only
            Check(((delegate* unmanaged<int, int, nint*, nint>)api[69])(1, 0, &memory));
            Check(((delegate* unmanaged<nint*, nint>)api[10])(&options));
            Check(((delegate* unmanaged<nint, int, nint>)api[24])(options, 1));
            Check(((delegate* unmanaged<nint, int, nint>)api[25])(options, 1));
            (_env, _memory, _options) = (env, memory, options);
        }
        catch { _api = null; throw; }
    }

    private static void Check(nint status)
    {
        if (status == 0) return;
        var why = Marshal.PtrToStringUTF8(((delegate* unmanaged<nint, nint>)_api[2])(status)) ?? "unknown";
        ((delegate* unmanaged<nint, void>)_api[93])(status);
        throw new InvalidOperationException(why);
    }

    public float[] Run(float[] data, params long[] shape)
    {
        nint value = 0, result = 0, info = 0;
        fixed (float* d = data)
        fixed (long* s = shape)
        fixed (byte* input = _input, output = _output)
        {
            try
            {
                Check(((delegate* unmanaged<nint, void*, nuint, long*, nuint, int, nint*, nint>)_api[49])(_memory, d, (nuint)data.Length * 4, s, (nuint)shape.Length, 1, &value));
                Check(((delegate* unmanaged<nint, nint, byte**, nint*, nuint, byte**, nuint, nint*, nint>)_api[9])(_session, 0, &input, &value, 1, &output, 1, &result));
                Check(((delegate* unmanaged<nint, nint*, nint>)_api[65])(result, &info));
                nuint count;
                Check(((delegate* unmanaged<nint, nuint*, nint>)_api[64])(info, &count));
                float* values;
                Check(((delegate* unmanaged<nint, float**, nint>)_api[51])(result, &values));
                return new ReadOnlySpan<float>(values, (int)count).ToArray();
            }
            finally
            {
                if (info != 0) ((delegate* unmanaged<nint, void>)_api[99])(info);
                if (result != 0) ((delegate* unmanaged<nint, void>)_api[96])(result);
                if (value != 0) ((delegate* unmanaged<nint, void>)_api[96])(value);
            }
        }
    }

    public void Dispose() => ((delegate* unmanaged<nint, void>)_api[95])(_session);
}

/// <summary>
/// openWakeWord with its own trained "Hey Jarvis" model, on the processor. Each 80 ms of sound becomes 8 columns of a spectrogram; the last 76 columns
/// become one of 96 numbers; the last 16 of those (about two seconds) become the score. Sound only passes through; nothing is kept.
/// </summary>
internal sealed class WakeWord : IDisposable
{
    private const int Step = 1280, Overlap = 480, Bands = 32, Columns = 76, Features = 96, Depth = 16;
    private readonly OnnxModel _spectrogram, _embedding, _jarvis;
    private readonly float[] _sound = new float[Step + Overlap];
    private readonly float[] _columns = new float[Columns * Bands];
    private readonly float[] _features = new float[Depth * Features];
    private int _got, _steps;

    private WakeWord(OnnxModel spectrogram, OnnxModel embedding, OnnxModel jarvis)
    {
        (_spectrogram, _embedding, _jarvis) = (spectrogram, embedding, jarvis);
        Reset();
    }

    public static WakeWord? Create(string folder, string nativeFolder, out string? problem)
    {
        problem = null;
        var files = new[] { "melspectrogram.onnx", "embedding_model.onnx", "hey_jarvis_v0.1.onnx" }.Select(f => Path.Combine(folder, f)).ToArray();
        if (files.FirstOrDefault(f => !File.Exists(f)) is { } missing) { problem = $"{missing} is missing (sudo bash scripts/linux/wake-model.sh adds it)"; return null; }
        var made = new List<OnnxModel>();
        try
        {
            foreach (var f in files) made.Add(OnnxModel.Load(nativeFolder, f));
            return new WakeWord(made[0], made[1], made[2]);
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            made.ForEach(m => m.Dispose());
            problem = ex.Message;
            return null;
        }
    }

    /// <summary>Takes 16 kHz 16-bit mono sound of any length and gives a score for each 80 ms that got full.</summary>
    public List<float> Feed(ReadOnlySpan<byte> pcm16)
    {
        var scores = new List<float>(2);
        for (var i = 0; i + 1 < pcm16.Length; i += 2)
        {
            _sound[Overlap + _got++] = (short)(pcm16[i] | (pcm16[i + 1] << 8));
            if (_got < Step) continue;
            _got = 0;
            if (Score() is { } s) scores.Add(s);
            Array.Copy(_sound, Step, _sound, 0, Overlap);
        }
        return scores;
    }

    private float? Score()
    {
        var fresh = _spectrogram.Run(_sound, 1, _sound.Length);
        for (var i = 0; i < fresh.Length; i++) fresh[i] = fresh[i] / 10 + 2;
        Shift(_columns, fresh);
        Shift(_features, _embedding.Run(_columns, 1, Columns, Bands, 1));
        // Until its memory holds only real sound the score means nothing.
        if (++_steps < Depth + 10) return null;
        return _jarvis.Run(_features, 1, Depth, Features)[0];
    }

    private static void Shift(float[] all, float[] fresh)
    {
        Array.Copy(all, fresh.Length, all, 0, all.Length - fresh.Length);
        fresh.CopyTo(all, all.Length - fresh.Length);
    }

    public void Reset()
    {
        Array.Clear(_sound);
        Array.Fill(_columns, 1f);
        Array.Clear(_features);
        (_got, _steps) = (0, 0);
    }

    public void Dispose() { _spectrogram.Dispose(); _embedding.Dispose(); _jarvis.Dispose(); }
}
