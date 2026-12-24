using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;

namespace Jarvis.Engine;

public enum EngineState { Starting, Running, Interrupted, Failed }

/// <summary>
/// Captures one display from construction until Dispose, holding the last N seconds in memory.
/// Clips and recordings are both written from that memory.
/// </summary>
public sealed class ReplayEngine : IDisposable
{
    private readonly Settings _settings;
    private readonly Thread _thread;
    private readonly PacketRing _ring;
    private readonly AudioRing _system, _microphone;
    private readonly Lock _audioLock = new();
    private bool _separateTracks;
    private readonly ManualResetEventSlim _firstPacket = new();
    private volatile bool _stop;
    private volatile VideoEncoder? _encoder;
    private volatile IMFMediaType? _videoType;
    private volatile AudioCapture? _systemCapture, _microphoneCapture;
    private string? _microphoneId;
    private readonly Lock _cameraLock = new();
    private volatile Webcam? _camera;
    private string? _cameraId;
    private volatile Tuple<Corner, int> _cameraPlace = new(Corner.BottomRight, 22);
    private volatile TaskCompletionSource<Still>? _stillWanted;
    private Recording? _recording;
    private long _saved; // where the last clip ended, if the next one should start there

    public Display Display { get; }
    public int Width { get; }
    public int Height { get; }
    public int Fps => _settings.Fps;
    public EngineState State { get; private set; } = EngineState.Starting;
    public string? Problem { get; private set; }
    public string? EncoderName => _encoder?.Name;
    public bool IsHevc => _encoder?.IsHevc ?? false;
    public bool IsHardware => _encoder?.IsHardware ?? true;
    public string? AudioProblem => _systemCapture?.Problem ?? _microphoneCapture?.Problem;
    public string? CameraProblem => _camera?.Problem;
    /// <summary>What the webcam sees, or null if it is off.</summary>
    public LivePicture? CameraPicture => _camera?.Picture;
    public long SkippedFrames { get; private set; }
    /// <summary>Whether the mouse pointer is drawn. Can change at any time.</summary>
    public volatile bool Pointer;
    public (long Length, long Bytes) Buffered => _ring.Stats is var (length, bytes) ? (Math.Min(length, Clock.Now - Volatile.Read(ref _saved)), bytes) : default;

    /// <summary>State or Problem changed. Raised on the capture thread.</summary>
    public event Action? Changed;

    public ReplayEngine(Settings settings, Display display)
    {
        (_settings, Display) = (settings, display);
        (Width, Height) = settings.VideoSize(display.Width, display.Height);
        int bitrate = settings.Bitrate(Width, Height);
        _ring = new PacketRing(settings.ReplaySeconds * Clock.Second);
        // Spare seconds cover the lead-in to the first keyframe and the time it takes to write a clip out.
        _system = new AudioRing(settings.ReplaySeconds + 30);
        _microphone = new AudioRing(settings.ReplaySeconds + 30, mono: true);
        Pointer = settings.Pointer;
        SetAudio(settings);
        SetCamera(settings);
        _thread = new Thread(() => Run(bitrate)) { IsBackground = true, Name = "Capture", Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    private void Set(EngineState state, string? problem = null)
    {
        if (State == state && Problem == problem) return;
        (State, Problem) = (state, problem);
        Changed?.Invoke();
    }

    private void Run(int bitrate)
    {
        uint task = 0;
        nint priority = AvSetMmThreadCharacteristicsW("Capture", ref task);
        try { Capture(bitrate); }
        catch (Exception e)
        {
            Log.Write($"Capture stopped: {e}");
            Set(EngineState.Failed, e is SharpGenException ? "The graphics driver stopped responding." : e.Message);
        }
        finally { if (priority != 0) AvRevertMmThreadCharacteristics(priority); }
    }

    private void Capture(int bitrate)
    {
        using var device = CreateDevice(Display.AdapterLuid);
        using var source = new DesktopSource(device, Display.DeviceName);
        using var renderer = new FrameRenderer(device, Width, Height);
        using var encoder = VideoEncoder.Create(device, Width, Height, Fps, bitrate, OnPacket, hevc: _settings.Hevc);
        using var timer = new PrecisionTimer();
        _encoder = encoder;
        Log.Write($"Capturing {Display.DeviceName} on {Display.AdapterName} at {Width}x{Height}@{Fps}, {bitrate / 1_000_000} Mbit/s, {encoder.Name}");

        Nv12Texture? current = null;
        bool dirty = false, pointed = false;
        (Overlay? Overlay, int Version) shown = default;
        long epoch = Clock.Now, tick = 0;
        while (!_stop)
        {
            // Frames sit on an exact grid, so the clip has a constant frame rate that editors handle well.
            tick++;
            long late = (Clock.Now - epoch) * Fps / Clock.Second - tick;
            if (late >= Fps / 10 && late <= 5 * Fps && current is not null)
            {
                // The driver froze, typically for a second while a game switches display mode. The screen was
                // blank anyway, so fill the hole with the last picture to keep the frame rate and sound in step.
                // The encoder can freeze again in here, so patience is counted in attempts, not in time.
                int attempts = 2000;
                for (int filled = 0; late > 0 && attempts > 0 && filled < 10 * Fps; filled++, tick++)
                {
                    while (!encoder.Submit(current, epoch + tick * Clock.Second / Fps) && --attempts > 0) { Thread.Sleep(1); encoder.Pump(); }
                    late = (Clock.Now - epoch) * Fps / Clock.Second - tick - 1;
                }
            }
            if (late > 0) { tick += late; SkippedFrames += late; } // brief overload or sleep: carry on from now
            long time = epoch + tick * Clock.Second / Fps;
            encoder.PumpUntil(time, timer);

            bool pointer = Pointer;
            dirty |= source.Update(500 / Fps, pointer, encoder.IsBehind ? 0 : 250 / Fps) || pointer != pointed; // waits at most half a frame
            encoder.Pump();
            (Overlay? Overlay, int Version) webcam = default;
            if (_camera?.Picture is { Version: > 0 and var version } picture) webcam = (new Overlay(picture, _cameraPlace.Item1, _cameraPlace.Item2), version);
            dirty |= webcam != shown;
            if (dirty && encoder.Rent() is { } target)
                lock (source.Gate)
                    if (source is { Ready: true, Frame: { } frame })
                    {
                        renderer.Render(frame, source.Rotation, pointer && source.CursorVisible ? source.Cursor : null, source.CursorPosition, target, webcam.Overlay);
                        (shown, pointed) = (webcam, pointer);
                        current = target;
                        dirty = false;
                    }

            if (_stillWanted is { } still)
                lock (source.Gate)
                    if (source is { Ready: true, Frame: { } frame })
                    {
                        _stillWanted = null;
                        try { still.SetResult(Still.Read(device, frame, source.Rotation)); } catch (Exception e) { still.SetException(e); }
                    }

            if (current is not null)
            {
                if (!encoder.Submit(current, time)) SkippedFrames++;
                if (_videoType is null && encoder.OutputType is { } type) { _videoType = type; _firstPacket.Set(); }
            }

            if (source.LostSince is { } since && Clock.Now - since > Clock.Second)
            {
                if (source.Problem is not null) Set(EngineState.Interrupted, source.Problem);
            }
            else if (_videoType is not null) Set(EngineState.Running);

            if (tick % Fps == 0) device.DeviceRemovedReason.CheckError();
        }
        encoder.Drain();
    }

    private void OnPacket(ReadOnlySpan<byte> data, long time, long duration, bool key) => _ring.Add(data, time, duration, key);

    public static ID3D11Device CreateDevice(long adapterLuid)
    {
        using var adapter = Display.FindAdapter(adapterLuid) ?? throw new InvalidOperationException("The graphics adapter is gone.");
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        var result = D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport, levels, out ID3D11Device? device);
        if (result.Failure) D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, levels, out device).CheckError();
        using (var threads = device!.QueryInterface<ID3D11Multithread>()) threads.SetMultithreadProtected(true); // the encoder uses the device from its own threads
        // Without this a game running the GPU flat out starves capture and the clip stutters.
        using (var dxgi = device.QueryInterface<IDXGIDevice>()) try { dxgi.SetGPUThreadPriority(7); } catch { }
        return device;
    }

    /// <summary>Loudness over the replay window, oldest first, for the strip in the window.</summary>
    public void ReadPeaks(float[] peaks)
    {
        Array.Clear(peaks);
        long now = Clock.Now;
        foreach (var ring in new[] { _system, _microphone }) ring.AddPeaks(AudioRing.FrameAt(now - _settings.ReplaySeconds * Clock.Second), AudioRing.FrameAt(now), peaks);
    }

    /// <summary>Applies the sound settings. Works while running, so the replay and any recording carry on.</summary>
    public void SetAudio(Settings s)
    {
        lock (_audioLock)
        {
            if (_stop) return;
            _separateTracks = s.SeparateTracks;
            if (_systemCapture is null && s.SystemAudio) _systemCapture = new AudioCapture(_system, true, null);
            else if (_systemCapture is { } old && !s.SystemAudio) { _systemCapture = null; Task.Run(old.Dispose); }

            if (_microphoneCapture is { } mic && (!s.Microphone || _microphoneId != s.MicrophoneId)) { _microphoneCapture = null; mic.Dispose(); }
            if (_microphoneCapture is null && s.Microphone) _microphoneCapture = new AudioCapture(_microphone, false, _microphoneId = s.MicrophoneId);

            if (_systemCapture is { } sys) sys.Gain = s.SystemVolume / 100f;
            if (_microphoneCapture is { } m)
            {
                m.Gain = s.MicrophoneVolume / 100f;
                m.TalkKey = Hotkeys.TalkKey(s);
            }
        }
    }

    /// <summary>Applies the webcam settings. Works while running, like <see cref="SetAudio"/>.</summary>
    public void SetCamera(Settings s)
    {
        lock (_cameraLock)
        {
            if (_stop) return;
            _cameraPlace = new(s.WebcamCorner, s.WebcamSize);
            if (_camera is { } old && (!s.Webcam || _cameraId != s.WebcamId)) { _camera = null; Task.Run(old.Dispose); }
            // Enough rows for the largest size, so changing the size does not restart the camera.
            if (_camera is null && s.Webcam) _camera = new Webcam(_cameraId = s.WebcamId, Math.Min(Width, Height) * Settings.WebcamSizes[^1] / 100, s.WebcamMirror);
            else if (_camera is { } camera) camera.Mirror = s.WebcamMirror;
        }
    }

    /// <summary>
    /// The audio tracks a file starting at <paramref name="from"/> should have. The microphone can be switched on
    /// halfway through a recording, so <paramref name="open"/> files get room for it up front.
    /// </summary>
    private AudioRing[][] Tracks(long from, bool open)
    {
        long frame = AudioRing.FrameAt(from);
        bool system = _systemCapture is not null || _system.HasSince(frame), mic = _microphoneCapture is not null || _microphone.HasSince(frame);
        if (!system && !mic && !open) return [];
        return _separateTracks ? [[_system], [_microphone]] : [[_system, _microphone]];
    }

    /// <summary>The picture on the display right now, without the mouse pointer.</summary>
    public async Task<Still> StillAsync()
    {
        var wanted = new TaskCompletionSource<Still>(TaskCreationOptions.RunContinuationsAsynchronously);
        _stillWanted = wanted;
        if (await Task.WhenAny(wanted.Task, Task.Delay(2000)) == wanted.Task) return await wanted.Task;
        _stillWanted = null;
        throw new InvalidOperationException(Problem ?? "The display did not send a picture. Try again.");
    }

    /// <summary>Writes the last <paramref name="seconds"/> to <paramref name="path"/>. Returns the clip's length.</summary>
    /// <param name="fresh">Leaves out what the previous fresh clip already has, except for up to a second before the next keyframe.</param>
    public Task<TimeSpan> SaveAsync(string path, int seconds, bool fresh = false)
    {
        long to = Clock.Now, from = to - seconds * Clock.Second;
        if (fresh) from = Math.Max(from, _saved);
        return Task.Run(() =>
        {
            Thread.Sleep(150); // let the last frames and sound before the key press come out of the pipeline
            if (_videoType is not { } type) throw new InvalidOperationException(Problem ?? "Nothing was captured yet. Try again in a second.");
            using var slice = _ring.Take(from, to);
            if (slice.Packets.Count == 0) throw new InvalidOperationException(Problem ?? "Nothing was captured yet. Try again in a second.");
            Disk.Require(path, slice.Packets.Sum(p => (long)p.Length) + 20_000_000);
            using var writer = new ClipWriter(path, type, Tracks(from, false));
            writer.Write(slice.Packets);
            writer.Finish();
            Volatile.Write(ref _saved, fresh ? to : 0);
            return TimeSpan.FromTicks(writer.Length);
        });
    }

    public bool IsRecording => _recording is not null;
    public TimeSpan RecordingLength => _recording?.Length ?? default;

    /// <summary>Raised if a recording ends by itself, with the reason.</summary>
    public event Action<string>? RecordingFailed;

    public void StartRecording(string path)
    {
        if (_recording is not null) return;
        if (!_firstPacket.Wait(5000) || _videoType is not { } type) throw new InvalidOperationException(Problem ?? "Capture did not start.");
        _recording = new Recording(path, _ring, type, Tracks(Clock.Now, true), reason => { _recording = null; RecordingFailed?.Invoke(reason); });
    }

    /// <summary>Finishes the recording and returns its length.</summary>
    public async Task<TimeSpan> StopRecordingAsync()
    {
        if (Interlocked.Exchange(ref _recording, null) is not { } r) return default;
        return await r.StopAsync();
    }

    public void Dispose()
    {
        try { StopRecordingAsync().Wait(15000); } catch { /* already logged */ }
        _stop = true;
        _thread.Join(5000);
        lock (_cameraLock) _camera?.Dispose();
        lock (_audioLock)
        {
            _systemCapture?.Dispose();
            _microphoneCapture?.Dispose();
        }
        _ring.Dispose();
    }

    [DllImport("avrt", CharSet = CharSet.Unicode)] private static extern nint AvSetMmThreadCharacteristicsW(string task, ref uint index);
    [DllImport("avrt")] private static extern bool AvRevertMmThreadCharacteristics(nint handle);
}

/// <summary>Follows the ring and writes everything new to one file until stopped.</summary>
internal sealed class Recording
{
    private readonly PacketRing _ring;
    private readonly ClipWriter _writer;
    private readonly string _path;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task<TimeSpan> _work;
    private readonly long _from = Clock.Now;

    public TimeSpan Length => TimeSpan.FromTicks(Clock.Now - _from);

    public Recording(string path, PacketRing ring, IMFMediaType type, AudioRing[][] tracks, Action<string> failed)
    {
        (_ring, _path) = (ring, path);
        Disk.Require(path, 200_000_000);
        _writer = new ClipWriter(path, type, tracks);
        _work = Task.Run(() => Work(failed));
    }

    private async Task<TimeSpan> Work(Action<string> failed)
    {
        long last = 0;
        try
        {
            using (var first = _ring.Take(_from, long.MaxValue)) Write(first);
            for (int i = 1; ; i++)
            {
                bool stopping = _stop.IsCancellationRequested;
                // Stay a little behind live so the sound for each frame has arrived before it is written.
                using (var slice = last == 0 ? _ring.Take(_from, long.MaxValue) : _ring.TakeAfter(last)) Write(slice);
                if (stopping) break;
                if (i % 20 == 0) Disk.Require(_path, 200_000_000);
                try { await Task.Delay(250, _stop.Token); }
                catch (OperationCanceledException) { await Task.Delay(200); }
            }
            _writer.Finish();
            return TimeSpan.FromTicks(_writer.Length);
        }
        catch (Exception e)
        {
            Log.Write($"Recording ended: {e}");
            string reason = e.Message;
            // Keep what was recorded so far if the file can still be closed properly.
            try { _writer.Finish(); reason += " The recording up to that point was kept."; } catch { _writer.Dispose(); }
            if (!_stop.IsCancellationRequested) failed(reason);
            throw new InvalidOperationException(reason, e);
        }

        void Write(PacketSlice slice)
        {
            long until = _stop.IsCancellationRequested ? long.MaxValue : Clock.Now - Clock.Second / 5;
            var ready = slice.Packets.Where(p => p.Time <= until).ToList();
            if (ready.Count == 0) return;
            _writer.Write(ready);
            last = ready[^1].Time;
        }
    }

    public Task<TimeSpan> StopAsync() { _stop.Cancel(); return _work; }
}

internal static class Disk
{
    public static void Require(string path, long bytes)
    {
        string? root = Path.GetPathRoot(Path.GetFullPath(path));
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return; // network share: size unknown, just try
        var drive = new DriveInfo(root);
        if (!drive.IsReady) throw new IOException($"Drive {root} is not available. Choose another clips folder.");
        if (drive.AvailableFreeSpace < bytes) throw new IOException($"Drive {root} is almost full. Free up space or choose another clips folder.");
    }
}
