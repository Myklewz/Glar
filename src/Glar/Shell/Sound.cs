using System.Reflection;
using System.Runtime.InteropServices;

namespace Glar;

/// <summary>Sounds that go with the effects.</summary>
internal static class Sound
{
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern bool PlaySoundW(nint sound, nint module, uint flags);
    private const uint ASYNC = 0x1, NODEFAULT = 0x2, MEMORY = 0x4;

    // Windows plays from this memory while the program goes on, so it has to stay where it is.
    private static readonly Dictionary<(string, int), nint> _ready = new();

    public static void Play(string name, float volume = 1)
    {
        if (!App.Settings.EffectSounds) return;
        try
        {
            int step = Math.Clamp((int)MathF.Round(volume * 4), 1, 4);
            if (!_ready.TryGetValue((name, step), out nint data))
            {
                using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Sounds.{name}.wav");
                if (s is null) return;
                var wav = new byte[s.Length];
                s.ReadExactly(wav);
                // Quieter copies: plain 16-bit samples after the 44-byte header.
                float gain = 0.62f * step / 4;
                for (int i = 44; i + 1 < wav.Length; i += 2)
                    BitConverter.TryWriteBytes(wav.AsSpan(i), (short)(BitConverter.ToInt16(wav, i) * gain));
                data = Marshal.AllocHGlobal(wav.Length);
                Marshal.Copy(wav, 0, data, wav.Length);
                _ready[(name, step)] = data;
            }
            PlaySoundW(data, 0, ASYNC | NODEFAULT | MEMORY);
        }
        catch (Exception ex)
        {
            Log.Write($"Sound {name}: {ex.Message}");
        }
    }
}
