using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jarvis;

public enum Quality { Low, Medium, High, Highest, Custom }
public enum Match { Strict, Normal, Loose }
public enum Look { Windows, Light, Dark }
public enum Corner { Off, TopLeft, TopRight, BottomLeft, BottomRight }

public sealed record Settings
{
    public bool ReplayOn { get; init; } = true;
    public int ReplaySeconds { get; init; } = 60;
    /// <summary>What the second save shortcut keeps.</summary>
    public int ShortSeconds { get; init; } = 15;
    /// <summary>Replay only captures while a fullscreen game or app is in front, and for a minute after.</summary>
    public bool OnlyInGames { get; init; }
    /// <summary>A clip then begins where the one before it ended, or at the keyframe up to a second before that.</summary>
    public bool FreshAfterSave { get; init; }
    public Quality Quality { get; init; } = Quality.Medium;
    /// <summary>Mbit/s when Quality is Custom.</summary>
    public int CustomBitrate { get; init; } = 40;
    public bool Hevc { get; init; }
    public int Fps { get; init; } = 60;
    /// <summary>Video height limit, or 0 for the display's own resolution.</summary>
    public int MaxHeight { get; init; }
    /// <summary>Windows device name such as \\.\DISPLAY1, or null for the main display.</summary>
    public string? Display { get; init; }
    /// <summary>Draws the mouse pointer into clips and recordings.</summary>
    public bool Pointer { get; init; } = true;
    public bool SystemAudio { get; init; } = true;
    /// <summary>Percent. Above 100 is boost.</summary>
    public int SystemVolume { get; init; } = 100;
    public bool Microphone { get; init; }
    public int MicrophoneVolume { get; init; } = 100;
    public bool PushToTalk { get; init; }
    public string TalkKey { get; init; } = "OemTilde";
    /// <summary>PC sound and microphone on their own audio tracks, for editing.</summary>
    public bool SeparateTracks { get; init; }
    /// <summary>Audio endpoint ID, or null to follow the Windows default.</summary>
    public string? MicrophoneId { get; init; }
    /// <summary>Listens for the phrases in <see cref="Phrases"/>.</summary>
    public bool Voice { get; init; }
    /// <summary>How close to the taught phrase a command has to sound.</summary>
    public Match VoiceMatch { get; init; } = Match.Normal;
    /// <summary>Draws the webcam into clips and recordings.</summary>
    public bool Webcam { get; init; }
    /// <summary>Device link, or null for the first camera.</summary>
    public string? WebcamId { get; init; }
    public Corner WebcamCorner { get; init; } = Corner.BottomRight;
    /// <summary>Height in percent of the video's short side, one of <see cref="WebcamSizes"/>.</summary>
    public int WebcamSize { get; init; } = 22;
    public bool WebcamMirror { get; init; }
    [JsonIgnore] public static readonly int[] WebcamSizes = [15, 22, 30];
    /// <remarks>Not verified, because Windows answers with nothing if the Videos folder was deleted. Saving creates it again.</remarks>
    public string Folder { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos, Environment.SpecialFolderOption.DoNotVerify), "Jarvis");
    /// <summary>A folder for each game, or everything loose in <see cref="Folder"/>.</summary>
    public bool GameFolders { get; init; } = true;
    /// <summary>Puts every new clip, recording and screenshot on the clipboard.</summary>
    public bool CopyNew { get; init; }
    public bool JpegScreenshots { get; init; }
    /// <summary>Minutes after which a recording stops by itself, or 0 for never.</summary>
    public int RecordLimit { get; init; }
    /// <summary>Gigabytes the clips folder may reach before saving is refused, or 0 for no limit.</summary>
    public int DiskLimit { get; init; }

    // Shortcuts: null until the first run picks a free one, empty if the user cleared it.
    public string? SaveHotkey { get; init; }
    public string? ShortHotkey { get; init; }
    public string? RecordHotkey { get; init; }
    public string? ScreenshotHotkey { get; init; }
    public string? ReplayHotkey { get; init; }
    public string? MicrophoneHotkey { get; init; }
    public string? WebcamHotkey { get; init; }
    public string? OpenHotkey { get; init; }

    public bool SaveSound { get; init; } = true;
    /// <summary>Percent. 100 is quiet on purpose.</summary>
    public int SoundVolume { get; init; } = 100;
    public bool ShowMessages { get; init; } = true;
    public Corner MessageCorner { get; init; } = Corner.TopRight;
    public int MessageSeconds { get; init; } = 3;
    public Corner Indicator { get; init; }
    /// <summary>Light or dark windows, or whatever Windows is set to.</summary>
    public Look Look { get; init; }

    /// <summary>Asks GitHub once a day for a newer release.</summary>
    public bool CheckUpdates { get; init; } = true;
    /// <summary>The newest release the user was told about, so each one is announced only once.</summary>
    public string? UpdateSeen { get; init; }

    [JsonIgnore] public static string FilePath { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Jarvis", "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static Settings Load()
    {
        try { if (File.Exists(FilePath)) return (JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new()).Repaired(); }
        catch (Exception e)
        {
            Log.Write($"Settings unreadable, using defaults: {e.Message}");
            try { File.Copy(FilePath, FilePath + ".broken", true); } catch { }
        }
        return new Settings();
    }

    /// <summary>Pulls hand-edited values back into the range the engine supports.</summary>
    private Settings Repaired()
    {
        var d = new Settings();
        return this with
        {
            ReplaySeconds = Math.Clamp(ReplaySeconds, 15, 1200),
            ShortSeconds = Math.Clamp(ShortSeconds, 5, 300),
            CustomBitrate = Math.Clamp(CustomBitrate, 2, 150),
            SystemVolume = Math.Clamp(SystemVolume, 0, 200),
            MicrophoneVolume = Math.Clamp(MicrophoneVolume, 0, 400),
            DiskLimit = Math.Max(0, DiskLimit),
            RecordLimit = Math.Clamp(RecordLimit, 0, 1440),
            SoundVolume = Math.Clamp(SoundVolume, 10, 300),
            MessageSeconds = Math.Clamp(MessageSeconds, 1, 15),
            MessageCorner = Enum.IsDefined(MessageCorner) && MessageCorner != Corner.Off ? MessageCorner : d.MessageCorner,
            Look = Enum.IsDefined(Look) ? Look : d.Look,
            Indicator = Enum.IsDefined(Indicator) ? Indicator : Corner.Off,
            WebcamCorner = Enum.IsDefined(WebcamCorner) && WebcamCorner != Corner.Off ? WebcamCorner : d.WebcamCorner,
            WebcamSize = WebcamSizes.Contains(WebcamSize) ? WebcamSize : d.WebcamSize,
            VoiceMatch = Enum.IsDefined(VoiceMatch) ? VoiceMatch : d.VoiceMatch,
            TalkKey = Hotkeys.VirtualKey(TalkKey) != 0 ? TalkKey : d.TalkKey,
            Fps = Fps is 30 or 60 or 120 ? Fps : 60,
            MaxHeight = MaxHeight is 720 or 1080 or 1440 ? MaxHeight : 0,
            Quality = Enum.IsDefined(Quality) ? Quality : Quality.Medium,
            Folder = string.IsNullOrWhiteSpace(Folder) || !Path.IsPathFullyQualified(Folder) ? d.Folder : Folder,
        };
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string temp = FilePath + ".new";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, FilePath, true);
        }
        catch (Exception e) { Log.Write($"Could not save settings: {e.Message}"); }
    }

    /// <summary>True if moving to <paramref name="next"/> means capture has to start over.</summary>
    public bool NeedsRestart(Settings next) =>
        (ReplaySeconds, Fps, MaxHeight, Display, Hevc) != (next.ReplaySeconds, next.Fps, next.MaxHeight, next.Display, next.Hevc)
        || Bitrate(1920, 1080) != next.Bitrate(1920, 1080);

    public (int Width, int Height) VideoSize(int width, int height)
    {
        // 4096 is the widest H.264 that GPU encoders accept, which matters on super-ultrawide monitors.
        double scale = Math.Min(1, 4096.0 / Math.Max(width, height));
        if (MaxHeight > 0) scale = Math.Min(scale, MaxHeight / (double)Math.Min(width, height));
        return (Even(width * scale), Even(height * scale));
        static int Even(double v) => Math.Max(2, (int)Math.Round(v) & ~1);
    }

    /// <summary>Bits per second. 1080p60 gets 10, 20, 35 or 50 Mbit/s; other sizes scale sub-linearly, as detail does.</summary>
    public int Bitrate(int width, int height)
    {
        if (Quality == Quality.Custom) return CustomBitrate * 1_000_000;
        double at1080p60 = Quality switch { Quality.Low => 10e6, Quality.Medium => 20e6, Quality.High => 35e6, _ => 50e6 };
        double pixels = width * (double)height * Fps / (1920.0 * 1080 * 60);
        return (int)Math.Clamp(at1080p60 * Math.Pow(pixels, 0.75), 2e6, 150e6);
    }
}
