using System.Media;

namespace Jarvis;

/// <summary>A short, quiet two-note cue. In exclusive fullscreen games it is the only feedback Windows allows.</summary>
public static class Chime
{
    private static readonly Dictionary<(bool Problem, int Volume), SoundPlayer> Players = [];

    /// <param name="volume">Percent.</param>
    public static void Play(bool problem, int volume)
    {
        try
        {
            if (!Players.TryGetValue((problem, volume), out var player)) Players[(problem, volume)] = player = problem ? Make(330, 247, volume) : Make(660, 990, volume);
            player.Play();
        }
        catch { /* no speakers */ }
    }

    private static SoundPlayer Make(double first, double second, int volume)
    {
        const int rate = 44100, count = rate * 22 / 100;
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream);
        w.Write("RIFF"u8); w.Write(36 + count * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(count * 2);
        for (int i = 0; i < count; i++)
        {
            int half = count / 2, n = i % half;
            double fade = Math.Min(1, n / 200.0) * Math.Pow(1 - n / (double)half, 1.5);
            w.Write((short)(Math.Sin(2 * Math.PI * (i < half ? first : second) * i / rate) * fade * 50 * volume));
        }
        stream.Position = 0;
        var player = new SoundPlayer(stream);
        player.Load();
        return player;
    }
}
