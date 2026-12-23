using Vortice.MediaFoundation;

namespace Jarvis.Engine;

/// <summary>
/// Cuts a piece out of an MP4 by copying its packets, so it is quick and nothing loses quality. Video can only
/// start on a keyframe; Jarvis writes one every second, so the cut begins at most a second early.
/// </summary>
public static class ClipTrimmer
{
    private const int AllStreams = unchecked((int)0xFFFFFFFE), EndOfStream = 2;

    public static void Trim(string source, string target, TimeSpan from, TimeSpan to)
    {
        string partial = target + ".partial";
        try { Copy(source, partial, from.Ticks, to.Ticks); File.Move(partial, target); }
        catch { try { File.Delete(partial); } catch { } throw; }
    }

    /// <summary>Replaces a clip with its trimmed version. The original goes to the Recycle Bin.</summary>
    /// <param name="owner">The window for Windows' question if there is no Recycle Bin there.</param>
    public static void TrimOriginal(string path, TimeSpan from, TimeSpan to, nint owner = 0)
    {
        string shorter = path + ".trimming"; // not .mp4, so it never shows up as a clip
        try
        {
            Trim(path, shorter, from, to);
            for (int attempt = 0; ; attempt++) // a player may take a moment to let go of the file
                try { ClipLibrary.RecycleOrThrow(owner, path); break; }
                catch (IOException) when (attempt < 20) { Thread.Sleep(100); }
            File.Move(shorter, path);
        }
        catch when (File.Exists(path)) { File.Delete(shorter); throw; } // the original is still there, so drop the copy
    }

    private static void Copy(string source, string partial, long from, long to)
    {
        using var input = MediaFactory.MFCreateFile(FileAccessMode.MfAccessModeRead, FileOpenMode.MfOpenModeFailIfNotExist, FileFlags.None, source);
        using var reader = MediaFactory.MFCreateSourceReaderFromByteStream(input, null!);
        using var output = MediaFactory.MFCreateFile(FileAccessMode.MfAccessModeReadwrite, FileOpenMode.MfOpenModeDeleteIfExist, FileFlags.None, partial);
        using var options = MediaFactory.MFCreateAttributes(2);
        options.Set(TranscodeAttributeKeys.TranscodeContainertype, ClipWriter.Mp4);
        options.Set(SinkWriterAttributeKeys.DisableThrottling, 1u);
        using var writer = MediaFactory.MFCreateSinkWriterFromURL(null!, output, options);

        reader.SetStreamSelection(AllStreams, true);
        var types = new List<IMFMediaType>();
        try
        {
            while (true) types.Add(reader.GetNativeMediaType(types.Count, 0));
        }
        catch (SharpGen.Runtime.SharpGenException) { /* no more streams */ }
        int video = types.FindIndex(t => t.GetGUID(MediaTypeAttributeKeys.MajorType) == MediaTypeGuids.Video);
        if (video < 0) throw new InvalidOperationException("This file has no video.");
        AddParameterSets(types[video]);
        var streams = new int[types.Count];
        // Clips store video first, but Windows' reader lists the tracks backwards. Where it puts the video tells which way it went.
        var order = Enumerable.Range(0, types.Count);
        foreach (int i in video == 0 ? order : order.Reverse())
            using (types[i])
            {
                reader.SetCurrentMediaType(i, types[i]);
                streams[i] = writer.AddStream(types[i]);
                writer.SetInputMediaType(streams[i], types[i], null!);
            }
        writer.BeginWriting();

        reader.SetCurrentPosition(from); // lands on the keyframe at or before
        long start = -1;
        var early = new List<(int Stream, IMFSample Sample)>(); // sound read before the first picture fixes the start
        var done = new bool[streams.Length];
        while (done.Contains(false))
        {
            using var sample = reader.ReadSample(AllStreams, 0, out int stream, out var flags, out long time);
            if (((int)flags & EndOfStream) != 0) done[stream] = true;
            if (sample is null) continue;
            if (time >= to) { done[stream] = true; reader.SetStreamSelection(stream, false); continue; }
            if (start < 0)
            {
                if (stream != video) { early.Add((stream, sample.QueryInterface<IMFSample>())); continue; }
                start = time;
                foreach (var (s, held) in early) using (held) Write(s, held);
                early.Clear();
            }
            Write(stream, sample);
        }
        foreach (var (_, held) in early) held.Dispose();
        if (start < 0) throw new InvalidOperationException("Nothing to keep between those points.");
        writer.Finalize();

        void Write(int stream, IMFSample sample)
        {
            long at = sample.SampleTime - start;
            if (at < 0) return;
            sample.SampleTime = at;
            if (sample.GetUInt64(DecodeTimestamp, out _).Success) sample.DeleteItem(DecodeTimestamp); // would still be on the old timeline
            writer.WriteSample(streams[stream], sample);
        }
    }

    /// <summary>
    /// Windows' MP4 reader leaves HEVC parameter sets out of the stream type, and the writer then produces a file
    /// nobody can play. Copy them over from the hvcC record in the original's sample description.
    /// </summary>
    private static void AddParameterSets(IMFMediaType type)
    {
        if (type.GetBlobSize(MediaTypeAttributeKeys.MpegSequenceHeader, out uint size).Success && size > 0) return;
        if (type.GetBlobSize(SampleDescription, out _).Failure) throw new InvalidOperationException("This kind of video can't be trimmed.");
        byte[] sets = NalUnits.FromHvcc(type.GetBlob(SampleDescription));
        if (sets.Length == 0) throw new InvalidOperationException("This kind of video can't be trimmed.");
        type.SetBlob(MediaTypeAttributeKeys.MpegSequenceHeader, sets);
    }

    private static readonly Guid SampleDescription = new("261e9d83-9529-4b8f-a111-8b9c950a81a9");
    private static readonly Guid DecodeTimestamp = new("73a954d4-09e2-4861-befc-94bd97c08e6e");
}
