// The paired phone as Windows exposes it (Link to Windows / Mobile devices): %USERPROFILE%\CrossDevice\<name>\storage,
// a cloud-files sync root. Files are online-only placeholders; reading one downloads it. Thumbnails come from the
// shell (the provider serves them) without downloading the file.
using System.Runtime.InteropServices;

namespace FoldImport;

sealed record Phone(string Name, string Storage)
{
    public static Phone? Find(string? name)
    {
        var baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "CrossDevice");
        if (!Directory.Exists(baseDir)) return null;
        foreach (var d in Directory.EnumerateDirectories(baseDir))
        {
            var st = Path.Combine(d, "storage");
            if (!Directory.Exists(Path.Combine(st, "DCIM"))) continue;
            var n = Path.GetFileName(d);
            if (name == null || n.Equals(name, StringComparison.OrdinalIgnoreCase)) return new Phone(n, st);
        }
        return null;
    }

    public static readonly string[] PhotoExt = [".jpg", ".jpeg", ".png", ".heic", ".heif", ".webp", ".gif", ".dng", ".bmp"];
    public static readonly string[] VideoExt = [".mp4", ".mov", ".3gp", ".mkv", ".webm"];
    public static bool IsVideo(string p) => VideoExt.Contains(Path.GetExtension(p).ToLowerInvariant());
    public static bool IsMedia(string p) { var e = Path.GetExtension(p).ToLowerInvariant(); return PhotoExt.Contains(e) || VideoExt.Contains(e); }

    /// Every photo and video on the phone, newest first. Skips Android/ (app data) and hidden folders (.thumbnails).
    public List<FileInfo> ScanMedia()
    {
        var list = new List<FileInfo>();
        var stack = new Stack<string>(); stack.Push(Storage);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var n = Path.GetFileName(sub);
                    if (n.StartsWith('.') || (dir == Storage && n.Equals("Android", StringComparison.OrdinalIgnoreCase))) continue;
                    stack.Push(sub);
                }
                foreach (var f in Directory.EnumerateFiles(dir))
                    if (IsMedia(f) && !Path.GetFileName(f).StartsWith('.')) list.Add(new FileInfo(f));
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        list.Sort((a, b) => b.LastWriteTime.CompareTo(a.LastWriteTime));
        return list;
    }

    // ---- thumbnails (IShellItemImageFactory) ------------------------------------------------------------------
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm); }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string p, IntPtr b, [MarshalAs(UnmanagedType.LPStruct)] Guid r, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory f);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

    /// Shell thumbnail; thumbnailOnly avoids falling back to the file's icon. Null when none.
    public static Bitmap? Thumbnail(string path, int size, bool thumbnailOnly = true)
    {
        try
        {
            SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var f);
            int hr = f.GetImage(new SIZE { cx = size, cy = size }, thumbnailOnly ? 0x8 : 0x0, out var h);
            Marshal.ReleaseComObject(f);
            if (hr != 0 || h == IntPtr.Zero) return null;
            try { return ToArgb(h); } finally { DeleteObject(h); }
        }
        catch { return null; }
    }

    // Image.FromHbitmap drops alpha; copy the DIB section's bits so icons keep transparency
    static Bitmap ToArgb(IntPtr hbm)
    {
        using var tmp = Image.FromHbitmap(hbm);
        var dst = new Bitmap(tmp.Width, tmp.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var bd = tmp.LockBits(new Rectangle(0, 0, tmp.Width, tmp.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, tmp.PixelFormat);
        var dd = dst.LockBits(new Rectangle(0, 0, dst.Width, dst.Height), System.Drawing.Imaging.ImageLockMode.WriteOnly, dst.PixelFormat);
        try
        {
            int bpp = Image.GetPixelFormatSize(tmp.PixelFormat) / 8;
            var row = new byte[Math.Abs(bd.Stride)]; var outRow = new byte[dst.Width * 4];
            bool anyAlpha = false;
            var rows = new byte[tmp.Height][];
            for (int y = 0; y < tmp.Height; y++)
            {
                Marshal.Copy(bd.Scan0 + y * bd.Stride, row, 0, row.Length);
                rows[y] = (byte[])row.Clone();
                if (bpp == 4) for (int x = 0; x < tmp.Width && !anyAlpha; x++) if (row[x * 4 + 3] != 0) anyAlpha = true;
            }
            for (int y = 0; y < tmp.Height; y++)
            {
                var r = rows[y];
                for (int x = 0; x < tmp.Width; x++)
                {
                    int o = x * bpp;
                    outRow[x * 4] = r[o]; outRow[x * 4 + 1] = r[o + 1]; outRow[x * 4 + 2] = r[o + 2];
                    outRow[x * 4 + 3] = bpp == 4 && anyAlpha ? r[o + 3] : (byte)255;
                }
                Marshal.Copy(outRow, 0, dd.Scan0 + y * dd.Stride, outRow.Length);
            }
        }
        finally { tmp.UnlockBits(bd); dst.UnlockBits(dd); }
        return dst;
    }
}

/// Copies the chosen phone files into the target folder (downloading online-only ones), never overwriting.
sealed class ImportProgress : Form
{
    readonly ProgressBar _bar = new() { Dock = DockStyle.Top, Height = 22 };
    readonly Label _label = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    public List<string> Copied { get; } = [];
    public string? Error { get; private set; }

    ImportProgress(IReadOnlyList<string> files, string target)
    {
        Text = "Importing from Fold"; FormBorderStyle = FormBorderStyle.FixedDialog; ControlBox = false;
        StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(420, 70); Padding = new Padding(12);
        _bar.Maximum = files.Count;
        Controls.Add(_label); Controls.Add(_bar);
        Shown += async (_, _) =>
        {
            // protected folder (C:\ ...): download into a staging folder, then one UAC prompt moves everything in
            string? staging = Deliver.CanWrite(target) ? null : Deliver.NewStaging();
            string dest = staging ?? target;
            for (int i = 0; i < files.Count; i++)
            {
                _label.Text = $"{i + 1} of {files.Count}: {Path.GetFileName(files[i])}";
                try { Copied.Add(await Task.Run(() => CopyUnique(files[i], dest))); }
                catch (Exception ex) { Error = $"{Path.GetFileName(files[i])}: {ex.Message}"; break; }
                _bar.Value = i + 1;
            }
            if (staging != null && Error == null)
            {
                _label.Text = "Windows needs administrator permission to save here...";
                if (!await Task.Run(() => Deliver.Elevated(staging, target)))
                    Error = "Administrator permission wasn't given, so nothing was saved here.";
            }
            else if (staging != null) { try { Directory.Delete(staging, true); } catch { } }
            Close();
        };
    }

    public static bool Run(IWin32Window owner, IReadOnlyList<string> files, string target)
    {
        if (files.Count == 0) return false;
        using var p = new ImportProgress(files, target);
        p.ShowDialog(owner);
        if (p.Error != null)
            MessageBox.Show(owner, $"Imported {p.Copied.Count} of {files.Count}.\n\n{p.Error}\n\nIs the Fold unlocked and connected?",
                            "Import from Fold", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return p.Error == null;
    }

    public static string CopyUnique(string src, string dir)
    {
        string name = Path.GetFileNameWithoutExtension(src), ext = Path.GetExtension(src);
        string dst = Path.Combine(dir, name + ext);
        for (int n = 2; File.Exists(dst); n++) dst = Path.Combine(dir, $"{name} ({n}){ext}");
        File.Copy(src, dst);
        return dst;
    }
}

/// Getting files into the target folder. Folders that need admin (C:\, Program Files...) get the normal Windows UAC
/// prompt, like Explorer: files are staged in %TEMP% and an elevated copy of this exe (--mode place) moves them in.
static class Deliver
{
    public static bool CanWrite(string dir)
    {
        try { using (File.Create(Path.Combine(dir, ".foldimport-" + Guid.NewGuid().ToString("N")), 1, FileOptions.DeleteOnClose)) { } return true; }
        catch { return false; }
    }

    public static string NewStaging()
    {
        var d = Path.Combine(Path.GetTempPath(), "FoldImport", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    /// Moves everything in staging into target with admin rights. False if the user declined UAC or it failed.
    public static bool Elevated(string staging, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true, Verb = "runas",
            Arguments = $"--mode place --from \"{staging}\" --target \"{target.TrimEnd('\\')}\\.\"",
        };
        try
        {
            using var p = System.Diagnostics.Process.Start(psi)!;
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }   // UAC declined
        finally { try { Directory.Delete(staging, true); } catch { } }
    }

    /// --mode place (runs elevated): move staged files into target without overwriting.
    public static int Place(string from, string target)
    {
        try
        {
            foreach (var f in Directory.GetFiles(from))
            {
                string name = Path.GetFileNameWithoutExtension(f), ext = Path.GetExtension(f), dst = Path.Combine(target, name + ext);
                for (int n = 2; File.Exists(dst); n++) dst = Path.Combine(target, $"{name} ({n}){ext}");
                File.Move(f, dst);
            }
            return 0;
        }
        catch { return 1; }
    }
}
