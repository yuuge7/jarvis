using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Jarvis.Engine;

/// <summary>
/// Turns speech into vectors that are close together when two sounds are alike, one every 80 ms. The model is Google's
/// "speech embedding". It describes sounds and knows nothing of spelling, so made-up names and accents are no problem.
/// It runs on the processor and takes about 2 ms per vector.
/// </summary>
public sealed class SpeechFeatures : IDisposable
{
    /// <summary>Sound comes in as 16 kHz mono, in pieces of <see cref="Chunk"/> samples.</summary>
    public const int Rate = 16000, Chunk = Rate * 8 / 100, Size = 96;
    private const int Overlap = 352, Bands = 32, Window = 76, NewFrames = Chunk / 160;

    private readonly InferenceSession _spectrum, _embedding;
    private readonly float[] _sound = new float[Overlap + Chunk], _frames = new float[Window * Bands];
    private readonly NamedOnnxValue[] _soundIn, _framesIn;

    public SpeechFeatures()
    {
        // One thread that sleeps between pieces: this runs next to games.
        using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
        _spectrum = new InferenceSession(Model("speech-spectrum"), options);
        _embedding = new InferenceSession(Model("speech-embedding"), options);
        _soundIn = [NamedOnnxValue.CreateFromTensor(_spectrum.InputNames[0], new DenseTensor<float>(_sound, [1, _sound.Length]))];
        _framesIn = [NamedOnnxValue.CreateFromTensor(_embedding.InputNames[0], new DenseTensor<float>(_frames, [1, Window, Bands, 1]))];
    }

    private static byte[] Model(string name)
    {
        using var from = typeof(SpeechFeatures).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"{name} is missing from the program.");
        var bytes = new byte[from.Length];
        from.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>The vector for the last 0.8 seconds, ending with this piece. Its length is 1.</summary>
    public float[] Next(ReadOnlySpan<short> chunk)
    {
        if (chunk.Length != Chunk) throw new ArgumentException($"Expected {Chunk} samples.");
        Array.Copy(_sound, Chunk, _sound, 0, Overlap);
        for (int i = 0; i < Chunk; i++) _sound[Overlap + i] = chunk[i];

        Array.Copy(_frames, NewFrames * Bands, _frames, 0, (Window - NewFrames) * Bands);
        using (var spectrum = _spectrum.Run(_soundIn))
        {
            int at = (Window - NewFrames) * Bands;
            foreach (float v in ((DenseTensor<float>)spectrum[0].AsTensor<float>()).Buffer.Span) _frames[at++] = v / 10 + 2; // the scale the embedding was trained on
        }
        using var embedding = _embedding.Run(_framesIn);
        var vector = ((DenseTensor<float>)embedding[0].AsTensor<float>()).Buffer.ToArray();
        float length = MathF.Sqrt(System.Numerics.Tensors.TensorPrimitives.SumOfSquares<float>(vector));
        for (int i = 0; i < vector.Length; i++) vector[i] /= Math.Max(length, 1e-6f);
        return vector;
    }

    public void Dispose() { _spectrum.Dispose(); _embedding.Dispose(); }
}
