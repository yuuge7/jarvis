namespace Jarvis.Engine;

/// <summary>
/// Learns a phrase from someone saying it a few times. Finds where each take starts and ends by loudness, and only
/// counts takes that sound alike, so a cough or a slip of the tongue does not spoil the phrase.
/// </summary>
public sealed class PhraseTeacher
{
    public enum Answer { None, Good, TooShort, TooLong, TooQuiet, Different }

    public const int Needed = 3;
    /// <summary>Two takes by the same person are normally within 0.13 of each other.</summary>
    private const float Alike = 0.17f;
    private const int Step = SpeechFeatures.Rate / 100, Steps = SpeechFeatures.Chunk / Step; // loudness is judged every 10 ms
    private const int Pause = 60, Longest = 400, Shortest = 60, MinVectors = 4;

    private readonly List<float> _loud = []; // per 10 ms, from the start
    private readonly List<float[]> _vectors = []; // per 80 ms, from the start
    private readonly List<(float[][] Phrase, float[][] Around)> _takes = [];
    private int _start = -1, _lastLoud, _ready;

    /// <summary>How many takes so far sound alike.</summary>
    public int Count { get; private set; }
    /// <summary>The takes, once there are enough.</summary>
    public float[][][]? Result { get; private set; }
    public bool Speaking => _start >= 0;
    /// <summary>Loudness of the newest sound, 0 to 1.</summary>
    public float Level => _loud.Count == 0 ? 0 : _loud[^1];

    public Answer Next(ReadOnlySpan<short> chunk, float[] vector)
    {
        _vectors.Add(vector);
        var answer = Answer.None;
        for (int i = 0; i < Steps; i++)
        {
            double sum = 0;
            foreach (short s in chunk.Slice(i * Step, Step)) sum += (double)s * s;
            _loud.Add((float)(Math.Sqrt(sum / Step) / 32768));
            if (answer == Answer.None) answer = Listen();
        }
        return answer;
    }

    private Answer Listen()
    {
        int now = _loud.Count - 1;
        if (now < 50 || now < _ready) return Answer.None; // hear the room first
        if (_start < 0)
        {
            float speech = Math.Max(Background(now) * 3, 0.0015f);
            int loud = 0;
            for (int i = now - 7; i <= now; i++) if (_loud[i] > speech) loud++;
            if (loud >= 6) (_start, _lastLoud) = (now - 7, now);
            return Answer.None;
        }
        // Speech goes on while it is above the room's own noise and not far below its loudest moment.
        float peak = Peak(_start, now);
        if (_loud[now] > Math.Max(Background(_start) * 2.5f, peak * 0.05f)) _lastLoud = now;
        if (now - _start > Longest + Pause) { Forget(now); return Answer.TooLong; }
        return now - _lastLoud < Pause ? Answer.None : Finish(now, peak);
    }

    /// <summary>The quiet fifth of the last three seconds.</summary>
    private float Background(int until)
    {
        int from = Math.Max(0, until - 300);
        var recent = _loud.GetRange(from, until - from);
        recent.Sort();
        return recent[recent.Count / 5];
    }

    private float Peak(int from, int to) { float peak = 0; for (int i = Math.Max(1, from); i < to; i++) peak = Math.Max(peak, (_loud[i - 1] + _loud[i] + _loud[i + 1]) / 3); return peak; }

    private void Forget(int now) { _start = -1; _ready = now + 20; }

    private Answer Finish(int now, float peak)
    {
        int from = Math.Max(0, _start - 15), to = _lastLoud + 1;
        while (from < to && _loud[from] < peak * 0.1f) from++;
        while (to > from && _loud[to - 1] < peak * 0.06f) to--;
        Forget(now);
        if (to - from < 15) return Answer.None; // a click or a knock
        if (peak < 0.004f) return Answer.TooQuiet;
        if (to - from < Shortest) return Answer.TooShort;
        if (to - from > Longest) return Answer.TooLong;

        // A vector looks back 0.8 s. Use those that end inside the phrase, once enough of it has been heard.
        float[][] Between(int a, int b) => [.. _vectors.Where((_, k) => (k + 1) * Steps >= a && (k + 1) * Steps <= b)];
        var take = (Phrase: Between(from + 42, to + 12), Around: Between(from, now));
        if (take.Phrase.Length < MinVectors) return Answer.TooShort;
        bool first = _takes.Count == 0;
        _takes.Add(take);

        var alike = _takes.Where(t => t == take || (PhraseMatcher.Closest([t.Phrase], take.Around) + PhraseMatcher.Closest([take.Phrase], t.Around)) / 2 < Alike).ToList();
        if (alike.Count >= Needed) Result = [.. alike.TakeLast(Needed).Select(t => t.Phrase)];
        bool good = first || alike.Count > Count;
        Count = Math.Max(Count, alike.Count);
        return good ? Answer.Good : Answer.Different;
    }
}
