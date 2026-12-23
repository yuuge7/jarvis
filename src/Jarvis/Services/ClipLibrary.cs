using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Jarvis;

public sealed partial record ClipFile(string Path, DateTime Taken, long Size, TimeSpan? Length)
{
    public bool IsPicture => ClipLibrary.IsPicture(Path);
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    /// <summary>The game and what kind of clip it is, without the date that every automatic name carries. Renamed clips show their whole name.</summary>
    public string Title => Automatic().Match(Name) is { Success: true } m ? m.Groups[1].Value + m.Groups[2].Value : Name;
    /// <summary>The game an automatic name begins with, or null for other names.</summary>
    public string? Game => Automatic().Match(Name) is { Success: true } m ? m.Groups[1].Value : null;
    [System.Text.RegularExpressions.GeneratedRegex(@"^(.+?) \d{4}-\d\d-\d\d \d\d\.\d\d\.\d\d(.*)$")] private static partial System.Text.RegularExpressions.Regex Automatic();
    public string When => Taken.Date == DateTime.Today ? $"Today {Taken:t}" : Taken.Date == DateTime.Today.AddDays(-1) ? $"Yesterday {Taken:t}" : $"{Taken:d} {Taken:t}";
    public string LengthText => Length is { } t ? (t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss")) : "";
    public string Details => $"{When}, {(Size < 9_950_000 ? $"{Size / 1e6:0.0} MB" : Size < 1_000_000_000 ? $"{Size / 1e6:0} MB" : $"{Size / 1e9:0.0} GB")}";
}

public static class ClipLibrary
{
    private static readonly EnumerationOptions Everywhere = new() { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true };

    private static IEnumerable<FileInfo> Files(string folder) =>
        new DirectoryInfo(folder).EnumerateFiles("*", Everywhere).Where(f => f.Extension.ToLowerInvariant() is ".mp4" or ".png" or ".jpg");

    public static bool IsPicture(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg";

    /// <param name="unfinished">A file that is still being written and does not count as a clip yet.</param>
    public static long SizeOf(string folder, string? unfinished = null) =>
        (Directory.Exists(folder) ? Files(folder).Sum(f => f.Length) : 0) + (unfinished is not null && new FileInfo(unfinished) is { Exists: true } file ? file.Length : 0);

    /// <param name="Shown">The newest ones that match the filter.</param>
    /// <param name="Matching">How many match, shown or not.</param>
    /// <param name="Games">Folders with clips in them, for the filter.</param>
    /// <param name="Size">Bytes in the whole folder.</param>
    public sealed record Listing(List<ClipFile> Shown, int Matching, List<string> Games, long Size);

    /// <param name="pictures">True for screenshots, false for videos, null for both.</param>
    /// <param name="game">Only clips in this game's folder, or null for all.</param>
    public static Listing List(string folder, int count, bool? pictures = null, string? game = null)
    {
        if (!Directory.Exists(folder)) return new([], 0, [], 0);
        var all = Files(folder).ToList();
        var games = all.Select(f => GameOf(folder, f)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        var matching = all.Where(f => (pictures is null || pictures == IsPicture(f.Name)) && (game is null || string.Equals(GameOf(folder, f), game, StringComparison.OrdinalIgnoreCase))).ToList();
        var shown = matching.OrderByDescending(f => f.LastWriteTimeUtc).Take(count)
            .Select(f => new ClipFile(f.FullName, f.LastWriteTime, f.Length, IsPicture(f.Name) ? null : ReadLength(f.FullName))).ToList();
        return new(shown, matching.Count, games, all.Sum(f => f.Length));
    }

    /// <summary>The folder right below the clips folder. Files that lie loose in it may have the game in their name.</summary>
    private static string? GameOf(string folder, FileInfo file) =>
        Path.GetRelativePath(folder, file.FullName).Split(Path.DirectorySeparatorChar) is { Length: > 1 } parts ? parts[0] : new ClipFile(file.FullName, default, 0, null).Game;

    /// <summary>Renames a clip, keeping its type and folder. Returns what is wrong, or null if it worked.</summary>
    public static string? Rename(string path, string name)
    {
        name = name.Trim().TrimEnd('.');
        if (name.Length == 0) return "Type a name.";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "A name can't contain \\ / : * ? \" < > |";
        if (ForegroundApp.IsReserved(name)) return "Windows reserves that name. Pick another one.";
        string target = Path.Combine(Path.GetDirectoryName(path)!, name + Path.GetExtension(path));
        if (target == path) return null;
        if (File.Exists(target) && !target.Equals(path, StringComparison.OrdinalIgnoreCase)) return "Another clip already has that name.";
        try { File.Move(path, target); return null; }
        catch (Exception e)
        {
            Log.Write($"Rename: {e.Message}");
            return e is FileNotFoundException ? "The clip is gone." : "The clip can't be renamed. Close any app that is playing it and try again.";
        }
    }

    /// <summary>Reads the length from the MP4 header (moov/mvhd) without opening a decoder.</summary>
    internal static TimeSpan? ReadLength(string path)
    {
        try
        {
            using var r = new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            var s = r.BaseStream;
            long end = s.Length;
            while (s.Position + 8 <= end)
            {
                long at = s.Position, size = Big32();
                string type = System.Text.Encoding.ASCII.GetString(r.ReadBytes(4));
                if (size == 1) size = (long)Big32() << 32 | Big32();
                else if (size == 0) size = end - at;
                if (size < 8) return null;
                if (type == "moov") { end = at + size; continue; } // look inside
                if (type == "mvhd")
                {
                    bool wide = r.ReadByte() == 1;
                    s.Seek(3 + (wide ? 16 : 8), SeekOrigin.Current);
                    double scale = Big32(), length = wide ? ((long)Big32() << 32 | Big32()) : Big32();
                    return scale > 0 ? TimeSpan.FromSeconds(length / scale) : null;
                }
                s.Position = at + size;
            }
            uint Big32() => System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(r.ReadUInt32());
        }
        catch { /* half-written or not an MP4 */ }
        return null;
    }

    public static void Play(string path) => Open(path);

    public static void OpenFolder(string folder)
    {
        try { Directory.CreateDirectory(folder); Open(folder); }
        catch (Exception e) { Log.Write($"Open folder: {e.Message}"); }
    }

    public static void Reveal(string path)
    {
        try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch (Exception e) { Log.Write($"Reveal: {e.Message}"); }
    }

    internal static void Open(string what)
    {
        try { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true }); } catch (Exception e) { Log.Write($"Open: {e.Message}"); }
    }

    /// <summary>Puts the file itself on the clipboard, ready to paste into a chat or folder.</summary>
    public static bool Copy(params string[] paths)
    {
        try
        {
            Clipboard.SetDataObject(Parcel(paths), true);
            return true;
        }
        catch (Exception e) { Log.Write($"Copy: {e.Message}"); return false; }
    }

    internal static DataObject Parcel(params string[] paths)
    {
        var data = new DataObject();
        data.SetFileDropList([.. paths]);
        // Image editors want the picture, not the file.
        if (paths is [var one] && IsPicture(one)) data.SetImage(BitmapFrame.Create(new Uri(one), BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
        return data;
    }

    public static void Recycle(nint owner, params string[] paths)
    {
        try { RecycleOrThrow(owner, paths); } catch (Exception e) { Log.Write($"Delete: {e.Message}"); }
    }

    /// <summary>
    /// Moves files to the Recycle Bin. Network drives have none, and some files are too big for it. Windows then asks before
    /// it deletes them for good, and <see cref="OperationCanceledException"/> means the user said no.
    /// </summary>
    /// <param name="owner">The window that the question belongs to.</param>
    public static void RecycleOrThrow(nint owner, params string[] paths)
    {
        if (paths.Length == 0) return;
        if (Array.Find(paths, p => !File.Exists(p)) is { } gone) throw new FileNotFoundException("The clip is gone.", gone);
        const uint delete = 3;
        const ushort silent = 0x4, allowUndo = 0x40, warnIfPermanent = 0x4000; // "no confirmation" would also silence the question on network drives
        var work = new FileOperation { Owner = owner, What = delete, From = string.Join('\0', paths) + "\0", Flags = silent | allowUndo | warnIfPermanent };
        int result = SHFileOperationW(ref work);
        const int cancelled = 1223, cancelledByShell = 0x75;
        if (work.Aborted || result is cancelled or cancelledByShell) throw new OperationCanceledException("Nothing was deleted, because you said no.");
        if (result != 0) throw new IOException($"Windows could not delete the clip, error 0x{result:X}.");
    }

    /// <summary>The same thumbnail Explorer shows.</summary>
    public static BitmapSource? Thumbnail(string path)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        nint bitmap = 0;
        try
        {
            SHCreateItemFromParsingName(path, 0, iid, out var item);
            const int thumbnailOnly = 0x8; // without "bigger is fine", which returns full video frames of 8 MB each
            if (item.GetImage(new Size32 { W = 384, H = 216 }, thumbnailOnly, out bitmap) != 0) return null;
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch { return null; }
        finally { if (bitmap != 0) DeleteObject(bitmap); }
    }

    private struct Size32 { public int W, H; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public nint Owner;
        public uint What;
        public string From; // each name ends with a zero, and the list with another
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public nint Names;
        public string? Title;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern int SHFileOperationW(ref FileOperation operation);

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory { [PreserveSig] int GetImage(Size32 size, int flags, out nint bitmap); }

    [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint handle);
}
