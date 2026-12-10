// Item #15 "Send to Fold" (PC -> phone) and the PC end of the file-transfer engine (all "file." messages, so files
// shared to the PC with "Continue on PC" on the Fold land here too, in Downloads).
//   * Explorer: right-click -> "Send to Fold" (install-send-to-fold.ps1) runs `FoldLink.exe --send "<file>"` once per
//     selected file. A second instance forwards its paths over the named pipe below (current user only) to the running
//     FoldLink; the first instance (FoldLink wasn't running) queues its own. Paths arriving within ~700 ms are one job.
//   * Tray: "Send Files to Fold..." (file picker).
//   * Mac-like progress panel on the pointer's monitor with Cancel; toasts for the result.
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;

namespace FoldLink;

sealed class SendToFoldFeature : IFeature
{
    public const string PipeName = "CustomGalaxy.FoldLink.Send";
    const int MaxPathsPerJob = 2000;

    public IReadOnlyCollection<string> Types => TransferEngine.MessageTypes;

    FeatureHost _host = null!;
    TransferEngine _engine = null!;
    readonly List<string> _pending = new();
    readonly Queue<List<string>> _jobs = new();
    readonly System.Windows.Forms.Timer _batch = new() { Interval = 700 };
    readonly System.Windows.Forms.Timer _waitForLink = new() { Interval = 20_000 };
    readonly DateTime _started = DateTime.Now;
    readonly List<SavedFile> _received = new();
    CancellationTokenSource? _cts;
    Screen? _jobScreen;
    string? _phone;
    bool _busy;

    sealed class HostLink(FeatureHost h) : ITransferLink
    {
        public Task<bool> Send(JsonObject m) => h.Send(m);
        public Task<bool> SendBinary(byte[] data) => h.SendBinary(data);
    }

    public void Attach(FeatureHost host)
    {
        _host = host;
        _engine = new TransferEngine(new HostLink(host), KnownFolders.Downloads);
        _engine.Saved += f => host.Ui.BeginInvoke(() => OnSaved(f));
        _engine.IncomingFailed += (name, why) => host.Ui.BeginInvoke(() =>
        {
            SummariseReceived();   // a batch that ends early still reports what arrived
            MacToast.Notify(null, MacGlyph.Warning, "Not saved from Fold", $"{name}: {why}", tint: MacToast.Orange);
        });
        _batch.Tick += (_, _) => { _batch.Stop(); MakeJob(); };
        _waitForLink.Tick += (_, _) =>
        {
            _waitForLink.Stop();
            if (!_host.Connected && _jobs.Count > 0) { _jobs.Clear(); NotConnected(); }
        };
        new Thread(PipeServer) { IsBackground = true, Name = "SendToFold pipe" }.Start();

        // started by Explorer's "Send to Fold" while FoldLink wasn't running: queue our own files
        if (SendArgs(Environment.GetCommandLineArgs()) is { Count: > 0 } own) host.Ui.BeginInvoke(() => Add(own));
    }

    public void OnMessage(JsonObject m) => _engine.HandleMessage(m);
    public void OnBinary(byte[] data) => _engine.HandleBinary(data);
    public void OnConnected(string phone) { _phone = phone; _waitForLink.Stop(); Pump(); }
    public void OnDisconnected() => _engine.LinkLost();

    public IEnumerable<ToolStripItem>? MenuItems()
    {
        var pick = new ToolStripMenuItem("Send Files to Fold...");
        pick.Click += (_, _) => PickFiles();
        return new ToolStripItem[] { pick };
    }

    /// [panel] "Send Files to Fold..." in the control panel's actions.
    public PanelModule? Panel()
    {
        var m = new PanelModule();
        m.Actions.Add(new PanelAction
        {
            Order = 10, Glyph = PanelGlyph.Send, Title = "Send Files to Fold…", Click = PickFiles,
            Hint = () => _busy ? "sending…" : null,
            Tip = () => "Pick files to send to the Fold (also: Explorer > Send to > Fold)",
        });
        return m;
    }

    // ------------------------------------------------------------------ second instance -> pipe -> first instance

    /// The paths after "--send" (null if there is no --send).
    static List<string>? SendArgs(string[] args)
    {
        int i = Array.IndexOf(args, "--send");
        return i < 0 ? null : args.Skip(i + 1).Where(a => !a.StartsWith("--")).ToList();
    }

    /// Program.cs, second instance: forward `--send <paths>` to the running FoldLink. True if args had --send.
    public static bool Forward(string[] args)
    {
        var paths = SendArgs(args);
        if (paths == null) return false;
        var lines = paths.Select(p => { try { return Path.GetFullPath(p); } catch { return null; } }).OfType<string>().ToList();
        var deadline = DateTime.UtcNow.AddSeconds(15);   // the first instance may still be starting
        while (DateTime.UtcNow < deadline)
        {
            try { WritePaths(PipeName, lines); return true; }
            catch (Exception e) when (e is TimeoutException or IOException) { Thread.Sleep(200); }
            catch (Exception e) { Paths.Log("send: forward failed: " + e.Message); return true; }
        }
        Paths.Log("send: FoldLink did not answer on the pipe");
        MessageBox.Show("FoldLink is running but did not take the files. Quit FoldLink from its menu and try again.",
                        "Send to Fold", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return true;
    }

    /// Client half (also used by the self-test with its own pipe name). Throws TimeoutException/IOException.
    public static void WritePaths(string pipeName, IEnumerable<string> paths)
    {
        // CurrentUserOnly: also checks that the server end belongs to this user
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
        pipe.Connect(500);
        byte[] data = Encoding.UTF8.GetBytes(string.Join("\n", paths) + "\n");
        pipe.Write(data, 0, data.Length);
        pipe.Flush();
    }

    /// One pipe instance only this user can open (and never over the network).
    public static NamedPipeServerStream CreatePipe(string pipeName)
    {
        var security = new PipeSecurity();
        var me = WindowsIdentity.GetCurrent().User!;
        security.SetOwner(me);
        security.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, security);
    }

    /// Reads one client's paths (<= 1 MB, absolute paths only).
    public static List<string> ReadPaths(Stream s)
    {
        var buf = new MemoryStream();
        var chunk = new byte[8192];
        int n;
        while ((n = s.Read(chunk, 0, chunk.Length)) > 0 && buf.Length < (1 << 20)) buf.Write(chunk, 0, n);
        return Encoding.UTF8.GetString(buf.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => p.Length < 32_000 && Path.IsPathFullyQualified(p)).Take(MaxPathsPerJob).ToList();
    }

    void PipeServer()
    {
        while (true)
        {
            try
            {
                using var server = CreatePipe(PipeName);
                server.WaitForConnection();
                var paths = ReadPaths(server);
                if (paths.Count > 0) _host.Ui.BeginInvoke(() => Add(paths));
            }
            catch (Exception e) { Paths.Log("send: pipe: " + e.Message); Thread.Sleep(1000); }
        }
    }

    // ------------------------------------------------------------------ jobs (UI thread)

    void Add(IEnumerable<string> paths)
    {
        if (_pending.Count == 0) _jobScreen = Monitors.ForPointer();   // where the user right-clicked
        _pending.AddRange(paths);
        _batch.Stop(); _batch.Start();
    }

    void MakeJob()
    {
        var files = _pending.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).Take(MaxPathsPerJob).ToList();
        int folders = _pending.Count(Directory.Exists);
        _pending.Clear();
        if (folders > 0)
            MacToast.Notify(_jobScreen, MacGlyph.Warning, "Folders aren't sent", $"Send the files inside instead ({folders} skipped).", tint: MacToast.Orange);
        if (files.Count == 0) return;
        _jobs.Enqueue(files);
        Pump();
    }

    void PickFiles()
    {
        var screen = Monitors.ForPointer();
        // an invisible owner in the middle of the pointer's monitor: the dialog opens there, not on the primary
        var wa = screen.WorkingArea;
        using var owner = new Form
        {
            FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(wa.Left + wa.Width / 2, wa.Top + wa.Height / 2, 1, 1), Opacity = 0, TopMost = true,
        };
        owner.Show();
        using var dlg = new OpenFileDialog { Multiselect = true, Title = "Send to Fold", CheckFileExists = true };
        var answer = dlg.ShowDialog(owner);
        owner.Close();
        if (answer != DialogResult.OK) return;
        _jobScreen = screen;
        _jobs.Enqueue(dlg.FileNames.ToList());
        Pump();
    }

    void NotConnected() => MacToast.Notify(_jobScreen, MacGlyph.Phone, "Fold not connected", "Open the Companion app on the Fold and try again.", tint: MacToast.Orange);

    void Pump()
    {
        if (_busy || _jobs.Count == 0) return;
        if (!_host.Connected)
        {
            // just started (Explorer launched us): the Fold usually reconnects within seconds
            if (DateTime.Now - _started < TimeSpan.FromSeconds(30)) { if (!_waitForLink.Enabled) _waitForLink.Start(); }
            else { _jobs.Clear(); NotConnected(); }
            return;
        }
        _ = Run(_jobs.Dequeue());
    }

    async Task Run(List<string> files)
    {
        _busy = true;
        _host.NotifyPanel();   // [panel]
        var screen = _jobScreen ?? Monitors.ForPointer();
        string phone = _phone ?? "Fold";
        string title = files.Count == 1 ? $"Sending to {phone}" : $"Sending {files.Count} items to {phone}";
        long total = files.Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
        _cts = new CancellationTokenSource();
        var win = new TransferProgressWindow(screen, title);
        win.CancelClicked += () => _cts?.Cancel();
        win.SetProgress(null, Path.GetFileName(files[0]), 0, total);
        win.Popup();
        long before = 0; int sent = 0; SendOutcome? last = null;
        try
        {
          try
          {
            for (int i = 0; i < files.Count; i++)
            {
                string name = Path.GetFileName(files[i]);
                long baseBytes = before;
                long lastTick = 0;
                last = await _engine.SendFile(files[i], "send", i, files.Count, done =>
                {
                    long now = Environment.TickCount64;
                    if (now - lastTick < 100) return;     // ~10 updates a second
                    lastTick = now;
                    win.SetProgress(null, name, baseBytes + done, total);
                }, _cts.Token);
                if (!last.Ok) break;
                sent++;
                try { before += new FileInfo(files[i]).Length; } catch { }
                win.SetProgress(null, i + 1 < files.Count ? Path.GetFileName(files[i + 1]) : name, before, total);
            }
          }
          catch (Exception e) { last = new SendOutcome(false, false, e.Message); Paths.Log("send: " + e); }
        }
        finally
        {
            win.Close();
            _cts.Dispose(); _cts = null;
            _busy = false;
            _host.NotifyPanel();   // [panel]
        }
        if (last is { Ok: true })
            MacToast.Notify(screen, MacGlyph.Check, $"Sent to {phone}",
                files.Count == 1 ? Path.GetFileName(files[0]) : $"{files.Count} items, {FileNames.Size(total)}", tint: MacToast.Green);
        else if (last is { Cancelled: true })
            MacToast.Notify(screen, MacGlyph.Upload, "Sending cancelled", sent > 0 ? $"{sent} of {files.Count} items were sent." : "Nothing was sent.", tint: MacToast.Orange);
        else
            MacToast.Notify(screen, MacGlyph.Warning, "Couldn't send to Fold", last?.Why ?? "unknown error", tint: MacToast.Red);
        Paths.Log($"send: {sent}/{files.Count} sent{(last is { Ok: false } ? ": " + last.Why : "")}");
        Pump();
    }

    // ------------------------------------------------------------------ files arriving from the Fold (UI thread)

    void OnSaved(SavedFile f)
    {
        if (f.Index == 0) _received.Clear();                    // a new batch (a previous one may have ended early)
        _received.Add(f);
        if (f.Index + 1 < f.Count) return;                      // wait for the last of the batch
        SummariseReceived();
    }

    void SummariseReceived()
    {
        if (_received.Count == 0) return;
        var batch = _received.ToList(); _received.Clear();
        var last = batch[^1];
        string folder = Path.GetDirectoryName(last.Path)!;
        string title = batch.Count == 1 ? "Saved from Fold" : $"Saved {batch.Count} files from Fold";
        string line = batch.Count == 1 ? last.Name : $"In {Path.GetFileName(folder)}";
        MacToast.Notify(null, MacGlyph.Download, title, line, "Show in Folder", () => ShowInFolder(last.Path));
    }

    static void ShowInFolder(string path)
    {
        // explorer /select, never opens the file itself
        if (File.Exists(path)) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
    }
}
