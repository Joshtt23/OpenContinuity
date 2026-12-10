// Camera: the Fold's camera on the PC (docs/protocol/foldlink.md, "camera.").
//   * Take Photo (FoldImport): FoldImport connects to the per-user pipe CustomGalaxy.FoldLink.Camera.<SID>, FoldLink opens
//     a "photo" session on the phone and relays preview frames (JPEG, latest only) and the full-resolution photo
//     (original bytes) to it.
//   * Webcam: our media source DLL (running inside the Windows Frame Server) connects to CustomGalaxy.FoldLink.VCam.<user SID>,
//     FoldLink opens a "webcam" session and sends it NV12 frames (decoded and converted on a worker thread).
//   * The "Fold Camera" virtual camera itself (VirtualCamera.cs) exists while FoldLink runs and the tray checkbox
//     "Use Fold as Webcam" is on, if the media source DLL is installed.
// One session with the phone at a time. Take Photo wins over the webcam; the webcam resumes when the photo window closes.
// Session state lives on the UI thread (LinkServer delivers messages and binaries in order there).
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace FoldLink;

sealed class CameraFeature : IFeature
{
    // test harness (tests/foldlink-camera) hooks: other pipe names, no virtual camera
    public static string InstanceSuffix = "";
    public static bool AllowVirtualCamera = true;

    public static string PhotoPipeName => $"CustomGalaxy.FoldLink.Camera.{SecurePipe.CurrentUserSid}{InstanceSuffix}";
    /// Per user: the media source (in the Frame Server) learns the SID from the virtual camera's registry entry
    /// (VirtualCamera.SidEntryName) and only trusts a pipe whose server process runs as that user.
    public static string WebcamPipeName => $"CustomGalaxy.FoldLink.VCam.{SecurePipe.CurrentUserSid}{InstanceSuffix}";
    public static readonly Color Slate = Color.FromArgb(38, 42, 50);
    const int WebcamGraceMs = 3000;

    public IReadOnlyCollection<string> Types { get; } = new[] { "camera.state", "camera.frame", "camera.photo", "camera.shot" };

    sealed class Session
    {
        public required string Sid, Mode; public PhotoClient? Photo;
        public bool ShotPending;     // camera.shoot sent, no camera.photo/camera.shot yet: only then is a photo accepted
    }
    sealed record Pending(string? Sid, string Kind, JsonObject Header);
    /// A camera.photo arriving in `parts` binary frames. Buf == null: discard the parts (bad header or other session).
    /// Discard: swallow the parts silently (a photo nobody asked for).
    sealed class PhotoParts { public required string? Sid; public required string Name; public byte[]? Buf; public required int Parts; public int Got, Len; public bool Bad, Discard; }
    public const long MaxPhotoBytes = 256L << 20;
    const int MaxPhotoParts = 64;

    FeatureHost _host = null!;
    readonly CancellationTokenSource _stop = new();
    readonly CameraSettings _settings = CameraSettings.Load();
    Session? _session;               // the phone session (UI thread, like everything below)
    Pending? _pending;               // camera.frame header waiting for its binary
    PhotoParts? _photoIn;            // camera.photo being received: every binary goes here until all parts are in
    PhotoClient? _photo;             // the FoldImport window
    WebcamClient? _webcam;           // the media source
    bool _webcamStoppedOnPhone;      // stopped on the Fold: don't reopen until the media source reconnects
    System.Windows.Forms.Timer? _grace;
    ToolStripMenuItem? _menu;
    bool _vcamInstalled;
    bool _webcamPipeOk;              // we own the webcam pipe's name (first instance created); no camera without it

    public void Attach(FeatureHost host)
    {
        _host = host;
        _ = Task.Run(() => SecurePipe.Listen(PhotoPipeName, SecurePipe.UserOnlySddl, ServePhotoClient, _stop.Token));
        _vcamInstalled = AllowVirtualCamera && VirtualCamera.Installed;
        // the virtual camera is created only once we own the webcam pipe (OnWebcamPipe)
        _ = Task.Run(() => SecurePipe.Listen(WebcamPipeName, SecurePipe.WebcamSddl, ServeWebcamClient, _stop.Token,
                                             ok => Ui(() => OnWebcamPipe(ok))));
        if (AllowVirtualCamera) Paths.Log(_vcamInstalled ? "camera: virtual camera installed" : "camera: virtual camera not installed");
    }

    public IEnumerable<ToolStripItem>? MenuItems()
    {
        _menu = new ToolStripMenuItem { CheckOnClick = true, Checked = _vcamInstalled && _settings.Webcam };
        _menu.CheckedChanged += (_, _) =>
        {
            _settings.Webcam = _menu.Checked; _settings.Save();
            UpdateVirtualCamera();
        };
        UpdateMenu();
        return new ToolStripItem[] { _menu };
    }

    // ---- [panel] "Fold Webcam" tile (the same switch as the menu checkbox) and "Take Photo..." (FoldImport) ----

    bool _foldImport;   // FoldImport installed (checked when the panel opens, not at every repaint)
    static string FoldImportExe => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                                "Programs", "CustomGalaxy", "FoldImport", "FoldImport.exe");

    public PanelModule? Panel()
    {
        var m = new PanelModule { Opened = () => _foldImport = File.Exists(FoldImportExe) };
        m.Toggles.Add(new PanelToggle
        {
            Order = 10, Glyph = PanelGlyph.Video, Title = "Fold Webcam",
            Status = () => !_vcamInstalled ? "Not installed" : !_webcamPipeOk ? "Unavailable"
                         : !_settings.Webcam ? "Off" : _webcam != null ? "In use" : "On",
            On = () => _vcamInstalled && _webcamPipeOk && _settings.Webcam,
            Enabled = () => _vcamInstalled && _webcamPipeOk,
            Click = () => SetWebcam(!_settings.Webcam),
            Tip = () => !_vcamInstalled ? "Use Fold as Webcam: the Fold Camera driver is not installed (install-virtual-camera.ps1)"
                      : "Use Fold as Webcam: apps see the Fold as the \"Fold Camera\" webcam",
        });
        m.Actions.Add(new PanelAction
        {
            Order = 30, Glyph = PanelGlyph.Camera, Title = "Take Photo…", Click = TakePhoto,
            Hint = () => _foldImport ? null : "not installed",
            Enabled = () => _foldImport,
            Tip = () => "Choose a folder, then take a photo with the Fold's camera into it (FoldImport)",
        });
        return m;
    }

    void SetWebcam(bool on)
    {
        if (_menu != null) { _menu.Checked = on; return; }   // CheckedChanged saves and applies
        _settings.Webcam = on; _settings.Save();
        UpdateVirtualCamera();
    }

    /// Pick a folder, then FoldImport --mode camera --target <folder> (it uses FoldLink when the Fold is connected).
    void TakePhoto()
    {
        var screen = Monitors.ForPointer();
        var wa = screen.WorkingArea;
        using var owner = new Form   // invisible owner on the pointer's monitor, so the dialog opens there
        {
            FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(wa.Left + wa.Width / 2, wa.Top + wa.Height / 2, 1, 1), Opacity = 0, TopMost = true,
        };
        owner.Show();
        using var dlg = new FolderBrowserDialog
        {
            Description = "Take Photo: save the photo into", UseDescriptionForTitle = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dlg.ShowDialog(owner) != DialogResult.OK || !Directory.Exists(dlg.SelectedPath)) return;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(FoldImportExe) { UseShellExecute = false };
            psi.ArgumentList.Add("--mode"); psi.ArgumentList.Add("camera");
            psi.ArgumentList.Add("--target"); psi.ArgumentList.Add(dlg.SelectedPath);
            System.Diagnostics.Process.Start(psi)?.Dispose();
        }
        catch (Exception e) { Paths.Log("camera: FoldImport did not start: " + e.Message); }
    }

    /// The webcam pipe became available (we own its name) or was lost (a squatter, or an error).
    void OnWebcamPipe(bool ok)
    {
        if (ok == _webcamPipeOk) return;
        _webcamPipeOk = ok;
        if (!ok) Paths.Log("camera: webcam pipe unavailable" + (_vcamInstalled ? "; virtual camera removed until it is back" : ""));
        UpdateVirtualCamera();
        UpdateMenu();
        _host.NotifyPanel();   // [panel]
    }

    void UpdateVirtualCamera()
    {
        if (!_vcamInstalled) return;
        if (_webcamPipeOk && _settings.Webcam) VirtualCamera.Enable(SecurePipe.CurrentUserSid); else VirtualCamera.Disable();
    }

    void UpdateMenu()
    {
        if (_menu == null) return;
        _menu.Text = !_vcamInstalled ? "Use Fold as Webcam (not installed)" : !_webcamPipeOk ? "Use Fold as Webcam (unavailable)" : "Use Fold as Webcam";
        _menu.Enabled = _vcamInstalled && _webcamPipeOk;
    }

    public void OnExit()
    {
        _stop.Cancel();
        if (_session != null) _ = _host.Send(new JsonObject { ["t"] = "camera.close", ["sid"] = _session.Sid });
        _webcam?.Pump.Stop();
        if (_vcamInstalled) VirtualCamera.Exit();
    }

    void Ui(Action a) { try { _host.Ui.BeginInvoke(a); } catch (Exception e) { Paths.Log("camera: " + e.Message); } }

    // ---- sessions ----------------------------------------------------------------------------------------------

    void StartSession(string mode, string facing, PhotoClient? photo, int w = 0, int h = 0)
    {
        string sid = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        _session = new Session { Sid = sid, Mode = mode, Photo = photo };
        _pending = null; _photoIn = null;
        var open = new JsonObject { ["t"] = "camera.open", ["sid"] = sid, ["mode"] = mode, ["facing"] = facing };
        if (mode == "webcam") { open["w"] = w; open["h"] = h; }
        _ = _host.Send(open);
        Paths.Log($"camera: open {mode} {facing} sid {sid}");
        photo?.Send(new JsonObject { ["t"] = "state", ["state"] = "opening", ["facing"] = facing, ["phone"] = _host.Link.PhoneName });
    }

    void EndSession(bool tellPhone)
    {
        var s = _session;
        if (s == null) return;
        _session = null; _pending = null; _photoIn = null;
        if (tellPhone) _ = _host.Send(new JsonObject { ["t"] = "camera.close", ["sid"] = s.Sid });
        Paths.Log($"camera: close {s.Mode} sid {s.Sid}");
        if (s.Mode == "webcam") _webcam?.Pump.PostPlaceholder();
    }

    void MaybeResumeWebcam()
    {
        if (_webcam != null && _session == null && _host.Connected && !_webcamStoppedOnPhone)
            StartSession("webcam", _settings.WebcamFacing, null, _webcam.Width, _webcam.Height);
    }

    // ---- phone -> PC -------------------------------------------------------------------------------------------

    public void OnMessage(JsonObject m)
    {
        string t = Str(m["t"]) ?? "";
        string? sid = Str(m["sid"]);
        if (t == "camera.frame")
        {
            // a frame header mid-photo must not take a photo part (the phone pauses preview while sending a photo)
            _pending = _photoIn == null ? new Pending(sid, t, m) : null;
            return;
        }
        if (t == "camera.photo") { StartPhoto(sid, m); return; }
        // the phone aborted a photo it was sending (camera.shot, or any camera.state for that sid): discard what came,
        // and stop claiming binaries for it. A camera.shot is forwarded below as usual; after a state the window is told
        // bad_photo so it can shoot again.
        if (_photoIn is { } partial && partial.Sid == sid && t is "camera.shot" or "camera.state")
        {
            _photoIn = null;
            Paths.Log($"camera: photo {Clean(partial.Name)} aborted by {t} after {partial.Got} of {partial.Parts} parts");
            if (t == "camera.state") FinishPhoto(partial, incomplete: true);
        }
        var s = _session;
        if (s == null || sid != s.Sid) return;                       // unknown or ended session
        if (t == "camera.shot")
        {
            s.ShotPending = false;
            s.Photo?.Send(new JsonObject { ["t"] = "shot", ["ok"] = false, ["why"] = Str(m["why"]) });
            Paths.Log($"camera: shot failed: {Clean(Str(m["why"]))}");
            return;
        }
        if (t != "camera.state") return;
        string state = Str(m["state"]) ?? "";
        string? facing = Str(m["facing"]);
        Paths.Log($"camera: state {Clean(state)}{(facing != null ? " " + Clean(facing) : "")}{(Str(m["why"]) is { } w ? " (" + Clean(w) + ")" : "")}");
        if (s.Photo != null)
        {
            var fwd = new JsonObject { ["t"] = "state", ["state"] = state };
            if (facing != null) fwd["facing"] = facing;
            if (Str(m["why"]) is { } why) fwd["why"] = why;
            if (Str(m["photo"]) is { } size) fwd["photo"] = size;      // "WxH" of the full-resolution photo
            s.Photo.Send(fwd);
        }
        else if (facing is "back" or "front" && facing != _settings.WebcamFacing) { _settings.WebcamFacing = facing; _settings.Save(); }

        if (state == "closed")
        {
            EndSession(tellPhone: false);
            if (s.Photo != null)
            {
                s.Photo.Writer.CloseAfterFlush();
                if (_photo == s.Photo) _photo = null;
                MaybeResumeWebcam();
            }
            else _webcamStoppedOnPhone = true;
        }
        else if (s.Mode == "webcam" && state is "denied" or "error") _webcam?.Pump.PostPlaceholder();
    }

    void StartPhoto(string? sid, JsonObject m)
    {
        _pending = null;
        if (_photoIn != null) FinishPhoto(_photoIn, incomplete: true);
        long bytes = Long(m["bytes"]) ?? -1, parts = m["parts"] == null ? 1 : Long(m["parts"]) ?? -1;
        var s = _session;
        if (s == null || sid != s.Sid) { Paths.Log("camera: photo for another session; ignored"); return; }
        string name = Str(m["name"]) ?? "";
        if (parts < 1 || parts > MaxPhotoParts)
        {
            // can't tell how many binaries follow: none are claimed (without a pending header they are ignored)
            Paths.Log($"camera: photo header with {parts} parts; dropped");
            if (s.ShotPending) BadPhoto();
            return;
        }
        // a photo is welcome while the PC's Take Photo window that opened this session is attached: from its button
        // (ShotPending) or from the phone's own shutter (Mac Continuity Camera behaviour). No window: nobody asked.
        if (!s.ShotPending && !(s.Mode == "photo" && s.Photo != null))
        {
            Paths.Log($"camera: unsolicited photo {Clean(name)}; dropped");
            _photoIn = new PhotoParts { Sid = sid, Name = name, Parts = (int)parts, Discard = true };
            return;
        }
        bool ok = bytes >= 1 && bytes <= MaxPhotoBytes;
        if (!ok) Paths.Log($"camera: photo header announces {bytes} bytes; dropped");
        _photoIn = new PhotoParts { Sid = sid, Name = name, Parts = (int)parts, Buf = ok ? GC.AllocateUninitializedArray<byte>((int)bytes) : null, Bad = !ok };
    }

    /// One part: copied once into the preallocated buffer (no quadratic growth).
    void AddPhotoPart(PhotoParts a, byte[] data)
    {
        a.Got++;
        if (a.Buf != null && !a.Bad)
        {
            if (data.Length > a.Buf.Length - a.Len) a.Bad = true;
            else { Buffer.BlockCopy(data, 0, a.Buf, a.Len, data.Length); a.Len += data.Length; }
        }
        if (a.Got == a.Parts) { _photoIn = null; FinishPhoto(a, incomplete: false); }
    }

    void FinishPhoto(PhotoParts a, bool incomplete)
    {
        var s = _session;
        if (s == null || a.Sid != s.Sid || a.Discard) return;
        s.ShotPending = false;
        if (incomplete || a.Bad || a.Buf == null || a.Len != a.Buf.Length)
        {
            Paths.Log($"camera: photo {Clean(a.Name)} bad ({a.Len} of {a.Buf?.Length} bytes, {a.Got} of {a.Parts} parts); dropped");
            BadPhoto();
            return;
        }
        if (s.Photo == null) return;
        if (!s.Photo.Writer.SendPhoto(PipeFrames.Json(new JsonObject { ["t"] = "photo", ["name"] = a.Name }), PipeFrames.BinaryHeader(a.Len), a.Buf))
        {
            Paths.Log($"camera: photo {Clean(a.Name)} dropped: the window is still receiving the previous one");
            return;
        }
        Paths.Log($"camera: photo {Clean(a.Name)} {a.Len} bytes in {a.Parts} part(s)");
    }

    void BadPhoto() => _session?.Photo?.Send(new JsonObject { ["t"] = "shot", ["ok"] = false, ["why"] = "bad_photo" });

    public void OnBinary(byte[] data)
    {
        if (_photoIn is { } photo) { AddPhotoPart(photo, data); return; }
        var p = _pending; _pending = null;
        var s = _session;
        if (p == null || s == null || p.Sid != s.Sid) return;
        if (Long(p.Header["bytes"]) is long declared && declared != data.Length)
        {
            Paths.Log($"camera: {p.Kind} announced {declared} bytes, got {data.Length}; dropped");
            return;
        }
        if (p.Kind == "camera.frame")
        {
            int rot = (int)(((Long(p.Header["rot"]) ?? 0) % 360 + 360) % 360);
            bool mirror = Bool(p.Header["mirror"]);
            if (s.Photo != null)
            {
                var hdr = new JsonObject { ["t"] = "frame", ["rot"] = rot, ["mirror"] = mirror, ["w"] = Long(p.Header["w"]) ?? 0, ["h"] = Long(p.Header["h"]) ?? 0 };
                s.Photo.Writer.SendLatest(PipeFrames.Json(hdr), PipeFrames.BinaryHeader(data.Length), data);
            }
            else if (s.Mode == "webcam") _webcam?.Pump.PostJpeg(data, rot, mirror);
        }
    }

    public void OnConnected(string phone) => MaybeResumeWebcam();

    public void OnDisconnected()
    {
        var s = _session;
        _session = null; _pending = null; _photoIn = null;
        if (s?.Photo is { } p)
        {
            p.Send(new JsonObject { ["t"] = "state", ["state"] = "offline" });
            p.Writer.CloseAfterFlush();
            if (_photo == p) _photo = null;
        }
        _webcam?.Pump.PostPlaceholder();
    }

    // ---- Take Photo pipe (FoldImport) --------------------------------------------------------------------------

    async Task ServePhotoClient(System.IO.Pipes.NamedPipeServerStream stream)
    {
        var c = new PhotoClient(stream);
        try
        {
            while (true)
            {
                var f = await PipeFrames.Read(stream, _stop.Token, maxBinary: 1 << 20);   // FoldImport never needs to send binaries
                if (f == null) break;
                if (f.Value.kind != 'J') continue;
                if (JsonNode.Parse(f.Value.payload) is JsonObject m) Ui(() => OnPhotoClientMessage(c, m));
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        catch (Exception e) { Paths.Log("camera: photo client: " + e.Message); }
        finally { Ui(() => OnPhotoClientGone(c)); }
    }

    void OnPhotoClientMessage(PhotoClient c, JsonObject m)
    {
        switch (Str(m["t"]))
        {
            case "open":
                if (!_host.Connected)
                {
                    c.Send(new JsonObject { ["t"] = "state", ["state"] = "offline" });
                    c.Writer.CloseAfterFlush();
                    return;
                }
                if (_photo != null && _photo != c)
                {
                    _photo.Send(new JsonObject { ["t"] = "state", ["state"] = "closed", ["why"] = "replaced" });
                    _photo.Writer.CloseAfterFlush();
                }
                _photo = c;
                EndSession(tellPhone: true);                          // a webcam session, or the replaced window's
                StartSession("photo", Str(m["facing"]) == "front" ? "front" : "back", c);
                break;
            case "shoot":
                if (_session is { } s && s.Photo == c && !s.ShotPending)
                {
                    s.ShotPending = true;
                    _ = _host.Send(new JsonObject { ["t"] = "camera.shoot", ["sid"] = s.Sid });
                }
                break;
            case "flip":
                if (_session is { } f && f.Photo == c) _ = _host.Send(new JsonObject { ["t"] = "camera.flip", ["sid"] = f.Sid });
                break;
            case "close":
                c.Writer.CloseAfterFlush();
                OnPhotoClientGone(c);
                break;
        }
    }

    void OnPhotoClientGone(PhotoClient c)
    {
        if (_photo == c) _photo = null;
        if (_session is { } s && s.Photo == c) { EndSession(tellPhone: true); MaybeResumeWebcam(); }
    }

    // ---- webcam pipe (media source) ----------------------------------------------------------------------------

    async Task ServeWebcamClient(System.IO.Pipes.NamedPipeServerStream stream)
    {
        var hello = new byte[16];
        using var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        helloTimeout.CancelAfter(5000);
        try { if (!await PipeFrames.ReadAll(stream, hello, helloTimeout.Token)) return; }
        catch (OperationCanceledException) { Paths.Log("camera: webcam client sent no hello"); return; }
        uint version = BitConverter.ToUInt32(hello, 4), w = BitConverter.ToUInt32(hello, 8), h = BitConverter.ToUInt32(hello, 12);
        if (Encoding.ASCII.GetString(hello, 0, 4) != "FLVC" || version != 1 || w < 64 || h < 64 || w > 4096 || h > 4096 || w % 2 != 0 || h % 2 != 0)
        {
            Paths.Log($"camera: bad webcam hello (v{version} {w}x{h})");
            return;
        }
        var c = new WebcamClient(stream, (int)w, (int)h);
        Ui(() => OnWebcamConnected(c));
        try
        {
            var buf = new byte[256];
            while (await stream.ReadAsync(buf, _stop.Token) > 0) { }   // the client sends nothing more; EOF = gone
        }
        catch (Exception) { }
        finally
        {
            c.Pump.Stop();
            Ui(() => OnWebcamGone(c));
        }
    }

    void OnWebcamConnected(WebcamClient c)
    {
        _webcam?.Pump.Stop();
        _webcam = c;
        _webcamStoppedOnPhone = false;
        _grace?.Stop();
        Paths.Log($"camera: webcam source connected {c.Width}x{c.Height}");
        _host.NotifyPanel();   // [panel]
        c.Pump.PostPlaceholder();
        MaybeResumeWebcam();                                          // a running webcam session just continues
    }

    void OnWebcamGone(WebcamClient c)
    {
        if (_webcam != c) return;
        _webcam = null;
        Paths.Log("camera: webcam source disconnected");
        _host.NotifyPanel();   // [panel]
        if (_grace == null) { _grace = new System.Windows.Forms.Timer { Interval = WebcamGraceMs }; _grace.Tick += GraceTick; }
        _grace.Stop();
        _grace.Start();
    }

    void GraceTick(object? sender, EventArgs e)
    {
        _grace!.Stop();
        if (_webcam == null && _session?.Mode == "webcam") EndSession(tellPhone: true);
    }

    // ---- helpers -----------------------------------------------------------------------------------------------

    /// Phone-supplied text for the log: no control characters, at most 80 characters.
    static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(Math.Min(s.Length, 80));
        foreach (char ch in s) { if (sb.Length >= 80) { sb.Append('…'); break; } sb.Append(char.IsControl(ch) ? '?' : ch); }
        return sb.ToString();
    }

    static string? Str(JsonNode? n) { try { return n?.GetValue<string>(); } catch { return n?.ToString(); } }
    static long? Long(JsonNode? n)
    {
        try { return n == null ? null : n.GetValue<long>(); }
        catch { try { return (long)n!.GetValue<double>(); } catch { return null; } }
    }
    static bool Bool(JsonNode? n) { try { return n?.GetValue<bool>() ?? false; } catch { return false; } }
}

/// A connected FoldImport window.
sealed class PhotoClient
{
    public readonly FramedWriter Writer;
    public PhotoClient(Stream s) { Writer = new FramedWriter(s); }
    public void Send(JsonObject m) => Writer.Send(PipeFrames.Json(m));
}

/// A connected media source: the size it asked for and its frame pump.
sealed class WebcamClient
{
    public readonly int Width, Height;
    public readonly WebcamPump Pump;
    public WebcamClient(Stream s, int w, int h) { Width = w; Height = h; Pump = new WebcamPump(s, w, h); }
}

/// One worker thread per media source: takes the newest JPEG (older ones are dropped), converts it to NV12 and writes
/// one FLVF frame. Never runs on the UI thread.
sealed class WebcamPump
{
    public const uint FormatNv12 = 1, FlagPlaceholder = 1;
    readonly Stream _s;
    readonly int _w, _h;
    readonly object _lock = new();
    readonly AutoResetEvent _ev = new(false);
    (byte[] jpeg, int rot, bool mirror)? _next;
    bool _placeholder, _decodeErrorLogged;
    volatile bool _stopped;                                        // set by Stop() from other threads
    byte[]? _slate;

    public WebcamPump(Stream s, int w, int h)
    {
        _s = s; _w = w; _h = h;
        new Thread(Loop) { IsBackground = true, Name = "FoldLink webcam", Priority = ThreadPriority.AboveNormal }.Start();
    }

    public void PostJpeg(byte[] jpeg, int rot, bool mirror) { lock (_lock) { _next = (jpeg, rot, mirror); _placeholder = false; } _ev.Set(); }
    public void PostPlaceholder() { lock (_lock) { _next = null; _placeholder = true; } _ev.Set(); }
    public void Stop() { _stopped = true; _ev.Set(); }

    void Loop()
    {
        var header = new byte[32];
        try
        {
            while (true)
            {
                _ev.WaitOne();
                if (_stopped) break;
                (byte[] jpeg, int rot, bool mirror)? next; bool placeholder;
                lock (_lock) { next = _next; placeholder = _placeholder; _next = null; _placeholder = false; }
                byte[] payload; uint flags = 0;
                if (next is { } n)
                {
                    try { payload = Nv12.FromJpeg(n.jpeg, n.rot, n.mirror, _w, _h); }
                    catch (Exception e)
                    {
                        if (!_decodeErrorLogged) { Paths.Log("camera: webcam frame not decodable: " + e.Message); _decodeErrorLogged = true; }
                        continue;
                    }
                }
                else if (placeholder) { payload = _slate ??= Nv12.Solid(_w, _h, CameraFeature.Slate); flags = FlagPlaceholder; }
                else continue;
                WriteHeader(header, _w, _h, payload.Length, flags);
                _s.Write(header);
                _s.Write(payload);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        catch (Exception e) { Paths.Log("camera: webcam pump: " + e.Message); }
        finally { try { _s.Dispose(); } catch { } }
    }

    public static void WriteHeader(byte[] h, int w, int hgt, int payload, uint flags)
    {
        Array.Clear(h);
        "FLVF"u8.CopyTo(h);
        BitConverter.TryWriteBytes(h.AsSpan(4), (uint)w);
        BitConverter.TryWriteBytes(h.AsSpan(8), (uint)hgt);
        BitConverter.TryWriteBytes(h.AsSpan(12), FormatNv12);
        BitConverter.TryWriteBytes(h.AsSpan(16), (uint)payload);
        // 20..27 reserved (u64 0)
        BitConverter.TryWriteBytes(h.AsSpan(28), flags);
    }
}

/// camera.json in FoldLink's data folder.
sealed class CameraSettings
{
    public bool Webcam { get; set; } = true;
    public string WebcamFacing { get; set; } = "back";

    public static CameraSettings Load()
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<CameraSettings>(File.ReadAllText(Paths.File("camera.json"))) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try { File.WriteAllText(Paths.File("camera.json"), System.Text.Json.JsonSerializer.Serialize(this)); }
        catch (Exception e) { Paths.Log("camera: settings not saved: " + e.Message); }
    }
}
