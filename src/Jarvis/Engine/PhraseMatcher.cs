using System.Numerics.Tensors;

namespace Jarvis.Engine;

/// <summary>
/// Compares live speech with the takes of one taught phrase. Dynamic time warping lines the two up, so the phrase may be
/// said at half to double the speed, and may start at any moment, also in the middle of a sentence.
/// </summary>
public sealed class PhraseMatcher(float[][][] takes)
{
    private const float Far = 9;

    /// <summary>One taught take and the running sums of the best alignments that end now, one and two steps ago.</summary>
    private sealed class Take(float[][] vectors)
    {
        private float[] _before = Fresh(vectors.Length), _before2 = Fresh(vectors.Length), _now = new float[vectors.Length];
        private readonly float[] _off = new float[vectors.Length];

        private static float[] Fresh(int length) { var a = new float[length]; Array.Fill(a, Far); return a; }

        public float Next(float[] live)
        {
            for (int j = 0; j < vectors.Length; j++)
            {
                _off[j] = 1 - TensorPrimitives.Dot(vectors[j].AsSpan(), live); // both have length 1
                float best = 0;
                if (j > 0) best = Math.Min(_before[j - 1], _before2[j - 1]);
                if (j > 1) best = Math.Min(best, _before[j - 2] + _off[j - 1]);
                _now[j] = _off[j] + best;
            }
            (_before2, _before, _now) = (_before, _now, _before2);
            return _before[^1] / vectors.Length;
        }
    }

    private readonly Take[] _takes = [.. takes.Select(t => new Take(t))];

    /// <summary>How far the two closest takes are, on average, from a phrase that ends now. 0 is identical.</summary>
    public float Next(float[] live)
    {
        float first = Far, second = Far;
        foreach (var take in _takes)
        {
            float d = take.Next(live);
            if (d < first) (first, second) = (d, first); else if (d < second) second = d;
        }
        return _takes.Length == 1 ? first : (first + second) / 2;
    }

    /// <summary>
    /// The largest distance that still counts. Short phrases have more accidental lookalikes, so they get less room.
    /// Measured on hours of ordinary speech, Normal gives a false alarm in roughly five hours of talking per phrase.
    /// </summary>
    public static float Limit(float[][][] takes, Match match)
    {
        double length = takes.Average(t => t.Length);
        return (float)Math.Clamp(0.10 + 0.011 * (length - 3), 0.10, 0.17) + match switch { Match.Strict => -0.03f, Match.Loose => 0.025f, _ => 0 };
    }

    /// <summary>True if saying one phrase could set off the other.</summary>
    public static bool Confusable(float[][][] a, float[][][] b)
    {
        return Nears(a, b) || Nears(b, a);
        static bool Nears(float[][][] phrase, float[][][] said) => said.Average(take => Closest(phrase, take)) < Limit(phrase, Match.Normal) * 0.8f;
    }

    /// <summary>The closest that <paramref name="phrase"/> comes anywhere in <paramref name="speech"/>.</summary>
    public static float Closest(float[][][] phrase, IEnumerable<float[]> speech)
    {
        var matcher = new PhraseMatcher(phrase);
        return speech.Select(matcher.Next).DefaultIfEmpty(Far).Min();
    }
}

/// <summary>Listens for several phrases at once and reports the one that fits best.</summary>
public sealed class CommandSpotter(IReadOnlyDictionary<VoiceCommand, float[][][]> phrases, Match match)
{
    private const int Settle = 2, Deaf = 12; // vectors, 80 ms each

    private readonly (VoiceCommand Command, PhraseMatcher Matcher, float Limit)[] _phrases =
        [.. phrases.Select(p => (p.Key, new PhraseMatcher(p.Value), PhraseMatcher.Limit(p.Value, match)))];
    private VoiceCommand _best;
    private float _bestShare = 1;
    private int _since, _deaf;

    /// <returns>A command once its phrase is over, otherwise null.</returns>
    public VoiceCommand? Next(float[] live)
    {
        bool better = false;
        foreach (var (command, matcher, limit) in _phrases)
        {
            float share = matcher.Next(live) / limit; // always fed, also while deaf, so it stays in step
            if (_deaf > 0 || share >= _bestShare) continue;
            (_best, _bestShare, _since, better) = (command, share, 0, true);
        }
        if (_deaf > 0) { _deaf--; return null; }
        if (better || _bestShare >= 1 || ++_since < Settle) return null; // wait a moment: the next one may fit even better
        (_bestShare, _deaf) = (1, Deaf);
        return _best;
    }
}
