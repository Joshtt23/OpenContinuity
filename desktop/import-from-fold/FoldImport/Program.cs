// FoldImport: "Import from Fold" for the PC (Mac "Import from iPhone" style), on top of Windows' own phone link.
//   --mode camera  Take Photo: through FoldLink when it runs and the Fold is connected (FoldCameraForm), else the live
//                  view of Windows' connected camera (CameraForm); the photo is saved into --target
//   --mode photos  photo library: every photo/video on the Fold in one grid, newest first
//   --mode files   file browser locked to the Fold's storage
//   --mode menu    the three choices (what the right-click entry runs)
//   --mode place   internal, elevated: move staged files into a protected folder (see Deliver)
// Registered on the right-click menu by install.ps1.
namespace FoldImport;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        string? mode = Arg("--mode") ?? "menu";
        string? target = Arg("--target");
        bool selfTest = args.Contains("--selftest");
        if (target != null)
        {
            target = target.Trim().TrimEnd('"');              // "C:\" arrives as C:" from a context menu
            if (target.Length == 2 && target[1] == ':') target += "\\";
            try { target = Path.GetFullPath(target); } catch { }   // "C:\Pictures\." -> "C:\Pictures"
        }
        if (mode == "place") return Deliver.Place(Arg("--from") ?? "", target ?? "");
        if (mode == "backup") return Backup.Run(target);   // --target optional: defaults to Pictures\Fold
        ApplicationConfiguration.Initialize();                 // PerMonitorV2 (FoldImport.csproj)
        Placement.CaptureAnchor();                               // the right-click point: every window opens on its monitor
        if (Arg("--foldlink-instance") is { } inst) FoldLinkCamera.InstanceSuffix = "." + inst;   // test harness
        if (target == null || !Directory.Exists(target))
        {
            using var owner = Placement.MessageOwner();
            MessageBox.Show(owner, $"Folder not found:\n{target}", "Import from Fold", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
        if (mode == "menu")
        {
            mode = Chooser.Ask();
            if (mode == null) return 0;
        }
        if (mode == "camera")
        {
            // --camera / --selftest / --no-foldlink: straight to Windows' connected camera (the existing self-test)
            if (Arg("--camera") == null && !selfTest && !args.Contains("--no-foldlink") && TakePhotoWithFoldLink(target)) return 0;
            Application.Run(new CameraForm(target, Arg("--camera"), selfTest));
            return 0;
        }

        var phone = Phone.Find(Arg("--phone"));
        if (phone == null)
        {
            using var owner = Placement.MessageOwner();
            MessageBox.Show(owner, "No paired phone found.\n\nPair the Fold in Settings > Bluetooth & devices > Mobile devices (Link to Windows) " +
                            "and allow file access on the phone, then try again.", "Import from Fold", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
        Form f = mode == "files" ? new FilesForm(phone, target) : new GalleryForm(phone, target, selfTest);
        Application.Run(f);
        return 0;
    }

    /// Take Photo through FoldLink. False (nothing shown) if FoldLink isn't running or the Fold isn't connected.
    static bool TakePhotoWithFoldLink(string target)
    {
        var cam = FoldLinkCamera.TryConnect();
        if (cam == null) return false;
        var first = Task.Run(() => cam.OpenAsync("back")).GetAwaiter().GetResult();
        if (first == null || first["state"]?.ToString() is "offline" or "closed")
        {
            cam.Dispose();
            return false;
        }
        Application.Run(new FoldCameraForm(cam, target, first));
        return true;
    }
}

/// The small window the right-click entry opens: Take Photo / Choose Photos / Browse Files, next to the mouse.
/// (A window, not a popup menu: a popup closes at once when WacOS Finder keeps the foreground.)
static class Chooser
{
    public static string? Ask()
    {
        string? pick = null;
        using var f = new Form
        {
            Text = "Import from Fold", FormBorderStyle = FormBorderStyle.FixedToolWindow, TopMost = true,
            ClientSize = new Size(230, 136), KeyPreview = true, ShowInTaskbar = true,
        };
        int y = 10;
        foreach (var (text, m) in new[] { ("Take Photo", "camera"), ("Choose Photos...", "photos"), ("Browse Files...", "files") })
        {
            var b = new Button { Text = text, Location = new Point(10, y), Size = new Size(210, 34), FlatStyle = FlatStyle.System };
            b.Click += (_, _) => { pick = m; f.Close(); };
            f.Controls.Add(b); y += 40;
        }
        f.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) f.Close(); };
        Placement.Apply(f, nearAnchor: true);                    // next to the click, inside that monitor, scaled for its DPI
        f.Shown += (_, _) => f.Activate();
        f.ShowDialog();
        return pick;
    }
}
