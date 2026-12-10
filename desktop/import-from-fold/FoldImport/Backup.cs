// Backup: copy every photo and video on the Fold into a PC folder (default Pictures\Fold), keeping the phone's folder
// layout (DCIM\Camera, DCIM\Screenshots, ...). Only new files are copied and nothing is ever deleted on either side.
// Runs hidden from a scheduled task (install.ps1 -Backup). Uses the Link to Windows files folder, so no phone app.
namespace FoldImport;

static class Backup
{
    static readonly string LogFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CustomGalaxy", "fold-backup.log");

    public static int Run(string? dest)
    {
        dest ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Fold");
        var phone = Phone.Find(null);
        if (phone == null) { Log("no paired phone"); return 2; }
        Directory.CreateDirectory(dest);
        int copied = 0, failed = 0, have = 0;
        foreach (var f in phone.ScanMedia())
        {
            var rel = Path.GetRelativePath(phone.Storage, f.FullName);
            var to = Path.Combine(dest, rel);
            // already backed up (same size) -> skip without touching the phone file
            var existing = new FileInfo(to);
            if (existing.Exists && existing.Length == f.Length) { have++; continue; }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                var tmp = to + ".partial";
                File.Copy(f.FullName, tmp, true);       // downloads the online-only file
                File.Move(tmp, to, true);
                File.SetLastWriteTime(to, f.LastWriteTime);
                copied++;
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 382)
            {
                // the phone link isn't connected right now: stop quietly, the next run picks up from here
                Log($"phone not connected; copied {copied} before stopping");
                return 3;
            }
            catch (Exception ex) { failed++; if (failed <= 5) Log($"failed {rel}: {ex.Message}"); }
        }
        if (copied > 0 || failed > 0) Log($"copied {copied}, failed {failed}, already had {have} -> {dest}");
        return failed > 0 ? 1 : 0;
    }

    static void Log(string msg)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
            File.AppendAllText(LogFile, $"{DateTime.Now:s} {msg}{Environment.NewLine}");
        }
        catch { }
    }
}
