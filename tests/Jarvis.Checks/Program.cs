using System.Diagnostics;
using Jarvis;
using Jarvis.Engine;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;

// Runs the real capture, encode and mux code and writes MP4 files for verify.py to inspect.
//   Jarvis.Checks unit
//   Jarvis.Checks encode  <folder> <adapter index | cpu> <width> <height> <fps> [hevc] [tracks]
//   Jarvis.Checks live    <folder> <seconds> <fps> [mic]
//   Jarvis.Checks game    <folder> <adapter index> [exe]   shows a fullscreen test window for a few seconds.
//       Pass the path of a copy of this program to run the window there, with its own GPU preference, as real games do.
//   Jarvis.Checks trim    <in.mp4> <out.mp4> <from s> <to s>
//   Jarvis.Checks still   <file.png>
//   Jarvis.Checks audio   <folder>                   volume, live microphone switch, separate tracks
//   Jarvis.Checks leak    <folder>                   memory while idle, then while saving clips
//   Jarvis.Checks toast   <file.png>
//   Jarvis.Checks draw                             the mouse pointer: drawn in the right place, and gone from the picture afterwards.
//                                                    Also whether the encoder's frames are given back after a busy moment
//   Jarvis.Checks big     <file> <gigabytes>
//   Jarvis.Checks voice   <folder> [...]             teaches phrases from 16 kHz mono WAV files and tests them: teach\Save\*.wav,
//                                                    say\Save\*.wav and, for false alarms, other\*.wav. Files may hold hours.
//   Jarvis.Checks spoken  <folder> <new folder>      the whole app, taught and commanded with those WAV files. Records the screen.
//   Jarvis.Checks options <folder>                   the recorder with the less usual settings, for a bit over a minute. Records the screen.
//   Jarvis.Checks looks   <folder>                   every page of the settings, light and dark, drawn off screen
//   Jarvis.Checks picture <clips folder> <file.png>  the window for the README, drawn off screen
//   Jarvis.Checks listen  <seconds> [part of name]   live microphone: loudness and cost. Nothing is saved.
Log.ToConsole = true;
Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args.ElementAtOrDefault(0) is "spoken" or "options" or "looks" or "picture" or "draw" or "live" or "game" or "leak" or "still" or "audio" or "camera") Console.WriteLine($"GPU preference written: {GpuChoice.Prepare(null)}");
if (args.ElementAtOrDefault(0) != "unit") MediaFactory.MFStartup(false).CheckError(); // build servers have no Media Foundation
int failures = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failures++; }

switch (args.ElementAtOrDefault(0))
{
    case "unit": Unit(); await QuitCheck(); await UpdateChecks(); break;
    case "encode": Encode(args[1], args[2], int.Parse(args[3]), int.Parse(args[4]), int.Parse(args[5]), args.Contains("hevc"), args.Contains("tracks"), args.Contains("webcam")); break;
    case "camera": await Camera(args[1]); break;
    case "live": await Live(args[1], int.Parse(args[2]), int.Parse(args[3]), args.Contains("mic")); break;
    case "game": await Game(args[1], uint.Parse(args[2]), args.ElementAtOrDefault(3)); break;
    case "window": RunWindow(uint.Parse(args[1])); break;
    case "trim": File.Delete(args[2]); ClipTrimmer.Trim(args[1], args[2], TimeSpan.FromSeconds(int.Parse(args[3])), TimeSpan.FromSeconds(int.Parse(args[4]))); break;
    case "shrink": Shrink(args[1], args[2], long.Parse(args[3])); break;
    case "still": File.Delete(args[1]); await StillPicture(args[1]); break;
    case "audio": await Sound(args[1]); break;
    case "draw": Draw(); break;
    case "leak": await Leak(args[1], args.Contains("webcam")); break;
    case "toast": ToastPicture(args[1]); break;
    case "voice": foreach (string f in args[1..]) Voice(f); break;
    case "spoken": Spoken(args[1], args[2]); break;
    case "picture": ReadmePicture(args[1], args[2]); break;
    case "options": Options(args[1]); break;
    case "looks": Looks(args[1]); break;
    case "listen": Listen(int.Parse(args[1]), args.ElementAtOrDefault(2)); break;
    case "big": Big(args[1], Math.Min(5, double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture))); break;
    default: Console.WriteLine("unit | encode | live | big"); return 2;
}
return failures == 0 ? 0 : 1;

void Unit()
{
    long s = Clock.Second;
    var minute = new ClipShrinker.Source(1920, 1080, 60, TimeSpan.FromSeconds(60));
    Check("a minute for 10 MB becomes 540p30", ClipShrinker.Fit(minute, 10_000_000) is { Width: 960, Height: 540, Fps: 30 });
    Check("small pictures are never blown up", ClipShrinker.Fit(new(1280, 720, 30, TimeSpan.FromSeconds(5)), 50_000_000) is { Width: 1280, Height: 720, Fps: 30 });
    Check("tall pictures keep their shape", ClipShrinker.Fit(minute with { Width = 1080, Height = 1920 }, 10_000_000) is { Width: 540, Height: 960 });
    Check("an hour does not fit in 10 MB", ClipShrinker.Fit(minute with { Length = TimeSpan.FromHours(1) }, 10_000_000) is null);

    string library = Directory.CreateTempSubdirectory("jarvis").FullName;
    foreach (string f in new[] { @"Game A\Game A 2026-01-31 21.05.09.mp4", @"Game A\Game A 2026-01-31 21.05.09 trimmed.mp4", @"Game B\Game B 2026-01-31 21.05.09.png", "loose.mp4", @"Game B\notes.txt" })
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(library, f))!);
        File.WriteAllText(Path.Combine(library, f), "x");
    }
    Check("library lists games", ClipLibrary.List(library, 60) is { Matching: 4, Size: 4 } all2 && all2.Games.SequenceEqual(["Game A", "Game B"]));
    Check("library filters by game and kind", ClipLibrary.List(library, 60, null, "game a").Matching == 2 && ClipLibrary.List(library, 60, true).Matching == 1);
    Check("library shows a page and counts the rest", ClipLibrary.List(library, 1) is { Matching: 4, Shown.Count: 1 });
    string first2 = Path.Combine(library, @"Game A\Game A 2026-01-31 21.05.09.mp4"), renamed = Path.Combine(library, @"Game A\Game A ace.mp4");
    Check("rename refuses bad names", new[] { "", " . ", "a/b", "con", "nul.x", "Game A 2026-01-31 21.05.09 trimmed" }.All(n => ClipLibrary.Rename(first2, n) is not null) && File.Exists(first2));
    Check("rename works and shows in full", ClipLibrary.Rename(first2, "Game A ace ") is null && File.Exists(renamed) && new ClipFile(renamed, default, 0, null).Title == "Game A ace");
    Check("rename can change capitals", ClipLibrary.Rename(renamed, "GAME a ACE") is null && Directory.GetFiles(Path.GetDirectoryName(renamed)!).Any(f => f.EndsWith("GAME a ACE.mp4", StringComparison.Ordinal)));
    Check("automatic names are shortened", new ClipFile(first2.Replace(".mp4", " 10 MB.mp4"), default, 0, null).Title == "Game A 10 MB");
    File.WriteAllText(Path.Combine(library, "Game C 2026-01-31 21.05.09.jpg"), "x");
    Check("clips without a folder per game still know their game", ClipLibrary.List(library, 60) is { Matching: 5 } loose && loose.Games.SequenceEqual(["Game A", "Game B", "Game C"]) && ClipLibrary.List(library, 60, true, "Game C").Matching == 1);
    foreach (string type in new[] { ".png", ".jpg" })
    {
        string picture = Path.Combine(library, "still" + type);
        new Still(4, 2, [.. Enumerable.Repeat((byte)200, 32)], 90).Save(picture);
        var parcel = ClipLibrary.Parcel(picture);
        var bytes = File.ReadAllBytes(picture);
        Check($"a {type} screenshot is one, upright, and copies as file and picture", (type == ".png" ? bytes[1] == 'P' : bytes[0] == 0xFF) && parcel.GetFileDropList()[0] == picture && parcel.GetImage() is { PixelWidth: 2, PixelHeight: 4 });
    }
    var naming = new Recorder(new Settings { Folder = library }, System.Windows.Threading.Dispatcher.CurrentDispatcher);
    Check("files begun in the same second get names of their own", Enumerable.Range(0, 5).Select(_ => naming.NewPath("", ".png")).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 5);
    string running = Path.Combine(library, "recording.mp4.partial");
    long before = ClipLibrary.SizeOf(library);
    using (var growing = new FileStream(running, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
    {
        growing.Write(new byte[5000]);
        growing.Flush();
        Check("a running recording counts towards the limit", ClipLibrary.SizeOf(library) == before && ClipLibrary.SizeOf(library, running) == before + 5000 && ClipLibrary.SizeOf(library, running + "x") == before);
    }
    Directory.Delete(library, true);
    Check("the default clips folder is a full path", Path.IsPathFullyQualified(new Settings().Folder));
    Check("a missing camera is never replaced by another", Webcam.Pick(["a", "b"], "b") == 1 && Webcam.Pick(["a", "b"], "c") == -1 && Webcam.Pick(["a", "b"], null) == 0 && Webcam.Pick([], null) == -1);
    var talk = new Settings { PushToTalk = true };
    Check("push to talk waits for its key", Hotkeys.TalkKey(talk) > 0 && Hotkeys.TalkKey(talk with { PushToTalk = false }) == 0);
    Check("a talk key that can't be watched keeps the microphone shut", new[] { "None", "DeadCharProcessed", "ImeProcessed", "garbage", "" }.All(k => Hotkeys.TalkKey(talk with { TalkKey = k }) < 0));
    foreach (var (corner, x, y) in new[] { (Corner.TopLeft, 22, 22), (Corner.TopRight, 1476, 22), (Corner.BottomLeft, 22, 820), (Corner.BottomRight, 1476, 820) })
        Check($"webcam sits {corner}", Overlay.Place(1920, 1080, 640, 360, corner, 22) == (x, y, 422, 238));
    Check("webcam fits a tall display", Overlay.Place(1080, 1920, 1920, 1080, Corner.BottomRight, 30) is { X: > 0, Y: > 0, Width: <= 486 } tall && tall.X + tall.Width < 1080 && tall.Y + tall.Height < 1920);
    List<(int, int, int, double, int)> modes = [(0, 1280, 720, 30, 2), (1, 1280, 720, 10, 1), (2, 640, 480, 30, 1), (3, 640, 360, 30, 2), (4, 320, 180, 30, 1), (5, 640, 360, 30, 1)];
    Check("camera runs at the smallest size that is enough", Webcam.Best(modes, 324).Index == 5 && Webcam.Best(modes, 648).Index == 0 && Webcam.Best(modes, 2000).Index == 0);
    Check("GPU preference keeps other options", GpuChoice.With("SwapEffectUpgradeEnable=1;GpuPreference=1;", 2) == "SwapEffectUpgradeEnable=1;GpuPreference=2;" && GpuChoice.With("", 1) == "GpuPreference=1;");
    if (GpuChoice.Owner(null) is { } main)
    {
        Check("an unplugged display falls back to the main one", GpuChoice.Owner("unplugged") == main);
        Console.WriteLine($"the main display's GPU has role {GpuChoice.Role(main)} (1 integrated, 2 dedicated, 0 only one)");
    }
    else Console.WriteLine("no display here, skipping the GPU lookup"); // build servers
    // Ring keeps whole keyframe groups and always covers the requested length.
    using (var ring = new PacketRing(10 * s))
    {
        ring.Add([9], 0, s / 10, false);
        Check("ring ignores frames before the first keyframe", ring.Take(0, long.MaxValue).Packets.Count == 0);
        for (int i = 1; i <= 300; i++) ring.Add([(byte)i], i * s / 10, s / 10, i % 10 == 0);
        using var clip = ring.Take(30 * s - 5 * s, long.MaxValue);
        Check("clip starts on a keyframe", clip.Packets[0].IsKey);
        Check("clip covers what was asked, at most one group more", clip.Packets[0].Time <= 25 * s && clip.Packets[0].Time > 24 * s);
        using var all = ring.Take(0, long.MaxValue);
        Check("ring drops old footage", all.Packets[0].Time is >= 19 * 10_000_000L and <= 20 * 10_000_000L);
        Check("ring reports its length", ring.Stats.Length == 10 * s);
        using var held = ring.Take(20 * s, long.MaxValue);
        byte first = held.Packets[0].Bytes[0];
        for (int i = 301; i <= 900; i++) ring.Add([0], i * s / 10, s / 10, i % 10 == 0);
        Check("a clip being saved keeps its data after the ring moves on", held.Packets[0].Bytes[0] == first);
        ring.Add([1], 9000 * s, s / 10, false);
        Check("sleep gap clears old footage", ring.Take(0, long.MaxValue).Packets.Count == 0);
        ring.Add([1], 9000 * s + 1, s / 10, true);
        using var after = ring.TakeAfter(9000 * s);
        Check("recording picks up only newer packets", after.Packets.Count == 1);
    }

    foreach (var (bitrate, load) in new[] { (20_000_000, 0.3), (20_000_000, 1.05), (150_000_000, 1.05), (2_000_000, 1.05) })
        using (var ring = new PacketRing(20 * s))
        {
            var picture = new byte[(int)(bitrate / 8 / 60 * load)];
            for (int i = 0; i < 1200; i++) ring.Add(picture, i * s / 60, s / 60, i % 60 == 0);
            double needed = 1200.0 * picture.Length;
            Check($"the replay takes little more memory than it needs ({ring.Stats.Bytes / needed:0.00} times at {bitrate / 1e6:0} Mbit/s)", ring.Stats.Bytes / needed is >= 1 and < 1.3);
        }

    // Seconds of very different sizes, as in a real game: whatever the ring lets go of has to go back to Windows.
    using (var ring = new PacketRing(20 * s))
    {
        var random = new Random(1);
        var picture = new byte[200_000];
        long empty = Private(), most = 0;
        for (int i = 0; i < 60 * 300; i++)
        {
            ring.Add(picture.AsSpan(0, random.Next(5_000, i / 600 % 2 == 0 ? 60_000 : 12_000)), i * s / 60, s / 60, i % 60 == 0);
            if (i % 60 == 59 && i > 60 * 20) most = Math.Max(most, Private() - empty - ring.Stats.Bytes);
        }
        Check($"replay memory that is let go returns to Windows ({most / 1e6:0} MB more than held)", most < 25_000_000);
        static long Private() { using var me = Process.GetCurrentProcess(); return me.PrivateMemorySize64; }
    }

    string here = Environment.ProcessPath!;
    Check("another copy does not take over starting with Windows", !AutoStartEntry.IsGone($"\"{here}\" --tray"));
    Check("starting with Windows follows a program that was moved", AutoStartEntry.IsGone($"\"{here}.moved\" --tray") && AutoStartEntry.IsGone(""));

    var mono = new AudioRing(2, mono: true);
    mono.Write(1000, [1, 1, 2, 2]);
    var heard = new short[8];
    mono.MixInto(1000, heard);
    Check("mono sound comes back on both sides", heard.SequenceEqual(new short[] { 1, 1, 2, 2, 0, 0, 0, 0 }));
    mono.Write(1002, [3, 4, 5, 6]);
    Array.Clear(heard);
    mono.MixInto(1000, heard);
    Check("a microphone that turns out to be stereo keeps both sides, and what came before", heard.SequenceEqual(new short[] { 1, 1, 2, 2, 3, 4, 5, 6 }));

    var audio = new AudioRing(2);
    long at = 1_000_000_007;
    audio.Write(at, [1, 2, 3, 4]);
    audio.Write(at + 10, [5, 6]);
    var mix = new short[24];
    audio.MixInto(at, mix);
    Check("sound gap reads as silence", mix[0] == 1 && mix[3] == 4 && mix[4] == 0 && mix[19] == 0 && mix[20] == 5 && mix[21] == 6 && mix[22] == 0);
    var loud = new AudioRing(2);
    loud.Write(at, [30000, -30000]);
    var sum = new short[] { 30000, -30000 };
    loud.MixInto(at, sum);
    Check("mixing clips instead of wrapping", sum[0] == short.MaxValue && sum[1] == short.MinValue);
    var ramp = new short[2 * 48000 * 3];
    for (int i = 0; i < ramp.Length; i++) ramp[i] = (short)(i / 2 % 30000);
    var wrap = new AudioRing(2);
    for (int i = 0; i < 3 * 48000; i += 480) wrap.Write(at + i, ramp.AsSpan(i * 2, 960));
    var tail = new short[2 * 48000 * 2];
    wrap.MixInto(at + 48000, tail);
    Check("sound survives wrapping round the buffer", tail.AsSpan().SequenceEqual(ramp.AsSpan(2 * 48000)));
    var stale = new short[4];
    wrap.MixInto(at, stale);
    Check("overwritten sound is not replayed", stale.All(v => v == 0));

    var set = new Settings();
    Check("1080p stays 1080p", set.VideoSize(1920, 1080) == (1920, 1080));
    Check("5120x1440 fits the H.264 limit", set.VideoSize(5120, 1440) == (4096, 1152));
    Check("1080p limit on 4K", (set with { MaxHeight = 1080 }).VideoSize(3840, 2160) == (1920, 1080));
    Check("1080p limit on portrait", (set with { MaxHeight = 1080 }).VideoSize(1440, 2560) == (1080, 1920));
    Check("odd sizes become even", set.VideoSize(1367, 769) == (1366, 768));
    Check("1080p60 medium is 20 Mbit/s", set.Bitrate(1920, 1080) == 20_000_000);

    // Monochrome pointer: AND mask then XOR mask, one bit per pixel.
    var info = new OutduplPointerShapeInfo { Type = 1, Width = 8, Height = 2, Pitch = 1 };
    var c = CursorShape.Decode([0b00110000, 0b01010000], info);
    Check("monochrome pointer decodes", c.Height == 1 && c.Inverting
        && c.Pixels.AsSpan(0, 16).SequenceEqual((byte[])[0, 0, 0, 0, 255, 255, 255, 0, 0, 0, 0, 255, 255, 255, 255, 255]));

    // Voice, with the recordings in tests\voice.
    short[][] Recordings(string kind) => [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "voice", kind), "*.wav").Order().Select(ReadWav)];
    var (phrase, answers) = Teach(Recordings(@"teach\Save"));
    Check($"a phrase is learned from three takes ({answers})", phrase is { Length: 3 });
    if (phrase is not null)
    {
        Dictionary<VoiceCommand, float[][][]> known = new() { [VoiceCommand.Save] = phrase };
        Check("it is recognised alone, very quietly and inside a sentence", Recordings(@"say\Save").All(r => Spot(known, [r]).SequenceEqual([VoiceCommand.Save])));
        Check("ordinary talk does not set it off", Spot(known, Recordings("other")).Count == 0);
        Check("two phrases that sound the same are noticed", PhraseMatcher.Confusable(phrase, phrase));
    }
    Check("different sounds are not one phrase", Teach([.. Recordings(@"teach\Save").Take(1), .. Recordings("other").Select(r => r[..24000]), .. Recordings("other").Select(r => r[60000..84000])]) is { Phrase: null });
    Check("a room without speech teaches nothing", Teach([new short[80000]]) is { Phrase: null, Answers: "" });

    Check("shortcuts round-trip", new[] { "Alt+F10", "Ctrl+Shift+D5", "F9", "Win+Alt+R" }.All(t => Hotkeys.TryParse(t, out var m, out var k) && Hotkeys.TryParse(Hotkeys.Format(m, k)!, out var m2, out var k2) && (m, k) == (m2, k2)));
    Check("bare letters are not shortcuts", Hotkeys.Format(0, System.Windows.Input.Key.A) is null && Hotkeys.Format(System.Windows.Input.ModifierKeys.Shift, System.Windows.Input.Key.A) is null);
    Check("game names become safe folders", ForegroundApp.Clean("Tom Clancy's: Rainbow Six® Siege") == "Tom Clancy's Rainbow Six Siege" && ForegroundApp.Clean("NUL") == "_NUL" && ForegroundApp.Clean(" ..") == "");
    string file = Path.Combine(Path.GetTempPath(), $"jarvis-{Guid.NewGuid():N}.json");
    Settings.FilePath = file;
    (new Settings { Fps = 120, Folder = @"D:\x", Quality = Quality.High }).Save();
    Check("settings round-trip", Settings.Load() is { Fps: 120, Folder: @"D:\x", Quality: Quality.High });
    string voice = Path.Combine(Path.GetDirectoryName(file)!, "voice.json");
    if (!File.Exists(voice))
    {
        float[][] take = [.. Enumerable.Range(0, 5).Select(i => Enumerable.Range(0, SpeechFeatures.Size).Select(j => i + j / 7f).ToArray())];
        Phrases.Save(new() { [VoiceCommand.Stop] = new("gata, „oprește”", [take, take]) });
        Check("phrases round-trip", Phrases.Load() is { Count: 1 } p && p[VoiceCommand.Stop] is { Name: "gata, „oprește”", Takes.Length: 2 } q && q.Takes[1].Length == 5 && q.Takes[1][4].SequenceEqual(take[4]));
        File.WriteAllText(voice, "{ broken");
        Check("an unreadable phrase file is survived", Phrases.Load().Count == 0);
        File.Delete(voice);
        File.Delete(voice + ".broken");
    }
    File.WriteAllText(file, """{"Fps": 77, "ReplaySeconds": 99999, "Folder": "", "MaxHeight": 3, "SaveHotkey": null, "MessageCorner": "Off", "MessageSeconds": 0, "SoundVolume": 9000, "RecordLimit": -5, "Look": 7, "TalkKey": "None"}""");
    Check("bad settings are repaired", Settings.Load() is { Fps: 60, ReplaySeconds: 1200, MaxHeight: 0, SaveHotkey: null, MessageCorner: Corner.TopRight, MessageSeconds: 1, SoundVolume: 300, RecordLimit: 0, Look: Look.Windows, TalkKey: "OemTilde" } r && r.Folder.EndsWith("Jarvis"));
    File.WriteAllText(file, "{oops");
    Check("broken settings fall back to defaults", Settings.Load() == new Settings());
    File.Delete(file); File.Delete(file + ".broken");

    byte[] stream = [0, 0, 0, 1, 0x67, 1, 2, 0, 0, 1, 0x68, 3, 0, 0, 1, 0x65, 9, 9];
    Check("finds keyframe", NalUnits.HasKeyframe(stream, false) && !NalUnits.HasKeyframe(stream.AsSpan(0, 12), false));
    Check("lifts SPS and PPS", NalUnits.ParameterSets(stream, false).SequenceEqual((byte[])[0, 0, 0, 1, 0x67, 1, 2, 0, 0, 0, 1, 0x68, 3]));
}

// Quitting must not cut off a file that is still being written, however long it takes.
async Task QuitCheck()
{
    var recorder = new Recorder(new Settings { ReplayOn = false, ShowMessages = false, SaveSound = false }, System.Windows.Threading.Dispatcher.CurrentDispatcher);
    var (first, second) = (Unfinished.Begin(), Unfinished.Begin());
    var quitting = recorder.ShutdownAsync();
    first.Dispose();
    first.Dispose(); // counts once
    await Task.Delay(400);
    bool waited = !quitting.IsCompleted;
    second.Dispose();
    Check("quitting waits for files that are being written", waited && await Task.WhenAny(quitting, Task.Delay(5000)) == quitting && !Unfinished.Any);
}

// Updates, against a made-up GitHub. Nothing here goes online.
async Task UpdateChecks()
{
    Check("the repository is read from the build", Updates.RepositoryOf("https://github.com/own/re.po.git") == "own/re.po" && Updates.RepositoryOf("https://github.com/own/repo") == "own/repo"
        && new[] { null, "", "https://example.com/own/repo", "https://github.com/own", "https://github.com/own/repo/../x", "https://x@github.com/own/repo" }.All(a => Updates.RepositoryOf(a) is null));
    bool Newer(string release, string have) => Updates.IsNewer(Version.Parse(release), Updates.Parse(have));
    Check("versions compare by number", Newer("1.10", "1.9+abc") && Newer("2.0", "1.99") && !Newer("1.9", "1.10") && !Newer("1.4", "1.4+abc") && !Newer("1.4", "1.5"));
    Check("cleaning up spares the files in use, however Windows spells the folder", Updates.Unused([@"C:\Users\Someone Long\Temp\.net\Jarvis\AbC1", @"C:\Users\Someone Long\Temp\.net\Jarvis\Old2"],
        [@"C:\Windows\System32\ntdll.dll", @"C:\Users\SOMEON~1\Temp\.net\Jarvis\abc1\wpfgfx_cor3.dll"]).SequenceEqual([@"C:\Users\Someone Long\Temp\.net\Jarvis\Old2"]));
    Check("a release replaces a development build of the same number", Newer("1.0", "1.0-dev+abc") && !Newer("1.0", "1.1-dev"));
    Check("the program carries a public key", Updates.OwnKey() is { KeySize: >= 2048 });

    string folder = Directory.CreateTempSubdirectory("jarvis").FullName, program = Path.Combine(folder, "Jarvis.exe");
    using var key = System.Security.Cryptography.RSA.Create(2048);
    using var otherKey = System.Security.Cryptography.RSA.Create(2048);
    byte[] exe = File.ReadAllBytes(Environment.ProcessPath!); // any real program whose version is 1.0
    byte[] Sign(byte[] data, System.Security.Cryptography.RSA k) => k.SignData(data, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
    static string Answer(string tag, long size, string address = "https://github.com/own/repo/releases/download/x/") =>
        $$"""{"tag_name":"{{tag}}","html_url":"https://github.com/own/repo/releases/tag/x","assets":[{"name":"CHANGELOG.md","size":5,"browser_download_url":"{{address}}CHANGELOG.md"},{"name":"Jarvis.exe","size":{{size}},"browser_download_url":"{{address}}Jarvis.exe"},{"name":"Jarvis.exe.sig","size":256,"browser_download_url":"{{address}}Jarvis.exe.sig"}]}""";
    Check("odd releases are ignored", Updates.Read(Answer("nightly", 5)) is null && Updates.Read(Answer("v1.4", 5, "https://example.com/")) is null && Updates.Read(Answer("v1.4", 5).Replace(".sig", ".txt")) is null && Updates.Read(Answer("v1.4", 5)) is { Name: "v1.4", Size: 5 });

    async Task<(Updates Updates, bool Ready)> Try(string answer, byte[] file, byte[] signature, string have = "0.9", System.Net.HttpStatusCode code = System.Net.HttpStatusCode.OK)
    {
        File.WriteAllText(program, "the old one");
        var updates = new Updates("https://github.com/own/repo", have, program, key, new FakeGitHub(path => path.EndsWith("latest") ? (code, System.Text.Encoding.UTF8.GetBytes(answer)) : (code, path.EndsWith(".sig") ? signature : file)));
        bool ready = false;
        updates.Ready += () => ready = true;
        await updates.CheckAsync();
        await updates.InstallAsync();
        return (updates, ready);
    }
    bool NothingLeft() => Directory.GetFiles(folder).Length == 1 && File.ReadAllText(program) == "the old one";

    var good = await Try(Answer("v1.0", exe.Length), exe, Sign(exe, key));
    Check($"a genuine update is downloaded ({good.Updates.Status})", good.Ready && File.ReadAllBytes(program + ".new").SequenceEqual(exe));
    Updates.Swap(program);
    Check("it takes the place of the old program", File.ReadAllBytes(program).SequenceEqual(exe) && File.ReadAllText(program + ".old") == "the old one");
    Updates.SwapBack(program);
    Check("and that can be undone", NothingLeft());
    File.WriteAllText(program + ".new", "x");
    using (new FileStream(program + ".new", FileMode.Open, FileAccess.Read, FileShare.None))
        try { Updates.Swap(program); Check("a locked file stops the swap", false); } catch (IOException) { Check("a swap that fails leaves the old program", File.ReadAllText(program) == "the old one"); }
    File.WriteAllText(program + ".old", "x");
    await Updates.CleanUpAsync(program);
    Check("leftovers are removed", NothingLeft());

    var changed = exe.ToArray();
    changed[^1] ^= 1;
    foreach (var (what, answer, file, signature) in new[]
    {
        ("a changed file", Answer("v1.0", exe.Length), changed, Sign(exe, key)),
        ("somebody else's signature", Answer("v1.0", exe.Length), exe, Sign(exe, otherKey)),
        ("no signature", Answer("v1.0", exe.Length), exe, []),
        ("an old version under a new number", Answer("v9.9", exe.Length), exe, Sign(exe, key)),
        ("a download that breaks off", Answer("v1.0", exe.Length), exe[..^10], Sign(exe, key)),
        ("a download that is too long", Answer("v1.0", exe.Length - 10), exe, Sign(exe, key)),
    })
    {
        var bad = await Try(answer, file, signature);
        Check($"{what} is refused ({bad.Updates.Status})", !bad.Ready && NothingLeft() && bad.Updates.Progress is null);
    }
    Check("the version it has is not offered again", (await Try(Answer("v1.0", exe.Length), exe, Sign(exe, key), "1.0+abc")).Updates is { Newer: null, Due: false });
    Check("no release yet is no error", (await Try("{}", exe, [], code: System.Net.HttpStatusCode.NotFound)).Updates is { Newer: null, Due: false });
    Check("nonsense and errors are survived, and tried again", (await Try("<html>", exe, [])).Updates is { Newer: null, Due: true } && (await Try("", exe, [], code: System.Net.HttpStatusCode.BadGateway)).Updates is { Newer: null, Due: true });
    using (var none = new Updates(null, "1.0", program, key, new FakeGitHub(_ => throw new InvalidOperationException("went online"))))
    {
        await none.CheckAsync();
        Check($"without a repository it stays offline ({none.Status})", none is { Newer: null, Due: false });
    }
    Directory.Delete(folder, true);
}

void Encode(string folder, string which, int width, int height, int fps, bool hevc, bool tracks, bool webcam)
{
    Directory.CreateDirectory(folder);
    long luid;
    using (var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>())
    {
        factory.EnumAdapters1(which == "cpu" ? 0 : uint.Parse(which), out var adapter).CheckError();
        luid = Display.LuidOf(adapter);
        Console.WriteLine($"adapter: {adapter.Description1.Description}");
    }
    using var device = ReplayEngine.CreateDevice(luid);
    using var renderer = new FrameRenderer(device, width, height);
    using var ring = new PacketRing(60 * Clock.Second);
    int bitrate = new Settings { Fps = fps }.Bitrate(width, height);
    using var encoder = VideoEncoder.Create(device, width, height, fps, bitrate, ring.Add, which == "cpu", hevc);
    Check("codec is what was asked for", encoder.IsHevc == hevc);
    Console.WriteLine($"encoder: {encoder.Name}, hardware: {encoder.IsHardware}, {bitrate / 1e6:0.0} Mbit/s");

    // Frame n carries n as 16 black/white blocks. Colour patches check conversion. Every second, one frame
    // flashes white while a click plays, which checks that sound lines up with picture.
    const int seconds = 6;
    var sound = new AudioRing(30);
    var pixels = new byte[width * height * 4];
    using var frame = device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)width, (uint)height, 1, 1, BindFlags.ShaderResource));
    (byte B, byte G, byte R)[] patches = [(0, 0, 255), (0, 255, 0), (255, 0, 0), (255, 255, 255), (128, 128, 128), (30, 160, 220)];
    var random = new Random(1);
    long start = Clock.Now, first = 0;
    int total = seconds * fps, dropped = 0;
    using var timer = new PrecisionTimer();
    var click = new short[2 * 480];
    for (int i = 0; i < 480; i++) click[2 * i] = click[2 * i + 1] = (short)(Math.Sin(i * 0.4) * 28000);
    var work = new Stopwatch();
    // Sound first: silence throughout, a click at the start of each flash frame.
    first = start + Clock.Second / 2;
    sound.Write(AudioRing.FrameAt(first), new short[2 * 48000 * (seconds + 1)]);
    for (int s = 0; s < seconds; s++) sound.Write(AudioRing.FrameAt(first + (long)((s * fps + fps / 2) * (double)Clock.Second / fps)), click);
    void Box(int x, int y, int w, int h, byte b, byte g, byte r)
    {
        for (int yy = y; yy < y + h; yy++)
            for (int o = (yy * width + x) * 4, e = o + w * 4; o < e; o += 4) { pixels[o] = b; pixels[o + 1] = g; pixels[o + 2] = r; pixels[o + 3] = 255; }
    }
    int u = width / 20;
    // A stand-in for a camera: stored bottom up like many are, red left of blue, green along the top. Mirrored, so blue ends up left.
    var camera = new LivePicture();
    unsafe void Look()
    {
        const int w = 640, h = 360;
        var rows = new uint[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) rows[(h - 1 - y) * w + x] = y < h / 4 ? 0xFF00FF00 : x < w / 2 ? 0xFFFF0000 : 0xFF0000FF;
        fixed (uint* p = rows) camera.Set((byte*)(p + (h - 1) * w), -w * 4, w, h, true);
    }
    if (webcam) Look();
    Box(0, 0, width, height, 60, 50, 40);
    for (int i = 0; i < patches.Length; i++) Box(u * (1 + 3 * i), 5 * u, 2 * u, 2 * u, patches[i].B, patches[i].G, patches[i].R);
    for (int n = 0; n < total; n++)
    {
        for (int b = 0; b < 16; b++) { byte v = (byte)((n >> b & 1) * 255); Box(u * (b + 2), u, u, u, v, v, v); }
        byte f = (byte)(n % fps == fps / 2 ? 255 : 0);
        Box(u, 3 * u, 3 * u, u, f, f, f);
        Box(6 * u + n * 4 % (10 * u), 3 * u, u, u, (byte)random.Next(256), 200, 90);
        device.ImmediateContext.UpdateSubresource(pixels, frame, 0, (uint)width * 4, 0);
        if (webcam && n % 2 == 0) Look();
        long time = first + n * Clock.Second / fps;
        encoder.PumpUntil(time, timer);
        work.Start();
        encoder.Pump();
        if (encoder.Rent() is { } target)
        {
            renderer.Render(frame, ModeRotation.Identity, null, default, target, webcam ? new Overlay(camera, n / fps % 2 == 0 ? Corner.BottomRight : Corner.BottomLeft, 22) : null);
            if (!encoder.Submit(target, time)) dropped++;
        }
        else dropped++;
        work.Stop();
    }
    encoder.Drain();
    Check($"no frames dropped ({dropped} of {total}), {work.Elapsed.TotalMilliseconds / total:0.00} ms each", dropped == 0 || which == "cpu");
    string path = Path.Combine(folder, $"encode #{which} 100% ü {width}x{height}@{fps}{(hevc ? " hevc" : "")}{(tracks ? " tracks" : "")}{(webcam ? " webcam" : "")}.mp4");
    File.Delete(path);
    using var slice = ring.Take(0, long.MaxValue);
    var save = Stopwatch.StartNew();
    AudioRing[][] sounds = tracks ? [[sound], [new AudioRing(30)]] : [[sound]]; // the second track is silent
    using (var writer = new ClipWriter(path, encoder.OutputType!, sounds)) { writer.Write(slice.Packets); writer.Finish(); }
    Check($"clip saved in {save.ElapsedMilliseconds} ms", File.Exists(path) && !File.Exists(path + ".partial"));
}

// Switches the first real camera on for a few seconds.
async Task Camera(string folder)
{
    Directory.CreateDirectory(folder);
    var watch = Stopwatch.StartNew();
    var all = Webcam.All();
    Console.WriteLine($"found {string.Join(", ", all.Select(d => d.Name))} in {watch.ElapsedMilliseconds} ms");
    Check("listing cameras leaves them off", !InUse());
    var s = new Settings { ReplaySeconds = 15, Webcam = true };
    using (var engine = new ReplayEngine(s, Display.All()[0]))
    {
        watch.Restart();
        while (engine.CameraPicture!.Version == 0 && watch.ElapsedMilliseconds < 8000) await Task.Delay(20);
        var picture = engine.CameraPicture;
        Check($"first picture after {watch.ElapsedMilliseconds} ms, {picture.Width}x{picture.Height} ({engine.CameraProblem ?? "no problem"})", picture.Version > 0);
        Check("Windows says the camera is in use", InUse());
        string path = Path.Combine(folder, "camera.mp4");
        File.Delete(path);
        engine.StartRecording(path);
        var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime; int first = picture.Version; long skipped = engine.SkippedFrames;
        watch.Restart();
        await Task.Delay(3000);
        process.Refresh();
        Console.WriteLine($"camera {(picture.Version - first) / watch.Elapsed.TotalSeconds:0.0} fps, cpu {(process.TotalProcessorTime - cpu).TotalMilliseconds / watch.ElapsedMilliseconds / Environment.ProcessorCount * 100:0.0}% of the PC, skipped {engine.SkippedFrames - skipped}");
        engine.SetCamera(s = s with { WebcamCorner = Corner.TopLeft, WebcamSize = 30, WebcamMirror = true });
        await Task.Delay(1500);
        Check("moving and resizing keeps the camera running", engine.CameraPicture == picture && picture.Version > first);
        engine.SetCamera(s = s with { Webcam = false });
        await Task.Delay(1500);
        Check("switching off releases the camera", !InUse() && engine.CameraPicture is null);
        engine.SetCamera(s = s with { Webcam = true });
        watch.Restart();
        while (engine.CameraPicture!.Version == 0 && watch.ElapsedMilliseconds < 8000) await Task.Delay(20);
        Check($"back on after {watch.ElapsedMilliseconds} ms", engine.CameraPicture.Version > 0);
        var length = await engine.StopRecordingAsync();
        Check($"recording survives all that ({length.TotalSeconds:0.0} s, {engine.State})", length.TotalSeconds > 6 && engine.State == EngineState.Running);
    }
    await Task.Delay(500);
    Check("closing releases the camera", !InUse());

    // Windows keeps this for its own "apps using your camera" page.
    static bool InUse()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam\NonPackaged\" + Environment.ProcessPath!.Replace('\\', '#'));
        return key?.GetValue("LastUsedTimeStop") is long and 0;
    }
}

async Task Live(string folder, int seconds, int fps, bool mic)
{
    Directory.CreateDirectory(folder);
    foreach (var d in Display.All()) Console.WriteLine($"{d.Label} on {d.AdapterName}");
    var settings = new Settings { Fps = fps, ReplaySeconds = 15, Microphone = mic };
    using var engine = new ReplayEngine(settings, Display.All()[0]);
    engine.RecordingFailed += r => Check("recording: " + r, false);
    string clip = Path.Combine(folder, $"live clip {fps}.mp4"), rec = Path.Combine(folder, $"live recording {fps}.mp4");
    File.Delete(clip); File.Delete(rec);
    var process = Process.GetCurrentProcess();
    await Task.Delay(1500);
    Check($"engine running ({engine.State} {engine.Problem})", engine.State == EngineState.Running);
    engine.StartRecording(rec);
    var cpu = process.TotalProcessorTime; long skipped = engine.SkippedFrames; var clock = Stopwatch.StartNew();
    await Task.Delay(seconds * 1000);
    process.Refresh();
    double load = (process.TotalProcessorTime - cpu).TotalMilliseconds / clock.ElapsedMilliseconds / Environment.ProcessorCount * 100;
    Console.WriteLine($"cpu {load:0.0}% of the PC, {process.WorkingSet64 / 1e6:0} MB, skipped {engine.SkippedFrames - skipped}, buffered {engine.Buffered.Length / 1e7:0.0}s {engine.Buffered.Bytes / 1e6:0} MB");
    var length = await engine.SaveAsync(clip, 5);
    Check($"clip is about 5 s ({length.TotalSeconds:0.00})", length.TotalSeconds is >= 4.9 and <= 6.2);
    var recorded = await engine.StopRecordingAsync();
    Check($"recording covers the run ({recorded.TotalSeconds:0.00} s)", recorded.TotalSeconds > seconds && recorded.TotalSeconds < seconds + 3);
    Check($"audio problem: {engine.AudioProblem ?? "none"}", engine.AudioProblem is null);
}

// A long recording passes 4 GB, where 32-bit file offsets break. Repeats one real group of frames to get there fast.
void Big(string path, double gigabytes)
{
    using var device = ReplayEngine.CreateDevice(Display.All()[0].AdapterLuid);
    using var renderer = new FrameRenderer(device, 1280, 720);
    using var ring = new PacketRing(60 * Clock.Second);
    using var encoder = VideoEncoder.Create(device, 1280, 720, 60, 80_000_000, ring.Add);
    var noise = new byte[1280 * 720 * 4];
    using var frame = device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, 1280, 720, 1, 1, BindFlags.ShaderResource));
    long t0 = Clock.Now;
    for (int n = 0; n < 60; n++)
    {
        Random.Shared.NextBytes(noise);
        device.ImmediateContext.UpdateSubresource(noise, frame, 0, 1280 * 4, 0);
        Nv12Texture? t;
        while ((t = encoder.Rent()) is null) { encoder.Pump(); Thread.Sleep(1); }
        renderer.Render(frame, ModeRotation.Identity, null, default, t);
        while (!encoder.Submit(t, t0 + n * Clock.Second / 60)) { encoder.Pump(); Thread.Sleep(1); }
    }
    encoder.Drain();
    using var slice = ring.Take(0, long.MaxValue);
    var group = slice.Packets;
    long bytes = group.Sum(p => (long)p.Length), written = 0, offset = 0;
    using var writer = new ClipWriter(path, encoder.OutputType!, [new AudioRing(1)]);
    while (written < gigabytes * 1e9)
    {
        writer.Write(group.Select(p => p with { Time = p.Time + offset }).ToList());
        offset += Clock.Second; written += bytes;
    }
    writer.Finish();
    Console.WriteLine($"{new FileInfo(path).Length / 1e9:0.00} GB, {offset / Clock.Second} s");
}

// Behaves like a game: renders on the chosen GPU, goes from a window to exclusive fullscreen, drops the
// resolution, and comes back. Each stage paints its own colour, which verify.py looks for in the clip.
void RunWindow(uint adapterIndex)
{
    var thread = new Thread(() => TestGame.Run(adapterIndex));
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();
}

async Task Game(string folder, uint adapterIndex, string? exe)
{
    Directory.CreateDirectory(folder);
    using var engine = new ReplayEngine(new Settings { ReplaySeconds = 30 }, Display.All()[0]);
    await Task.Delay(1500);
    Check($"engine running ({engine.State} {engine.Problem})", engine.State == EngineState.Running);
    if (exe is null) await Task.Run(() => RunWindow(adapterIndex));
    else
    {
        using var game = Process.Start(new ProcessStartInfo(exe, ["window", adapterIndex.ToString()]) { UseShellExecute = false, CreateNoWindow = true })!;
        await game.WaitForExitAsync();
        Check("game exited normally", game.ExitCode == 0);
    }
    await Task.Delay(700);
    Check($"engine still running ({engine.State} {engine.Problem})", engine.State == EngineState.Running);
    string path = Path.Combine(folder, exe is null ? "game.mp4" : "game separate.mp4");
    File.Delete(path);
    var length = await engine.SaveAsync(path, 20);
    Console.WriteLine($"clip {length.TotalSeconds:0.00} s, skipped {engine.SkippedFrames}");
}

// The real toast cannot be screenshotted (it hides from capture), so draw it to a picture directly.
void ToastPicture(string path)
{
    var thread = new Thread(() =>
    {
        _ = new App(new(false, EventResetMode.AutoReset), new(false, EventResetMode.AutoReset), true);
        Settings.FilePath = Path.ChangeExtension(path, ".json");
        var recorder = new Recorder(new Settings { Indicator = Corner.TopRight, Microphone = true }, System.Windows.Threading.Dispatcher.CurrentDispatcher);
        var badge = new Indicator(recorder);
        Toast.Show("Clip saved", "0:59, Marvel Rivals", 0, false);
        var toast = System.Windows.Application.Current.Windows.OfType<Toast>().Single();
        Check($"message sits below the badge ({badge.Top:0} + {badge.ActualHeight:0}, {toast.Top:0})", toast.Top >= badge.Top + badge.ActualHeight);
        Picture(toast, path);
        Picture(badge, Path.ChangeExtension(path, ".badge.png"));
        _ = recorder.ApplyAsync(recorder.Settings with { Indicator = Corner.BottomLeft });
        Toast.Show("Clip saved", "0:59, Marvel Rivals", 0, false, Corner.BottomLeft, 2);
        toast = System.Windows.Application.Current.Windows.OfType<Toast>().Single();
        Check($"at the bottom it sits above the badge ({toast.Left:0}, {toast.Top:0} + {toast.ActualHeight:0}, {badge.Top:0})", toast.Left < 100 && toast.Top + toast.ActualHeight <= badge.Top);
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();

    static void Picture(System.Windows.Window window, string path)
    {
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth * 2, (int)window.ActualHeight * 2, 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
        image.Render(window);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var file = File.Create(path);
        png.Save(file);
    }
}

async Task Leak(string folder, bool webcam)
{
    using var engine = new ReplayEngine(new Settings { ReplaySeconds = 15, Webcam = webcam }, Display.All()[0]);
    var process = Process.GetCurrentProcess();
    string path = Path.Combine(folder, "leak.mp4");
    double Megabytes()
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        process.Refresh();
        return process.PrivateMemorySize64 / 1e6;
    }
    async Task Save(int times) { for (int i = 0; i < times; i++) { File.Delete(path); await engine.SaveAsync(path, 15); } }
    await Task.Delay(18000); // the ring is full from here on
    await Save(3);
    double start = Megabytes();
    await Task.Delay(15000);
    double idle = Megabytes();
    await Save(15);
    double saved = Megabytes();
    await Save(15);
    double again = Megabytes();
    File.Delete(path);
    Console.WriteLine($"start {start:0}, after 15 s idle {idle:0}, after 15 saves {saved:0}, after 30 saves {again:0} MB, managed {GC.GetTotalMemory(false) / 1e6:0} MB, ring {engine.Buffered.Bytes / 1e6:0} MB");
    Check("idle does not grow", idle - start < 15);
    Check("saving does not grow", again - saved < 15);
}

void Draw()
{
    const int width = 640, height = 360, size = 32;
    using var device = ReplayEngine.CreateDevice(Display.All()[0].AdapterLuid);
    using var renderer = new FrameRenderer(device, width, height);
    using var output = new Nv12Texture(device, width, height);
    var pixels = new byte[width * height * 4];
    Array.Fill(pixels, (byte)64);
    using var frame = device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, width, height, 1, 1, BindFlags.ShaderResource | BindFlags.RenderTarget));
    device.ImmediateContext.UpdateSubresource(pixels, frame, 0, width * 4, 0);
    var white = new byte[size * size * 4];
    Array.Fill(white, (byte)255);
    foreach (bool inverting in new[] { false, true })
        foreach (var (x, y) in new[] { (100, 50), (-10, -20), (width - 5, height - 7), (width + 40, 10), (-size, 0) })
        {
            renderer.Render(frame, ModeRotation.Identity, new CursorShape(size, size, white, inverting), (x, y), output);
            var luma = Read(output.Texture, 1);
            int background = (int)Math.Round(16 + 219 * 64 / 255.0), drawn = (int)Math.Round(16 + 219 * (inverting ? 191 : 255) / 255.0), wrong = 0;
            for (int row = 0; row < height; row++)
                for (int column = 0; column < width; column++)
                    if (Math.Abs(luma[row * width + column] - (column >= x && column < x + size && row >= y && row < y + size ? drawn : background)) > 1) wrong++;
            Check($"pointer at {x}, {y}{(inverting ? ", inverting" : "")}: {wrong} wrong pixels", wrong == 0);
            Check("the desktop picture is as before", Read(frame, 4).AsSpan().SequenceEqual(pixels));
        }

    // Hold frames back as if the encoder had fallen behind, then let it catch up.
    using var encoder = VideoEncoder.Create(device, width, height, 60, 2_000_000, (_, _, _, _) => { });
    long time = Clock.Now;
    var held = new List<Nv12Texture>();
    for (int i = 0; i < 12 && encoder.Rent() is { } t; i++) { renderer.Render(frame, ModeRotation.Identity, null, default, t); t.InFlight++; held.Add(t); }
    int most = encoder.PoolCount;
    foreach (var t in held) t.InFlight--;
    for (int n = 0; n < 300 * 12; n++)
    {
        Nv12Texture? t;
        while ((t = encoder.Rent()) is null) { encoder.Pump(); Thread.Sleep(1); }
        renderer.Render(frame, ModeRotation.Identity, null, default, t);
        while (!encoder.Submit(t, time + n * Clock.Second / 60)) { encoder.Pump(); Thread.Sleep(1); }
        while (encoder.IsBehind) { encoder.Pump(); Thread.Yield(); }
    }
    encoder.Drain();
    Check($"frames made for a busy moment are given back ({most}, then {encoder.PoolCount})", most == 12 && encoder.PoolCount <= 5);

    unsafe byte[] Read(ID3D11Texture2D texture, int bytes)
    {
        using var copy = device.CreateTexture2D(texture.Description with { BindFlags = BindFlags.None, Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read });
        device.ImmediateContext.CopyResource(copy, texture);
        var map = device.ImmediateContext.Map(copy, 0, MapMode.Read);
        var all = new byte[width * height * bytes];
        for (int row = 0; row < height; row++) new ReadOnlySpan<byte>((byte*)map.DataPointer + row * (long)map.RowPitch, width * bytes).CopyTo(all.AsSpan(row * width * bytes));
        device.ImmediateContext.Unmap(copy, 0);
        return all;
    }
}

void Shrink(string source, string target, long bytes)
{
    File.Delete(target);
    var info = ClipShrinker.Inspect(source);
    Console.WriteLine($"{info} becomes {ClipShrinker.Fit(info, bytes)}");
    var watch = Stopwatch.StartNew();
    ClipShrinker.Shrink(source, target, bytes, null, default);
    long size = new FileInfo(target).Length;
    Check($"fits: {size / 1e6:0.00} of {bytes / 1e6:0.00} MB, {info.Length.TotalSeconds / watch.Elapsed.TotalSeconds:0.0}x real time", size <= bytes);
}

async Task StillPicture(string path)
{
    var alone = Still.Take(Display.All()[0]);
    using var engine = new ReplayEngine(new Settings { ReplaySeconds = 15 }, Display.All()[0]);
    await Task.Delay(1500);
    var running = await engine.StillAsync();
    Check("screenshot size", (alone.Width, alone.Height) == (running.Width, running.Height) && alone.Width == engine.Display.Width);
    int same = 0;
    for (int i = 0; i < alone.Bgra.Length; i += 4) if (Math.Abs(alone.Bgra[i + 1] - running.Bgra[i + 1]) < 8) same++;
    Check($"both ways of taking one agree ({same * 400.0 / alone.Bgra.Length:0}%)", same * 4.0 / alone.Bgra.Length > 0.8);
    running.Save(path);
    Check("screenshot written", new FileInfo(path).Length > 10_000);
}

// Plays a quiet tone, then changes sound settings while a recording runs. verify.py is not needed: levels are read from the rings' own files.
async Task Sound(string folder)
{
    var s = new Settings { ReplaySeconds = 15, SeparateTracks = true, SystemVolume = 100 };
    using var engine = new ReplayEngine(s, Display.All()[0]);
    await Task.Delay(1200);
    var tone = new MemoryStream();
    var w = new BinaryWriter(tone);
    const int n = 48000 * 7;
    w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(48000); w.Write(96000); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n * 2);
    for (int i = 0; i < n; i++) w.Write((short)(Math.Sin(i * 0.0576) * 1500));
    tone.Position = 0;
    string path = Path.Combine(folder, "sound.mp4");
    File.Delete(path);
    engine.StartRecording(path);
    new System.Media.SoundPlayer(tone).Play();
    await Task.Delay(2000);
    engine.SetAudio(s = s with { SystemVolume = 200 });
    await Task.Delay(2000);
    engine.SetAudio(s = s with { SystemVolume = 0, Microphone = true, PushToTalk = true });
    await Task.Delay(2000);
    var length = await engine.StopRecordingAsync();
    Check($"recording survives sound changes ({length.TotalSeconds:0.0} s, {engine.State})", length.TotalSeconds > 5.5 && engine.State == EngineState.Running);
}


static short[] ReadWav(string path)
{
    var b = File.ReadAllBytes(path);
    int at = 12;
    while (System.Text.Encoding.ASCII.GetString(b, at, 4) != "data") at += 8 + BitConverter.ToInt32(b, at + 4);
    return System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(b.AsSpan(at + 8, Math.Min(BitConverter.ToInt32(b, at + 4), b.Length - at - 8))).ToArray();
}

// Speech with a second of quiet room around it, as a microphone would deliver it.
static IEnumerable<short[]> Chunks(IEnumerable<short[]> sounds)
{
    var room = new Random(1);
    return sounds.SelectMany(s => new short[16000].Concat(s).Concat(new short[12000])).Select(v => (short)Math.Clamp(v + room.Next(-12, 13), short.MinValue, short.MaxValue)).Chunk(SpeechFeatures.Chunk).Where(c => c.Length == SpeechFeatures.Chunk);
}

(float[][][]? Phrase, string Answers) Teach(IEnumerable<short[]> takes)
{
    using var features = new SpeechFeatures();
    var teacher = new PhraseTeacher();
    var answers = new List<PhraseTeacher.Answer>();
    foreach (var chunk in Chunks(takes))
    {
        if (teacher.Result is not null) break;
        if (teacher.Next(chunk, features.Next(chunk)) is var a and not PhraseTeacher.Answer.None) answers.Add(a);
    }
    return (teacher.Result, string.Join(' ', answers));
}

List<VoiceCommand> Spot(Dictionary<VoiceCommand, float[][][]> phrases, IEnumerable<short[]> sounds, Match match = Match.Normal)
{
    using var features = new SpeechFeatures();
    var spotter = new CommandSpotter(phrases, match);
    var heard = new List<VoiceCommand>();
    foreach (var chunk in Chunks(sounds)) if (spotter.Next(features.Next(chunk)) is { } c) heard.Add(c);
    return heard;
}

void Voice(string folder)
{
    var phrases = new Dictionary<VoiceCommand, float[][][]>();
    foreach (string d in Directory.GetDirectories(Path.Combine(folder, "teach")))
    {
        var (phrase, answers) = Teach(Directory.GetFiles(d, "*.wav").Order().Select(ReadWav));
        if (phrase is null) Console.WriteLine($"{folder} NOT LEARNED {Path.GetFileName(d)}: {answers}"); else phrases[Enum.Parse<VoiceCommand>(Path.GetFileName(d))] = phrase;
    }
    foreach (var match in Enum.GetValues<Match>())
    {
        int said = 0, right = 0, wrong = 0;
        foreach (string f in Directory.GetFiles(Path.Combine(folder, "say"), "*.wav", SearchOption.AllDirectories))
        {
            var want = Enum.Parse<VoiceCommand>(Path.GetFileName(Path.GetDirectoryName(f)!));
            if (!phrases.ContainsKey(want)) continue;
            var heard = Spot(phrases, [ReadWav(f)], match);
            said++;
            if (heard.Contains(want)) right++;
            wrong += heard.Count(h => h != want);
        }
        string other = Path.Combine(folder, "other");
        var alarms = Directory.Exists(other) ? Directory.GetFiles(other, "*.wav").Sum(f => Spot(phrases, [ReadWav(f)], match).Count) : 0;
        Console.WriteLine($"{folder} {match}: learned {phrases.Count}, understood {right} of {said}, mistaken {wrong}, false alarms {alarms}");
    }
}

void Listen(int seconds, string? name)
{
    using var devices = new NAudio.CoreAudioApi.MMDeviceEnumerator();
    string? id = name is null ? null : devices.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.DeviceState.Active).First(d => d.FriendlyName.Contains(name, StringComparison.OrdinalIgnoreCase)).ID;
    float loudest = 0;
    int pieces = 0;
    var process = Process.GetCurrentProcess();
    using (var listener = new SpeechListener(id, (chunk, _) => { pieces++; foreach (short s in chunk) loudest = Math.Max(loudest, Math.Abs(s / 32768f)); }))
    {
        Thread.Sleep(1500);
        var (before, at) = (process.TotalProcessorTime, pieces);
        Thread.Sleep(seconds * 1000);
        process.Refresh();
        Console.WriteLine($"loudest {loudest:0.000000}, {(process.TotalProcessorTime - before).TotalSeconds * 100 / seconds:0.0}% of one core, {process.PrivateMemorySize64 / 1e6:0} MB, problem: {listener.Problem ?? "none"}");
        Check($"microphone delivers {(pieces - at) / (double)seconds:0.0} pieces a second", Math.Abs((pieces - at) / (double)seconds - 12.5) < 0.7);
    }
}

// Runs the real app with WAV files in place of the microphone: teach three phrases, then use them.
void Spoken(string folder, string work)
{
    Settings.FilePath = Path.Combine(work, "settings.json");
    string clips = Path.Combine(work, "clips");
    Directory.CreateDirectory(clips);
    (new Settings { CheckUpdates = false, Folder = clips, Voice = true, SaveSound = false, ReplaySeconds = 15, SaveHotkey = "", ShortHotkey = "", RecordHotkey = "", ScreenshotHotkey = "", ReplayHotkey = "", MicrophoneHotkey = "", OpenHotkey = "" }).Save();
    AudioCapture.Sink? ear = null;
    SpeechListener.StandIn = sink => ear = sink;
    // Out of the way of whoever is using the PC.
    foreach (var window in new[] { typeof(MainWindow), typeof(TeachWindow) }) System.Windows.Window.ShowActivatedProperty.OverrideMetadata(window, new System.Windows.FrameworkPropertyMetadata(false));
    App app = null!;
    using var quit = new EventWaitHandle(false, EventResetMode.AutoReset);
    var started = new ManualResetEventSlim();
    var ui = new Thread(() =>
    {
        app = new App(new(false, EventResetMode.AutoReset), quit, false);
        app.Startup += (_, _) => app.Dispatcher.BeginInvoke(started.Set, System.Windows.Threading.DispatcherPriority.ContextIdle);
        app.Run();
    });
    ui.SetApartmentState(ApartmentState.STA);
    ui.Start();
    started.Wait();

    void Say(params string[] files) { foreach (var chunk in Chunks(files.Select(ReadWav))) { ear?.Invoke(0, chunk); Thread.Sleep(20); } Thread.Sleep(300); }
    T On<T>(Func<T> f) => app.Dispatcher.Invoke(f);
    void Click(System.Windows.Controls.Button b) => app.Dispatcher.BeginInvoke(() => b.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)));
    var main = On(() => app.Windows.OfType<MainWindow>().Single());
    On(() => main.Left = -6000);
    System.Windows.Controls.Button Row(VoiceCommand c) => On(() => main.PhraseRows.Children.Cast<System.Windows.Controls.DockPanel>().ElementAt((int)c).Children.OfType<System.Windows.Controls.Button>().Single());
    string RowText(VoiceCommand c) => On(() => ((System.Windows.Controls.TextBlock)Row(c).Content).Text);
    TeachWindow Open(VoiceCommand c) { Click(Row(c)); Thread.Sleep(800); return On(() => app.Windows.OfType<TeachWindow>().Single()); }
    string[] Wavs(string kind, VoiceCommand c) => [.. Directory.GetFiles(Path.Combine(folder, kind, c.ToString()), "*.wav").Order()];
    int Files(string pattern) => Directory.GetFiles(clips, pattern, SearchOption.AllDirectories).Length;
    void Picture(System.Windows.Window w, string name) => On(() =>
    {
        var root = (System.Windows.FrameworkElement)w.Content;
        var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        image.Render(w);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(work, name));
        png.Save(file);
        return root;
    });

    foreach (var (command, name) in new[] { (VoiceCommand.Save, "udi clip that"), (VoiceCommand.Record, "jarvis start recording"), (VoiceCommand.Stop, "jarvis stop recording") })
    {
        var teach = Open(command);
        On(() => teach.PhraseName.Text = name);
        Say(Wavs("teach", command));
        Check($"{command}: learned ({On(() => teach.Prompt.Text)}, warning: {On(() => teach.Warning.IsVisible ? teach.Warning.Text : "none")})", On(() => teach.Prompt.Text) == "Learned" && On(() => teach.SaveButton.IsEnabled));
        if (command == VoiceCommand.Save) Picture(teach, "learned.png");
        Say(Wavs("say", command)[0]);
        Check($"{command}: trying it out works", On(() => teach.Prompt.Text) == "Heard you");
        Click(teach.SaveButton);
        Thread.Sleep(500);
        Check($"{command}: phrase shown and kept", RowText(command) == name && Phrases.Load()[command].Takes.Length == 3);
    }
    Check("trying out a phrase saves nothing", Files("*") == 0);
    Say(Wavs("say", VoiceCommand.Save)[0]);
    Thread.Sleep(1500);
    Check($"saying it saves a clip ({On(() => main.VoiceNote.Text)})", Files("*.mp4") == 1);
    Say(Wavs("say", VoiceCommand.Record)[0]);
    Thread.Sleep(1500);
    Check("recording starts", On(() => main.RecordText.Text) == "Stop recording");
    Say(Wavs("say", VoiceCommand.Record)[1]);
    Thread.Sleep(500);
    Check("saying start again does not stop it", On(() => main.RecordText.Text) == "Stop recording");
    Say(Wavs("say", VoiceCommand.Stop)[0]);
    Thread.Sleep(1500);
    Check("recording stops and is saved", On(() => main.RecordText.Text) == "Start recording" && Files("* recording.mp4") == 1);
    On(() => main.VoiceTab.IsSelected = true);
    Thread.Sleep(400);
    Picture(main, "main.png");

    var again = Open(VoiceCommand.Save);
    On(() => again.PhraseName.Text = "clip it, udi");
    Check("a phrase can be renamed without teaching it again", On(() => again.SaveButton.IsEnabled));
    Click(again.SaveButton);
    Thread.Sleep(400);
    Check("the new name is shown", RowText(VoiceCommand.Save) == "clip it, udi");
    Say(Wavs("say", VoiceCommand.Save)[1]);
    Thread.Sleep(1500);
    Check("and it still works", Files("*.mp4") == 3);
    again = Open(VoiceCommand.Save);
    Click(again.RemoveButton);
    Thread.Sleep(400);
    Say(Wavs("say", VoiceCommand.Save)[0]);
    Thread.Sleep(1000);
    Check("a removed phrase does nothing", RowText(VoiceCommand.Save) == "Teach" && Files("*.mp4") == 3);
    On(() => main.Voice.IsChecked = false);
    Say(Wavs("say", VoiceCommand.Record)[0]);
    Thread.Sleep(800);
    Check("switched off, nothing reacts", On(() => main.RecordText.Text) == "Start recording");
    quit.Set();
    Check("quits", ui.Join(8000));
}

// The recorder, without messages, sounds or the clipboard, which belongs to whoever sits at the PC.
void Options(string folder)
{
    Settings.FilePath = Path.Combine(folder, "settings.json");
    var ui = new Thread(() =>
    {
        var here = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(here));
        var recorder = new Recorder(new Settings { Folder = folder, ShowMessages = false, SaveSound = false, ReplaySeconds = 15, Fps = 30, GameFolders = false, FreshAfterSave = true, JpegScreenshots = true, RecordLimit = 1, Pointer = false }, here);
        here.BeginInvoke(async () =>
        {
            try { await Run(); } catch (Exception e) { Check($"no error: {e}", false); }
            here.InvokeShutdown();
        });
        System.Windows.Threading.Dispatcher.Run();

        async Task Run()
        {
            var saved = new List<string>();
            recorder.FileSaved += saved.Add;
            recorder.Start();
            await recorder.ToggleRecordingAsync();
            Check("recording runs", recorder.IsRecording);
            var clock = Stopwatch.StartNew();
            await Task.Delay(18000);
            await recorder.SaveClipAsync();
            double left = recorder.Engine!.Buffered.Length / 1e7;
            Check($"after saving, the replay starts over ({left:0.0} s held)", left < 2);
            await Task.Delay(6000);
            await recorder.SaveClipAsync();
            await recorder.ApplyAsync(recorder.Settings with { FreshAfterSave = false, Pointer = true });
            await recorder.SaveClipAsync();
            await recorder.ScreenshotAsync();
            var lengths = saved.Take(3).Select(f => ClipLibrary.ReadLength(f)!.Value.TotalSeconds).ToList();
            Check($"the second clip only has what is new, the third has it all again ({string.Join(", ", lengths.Select(l => $"{l:0.0}"))} s)", lengths[0] is > 14 and < 17 && lengths[1] is > 5 and < 8.5 && lengths[2] is > 14 and < 17);
            Check($"files lie loose in the folder ({string.Join(", ", saved.Select(Path.GetFileName))})", saved.Count == 4 && saved.All(f => Path.GetDirectoryName(f) == folder) && saved[3].EndsWith(".jpg"));
            while (recorder.IsRecording && clock.Elapsed.TotalSeconds < 70) await Task.Delay(100);
            await Task.Delay(1500);
            Check($"the recording stopped by itself after {clock.Elapsed.TotalSeconds - 1.5:0} s", !recorder.IsRecording && saved.Count == 5 && ClipLibrary.ReadLength(saved[4]) is { TotalSeconds: > 59 and < 64 });
            await recorder.ShutdownAsync();
        }
    });
    ui.SetApartmentState(ApartmentState.STA);
    ui.Start();
    ui.Join();
}

void Looks(string folder)
{
    Settings.FilePath = Path.Combine(folder, "settings.json");
    (new Settings { ReplayOn = false, CheckUpdates = false }).Save();
    var ui = new Thread(() =>
    {
        _ = new App(new(false, EventResetMode.AutoReset), new(false, EventResetMode.AutoReset), true);
        var here = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(here));
        Phrases.Save(new() { [VoiceCommand.Save] = new("Jarvis clip that", [[new float[SpeechFeatures.Size]]]) });
        SpeechListener.StandIn = _ => { };
        var recorder = new Recorder(new Settings { Folder = @"C:\Videos\Jarvis", ReplayOn = false, Voice = true, Microphone = true, PushToTalk = true, Quality = Quality.Custom, SaveHotkey = "Alt+F10", ShortHotkey = "Ctrl+Alt+F11", RecordHotkey = "Alt+F9", ScreenshotHotkey = "Alt+F1" }, here);
        using var updates = new Updates("https://github.com/own/repo", "1.0", @"C:\Jarvis.exe", Updates.OwnKey(), new FakeGitHub(_ => (System.Net.HttpStatusCode.OK,
            """{"tag_name":"v1.4","html_url":"https://github.com/a","assets":[{"name":"Jarvis.exe","size":5,"browser_download_url":"https://github.com/a"},{"name":"Jarvis.exe.sig","size":5,"browser_download_url":"https://github.com/a"}]}"""u8.ToArray())));
        var window = new MainWindow(recorder, new Hotkeys(), new VoiceControl(recorder, here), updates) { WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -6000, Top = 0, Height = 1150, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        void Settle(int ms)
        {
            var wait = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (_, _) => { timer.Stop(); wait.Continue = false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(wait);
        }
        Settle(300);
        _ = updates.CheckAsync();
        Settle(700);
        Check("an update is offered", window.UpdateRow.IsVisible && window.UpdateText.Text == "Jarvis v1.4 is available.");
        foreach (var look in new[] { Look.Light, Look.Dark })
        {
            Theme.Apply(look);
            foreach (System.Windows.Controls.TabItem page in window.Tabs.Items)
            {
                page.IsSelected = true;
                Settle(200);
                var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                image.Render(window);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                using var file = File.Create(Path.Combine(folder, $"{look} {page.Header}.png"));
                png.Save(file);
            }
        }
        Environment.Exit(failures == 0 ? 0 : 1); // Windows ends the rest
    });
    ui.SetApartmentState(ApartmentState.STA);
    ui.Start();
    ui.Join();
}

void ReadmePicture(string clips, string path)
{
    string work = Directory.CreateTempSubdirectory("jarvis").FullName;
    Settings.FilePath = Path.Combine(work, "settings.json");
    (new Settings { ReplayOn = false, CheckUpdates = false, Look = Look.Light }).Save(); // for the app's own recorder: only one can capture at a time
    float[][] any = [new float[SpeechFeatures.Size]];
    Phrases.Save(new() { [VoiceCommand.Save] = new("Jarvis clip that", [any]), [VoiceCommand.Short] = new("Jarvis short clip", [any]), [VoiceCommand.Record] = new("Jarvis roll it", [any]) });
    SpeechListener.StandIn = _ => { };
    var ui = new Thread(() =>
    {
        var app = new App(new(false, EventResetMode.AutoReset), new(false, EventResetMode.AutoReset), true);
        var here = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(here));
        var recorder = new Recorder(new Settings { Folder = clips, Voice = true, ReplaySeconds = 30, SaveHotkey = "Alt+F10", ShortHotkey = "Ctrl+Alt+F11", RecordHotkey = "Alt+F9", ScreenshotHotkey = "Alt+F1" }, here);
        var window = new MainWindow(recorder, new Hotkeys(), new VoiceControl(recorder, here), new Updates()) { WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -6000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        recorder.Start();
        var wait = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(33) };
        timer.Tick += (_, _) => wait.Continue = false;
        timer.Start();
        window.VoiceTab.IsSelected = true;
        System.Windows.Threading.Dispatcher.PushFrame(wait);
        var content = (System.Windows.FrameworkElement)window.Content;
        var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)content.ActualWidth + 48, (int)content.ActualHeight + 20, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        image.Render(window);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var file = File.Create(path);
        png.Save(file);
        Environment.Exit(0); // Windows ends the capture
    });
    ui.SetApartmentState(ApartmentState.STA);
    ui.Start();
    ui.Join();
}

file sealed class FakeGitHub(Func<string, (System.Net.HttpStatusCode, byte[])> answer) : System.Net.Http.HttpMessageHandler
{
    protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken stop)
    {
        var (code, body) = answer(request.RequestUri!.AbsolutePath);
        return Task.FromResult(new System.Net.Http.HttpResponseMessage(code) { Content = new System.Net.Http.ByteArrayContent(body) });
    }
}
