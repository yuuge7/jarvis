using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jarvis.Engine;

namespace Jarvis;

public enum VoiceCommand { Save, Short, Record, Stop, Screenshot }

/// <param name="Name">What the user calls it. Matching goes by <paramref name="Takes"/> alone.</param>
/// <param name="Takes">Vectors from <see cref="SpeechFeatures"/>, one list per time it was said. The sound itself is not kept.</param>
public sealed record Phrase(string Name, float[][][] Takes);

/// <summary>The taught phrases, in voice.json next to the settings.</summary>
public static class Phrases
{
    private sealed record Stored(string Name, List<byte[]> Takes);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private static string FilePath => Path.Combine(Path.GetDirectoryName(Settings.FilePath)!, "voice.json");

    public static string Label(VoiceCommand which) => which switch
    {
        VoiceCommand.Save => "Save clip", VoiceCommand.Short => "Save short clip", VoiceCommand.Record => "Start recording",
        VoiceCommand.Stop => "Stop recording", _ => "Take screenshot",
    };

    public static string Example(VoiceCommand which) => which switch
    {
        VoiceCommand.Save => "Jarvis clip that", VoiceCommand.Short => "Jarvis short clip", VoiceCommand.Record => "Jarvis start recording",
        VoiceCommand.Stop => "Jarvis that's enough", _ => "Jarvis take a screenshot",
    };

    public static Dictionary<VoiceCommand, Phrase> Load()
    {
        var phrases = new Dictionary<VoiceCommand, Phrase>();
        try
        {
            if (!File.Exists(FilePath)) return phrases;
            foreach (var (command, stored) in JsonSerializer.Deserialize<Dictionary<VoiceCommand, Stored>>(File.ReadAllText(FilePath), Json) ?? [])
            {
                var takes = stored.Takes.Select(Unpack).ToArray();
                if (Enum.IsDefined(command) && takes.Length > 0 && takes.All(t => t.Length > 0)) phrases[command] = new(stored.Name, takes);
            }
        }
        catch (Exception e)
        {
            Log.Write($"Voice phrases unreadable: {e.Message}");
            try { File.Copy(FilePath, FilePath + ".broken", true); } catch { }
        }
        return phrases;
    }

    public static void Save(Dictionary<VoiceCommand, Phrase> phrases)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string temp = FilePath + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(phrases.ToDictionary(p => p.Key, p => new Stored(p.Value.Name, [.. p.Value.Takes.Select(Pack)])), Json));
        File.Move(temp, FilePath, true);
    }

    private static byte[] Pack(float[][] take) => MemoryMarshal.AsBytes<float>(take.SelectMany(v => v).ToArray()).ToArray();
    private static float[][] Unpack(byte[] bytes) => [.. MemoryMarshal.Cast<byte, float>(bytes).ToArray().Chunk(SpeechFeatures.Size).Where(v => v.Length == SpeechFeatures.Size && v.All(float.IsFinite))];
}
