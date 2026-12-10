// FoldCameraForm: Take Photo through FoldLink (Mac "Take Photo" from iPhone style). The Fold shows its own camera
// screen; this window shows the same live preview, with Take Photo and Flip. The photo arrives as the phone's original
// full-resolution JPEG (EXIF intact) and is written byte-for-byte into --target; then the window closes, like
// Continuity Camera. Closing this window ends the session on the Fold; closing the camera on the Fold closes this window.
// Opened by FoldImport --mode camera when FoldLink is running and the Fold is connected (else: CameraForm).
using System.Text.Json.Nodes;

namespace FoldImport;

sealed class FoldCameraForm : Form
{
    static readonly Color Bg = Color.FromArgb(28, 28, 30), Bar = Color.FromArgb(44, 44, 46), Accent = Color.FromArgb(10, 132, 255);
    readonly FoldLinkCamera _cam;
    readonly string _target;
    readonly PictureBox _view = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
    readonly Label _status = new() { Dock = DockStyle.Top, Height = 30, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.Gainsboro, BackColor = Bar };
    readonly Button _shoot = new() { Text = "Take Photo", Width = 130, Height = 34, Enabled = false };
    readonly Button _flip = new() { Text = "Flip", Width = 90, Height = 34, Enabled = false };
    readonly Button _cancel = new() { Text = "Cancel", Width = 90, Height = 34 };
    string _phone = "the Fold";
    string? _photoSize;                // " - 50 MP" from the phone's "photo":"WxH"
    bool _ready, _shooting, _saving, _closing;
    int _decoding;                     // 1 while a preview frame is being decoded/shown (newer frames are dropped)

    public FoldCameraForm(FoldLinkCamera cam, string target, JsonObject firstState)
    {
        _cam = cam; _target = target;
        Text = "Take Photo - Fold";
        ClientSize = new Size(720, 640); MinimumSize = new Size(420, 360);
        BackColor = Bg; ForeColor = Color.White; KeyPreview = true; TopMost = true;

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 54, ColumnCount = 4, Padding = new Padding(12, 10, 12, 10), BackColor = Bar };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foreach (var b in new[] { _flip, _cancel, _shoot }) b.FlatStyle = FlatStyle.System;
        var hint = new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.Gray, Text = "saves to " + ShortPath(target) };
        bottom.Controls.Add(_flip, 0, 0); bottom.Controls.Add(hint, 1, 0); bottom.Controls.Add(_cancel, 2, 0); bottom.Controls.Add(_shoot, 3, 0);
        Controls.Add(_view); Controls.Add(bottom); Controls.Add(_status);
        AcceptButton = _shoot; CancelButton = _cancel;

        _shoot.Click += (_, _) => Shoot();
        _flip.Click += (_, _) => { _cam.Send(new JsonObject { ["t"] = "flip" }); _flip.Enabled = false; _status.Text = "Switching camera..."; };
        _cancel.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Space && _shoot.Enabled) { Shoot(); e.Handled = true; } };
        FormClosing += (_, e) =>
        {
            if (_saving && e.CloseReason != CloseReason.WindowsShutDown) { e.Cancel = true; return; }   // finish writing the photo first
            _closing = true;
            // tell FoldLink (it also ends the session when the pipe just closes)
            try { _cam.SendAsync(new JsonObject { ["t"] = "close" }).Wait(300); } catch { }
        };
        FormClosed += (_, _) => { _cam.Dispose(); var old = _view.Image; _view.Image = null; old?.Dispose(); };

        _cam.Message += (m, bin) =>
        {
            if (m["t"]?.ToString() == "frame" && bin != null) { OnFrame(m, bin); return; }
            Post(() => OnMessage(m, bin));
        };
        _cam.Closed += () => Post(OnPipeClosed);
        Placement.Apply(this);
        Shown += (_, _) => { OnMessage(firstState, null); _cam.StartReading(); };
    }

    void Post(Action a) { if (_closing || IsDisposed) return; try { BeginInvoke(a); } catch { } }

    void OnMessage(JsonObject m, byte[]? bin)
    {
        switch (m["t"]?.ToString())
        {
            case "state": OnState(m); break;
            case "photo":
                if (bin != null && !_saving) _ = SaveAndClose(m["name"]?.ToString(), bin);   // from our button or the Fold's shutter (one at a time)
                break;
            case "shot":
                _shooting = false; _shoot.Enabled = _ready;
                _status.Text = m["why"]?.ToString() == "bad_photo" ? "The photo didn't arrive intact - try again."
                             : "The Fold couldn't take the photo" + (m["why"]?.ToString() is { Length: > 0 } w ? $" ({w})." : ".");
                break;
        }
    }

    void OnState(JsonObject m)
    {
        if (m["phone"]?.ToString() is { Length: > 0 } p) { _phone = p; Text = $"Take Photo - {p}"; }
        string state = m["state"]?.ToString() ?? "";
        if (Megapixels(m["photo"]?.ToString()) is { } mp) _photoSize = $"  -  {mp} MP";
        _ready = state == "ready";
        _shoot.Enabled = _ready && !_shooting && !_saving;
        _flip.Enabled = _ready && !_saving;
        if (!(state == "ready" && _saving))
            _status.Text = StatusText(state, m["why"]?.ToString(), _phone, m["facing"]?.ToString(), _photoSize);
        if (state == "closed" && !_saving) Close();
    }

    void OnPipeClosed()
    {
        if (_saving || IsDisposed) return;
        _ready = false; _shoot.Enabled = false; _flip.Enabled = false;
        if (!_status.Text.StartsWith("The Fold disconnected")) _status.Text = "FoldLink ended the session.";
    }

    // decoded on the reader thread; at most one frame in flight to the UI
    void OnFrame(JsonObject m, byte[] jpeg)
    {
        if (_closing || Interlocked.CompareExchange(ref _decoding, 1, 0) != 0) return;
        Bitmap? bmp = null;
        try
        {
            using var ms = new MemoryStream(jpeg);
            using var img = Image.FromStream(ms, false, false);
            if ((long)img.Width * img.Height > 64_000_000) throw new InvalidDataException("preview frame too large");
            bmp = new Bitmap(img);
            int rot = (int)(m["rot"]?.GetValue<double>() ?? 0);
            bool mirror = m["mirror"]?.GetValue<bool>() ?? false;
            bmp.RotateFlip(RotateFlip(rot, mirror));
        }
        catch { bmp?.Dispose(); Volatile.Write(ref _decoding, 0); return; }
        var shown = bmp;
        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed) { shown.Dispose(); }
                else { var old = _view.Image; _view.Image = shown; old?.Dispose(); }
                Volatile.Write(ref _decoding, 0);
            });
        }
        catch { shown.Dispose(); Volatile.Write(ref _decoding, 0); }
    }

    /// <summary>The window's status line for a camera.state from the phone. why is as sent by the Fold; needs_tap whys
    /// carry ",locked" when the Fold is locked (the notification tap then needs an unlock).</summary>
    public static string StatusText(string state, string? why, string phone, string? facing, string? photoSize)
    {
        var whys = (why ?? "").Split(',');
        bool locked = Array.IndexOf(whys, "locked") >= 0;
        return state switch
        {
            // the Fold started the camera screen (it wakes and shows over the lock screen by itself)
            "opening" when why == "look_at_fold" => "Look at your Fold",
            "opening" => $"Opening the camera on {phone}...",
            "ready" => $"Live from {phone}  -  {(facing == "front" ? "front" : "rear")} camera{photoSize}",
            "needs_tap" when whys[0] == "in_call" => locked ? "On a call - unlock your Fold and tap the notification"
                                                            : "On a call - tap the notification on your Fold",
            "needs_tap" => locked ? "Unlock your Fold and tap the notification" : "Tap the notification on your Fold",
            "paused" => "Paused - open the camera on your Fold",
            "denied" when why == "locked" => "Unlock your Fold to allow camera access",
            "denied" => "Allow camera access on the Fold",
            "error" => "The Fold's camera had a problem" + (why is { Length: > 0 } w ? $" ({w})" : "") + ". Close and try again.",
            "offline" => "The Fold disconnected.",
            "closed" when why == "locked_idle" => "The camera closed on the locked Fold after a minute without a photo.",
            "closed" => "The camera was closed on the Fold.",
            _ => state,
        };
    }

    /// "8160x6120" -> "50"; null if not WxH.
    public static string? Megapixels(string? wxh)
    {
        var p = wxh?.Split('x', 'X');
        if (p is not { Length: 2 } || !long.TryParse(p[0], out long w) || !long.TryParse(p[1], out long h) || w <= 0 || h <= 0) return null;
        double mp = w * h / 1e6;
        return mp >= 10 ? Math.Round(mp).ToString("0") : mp.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// rot = clockwise degrees to display upright; mirror = flip horizontally after rotating.
    public static RotateFlipType RotateFlip(int rot, bool mirror) => (((rot % 360) + 360) % 360, mirror) switch
    {
        (90, false) => RotateFlipType.Rotate90FlipNone,
        (180, false) => RotateFlipType.Rotate180FlipNone,
        (270, false) => RotateFlipType.Rotate270FlipNone,
        (0, true) => RotateFlipType.RotateNoneFlipX,
        (90, true) => RotateFlipType.Rotate90FlipX,
        (180, true) => RotateFlipType.Rotate180FlipX,
        (270, true) => RotateFlipType.Rotate270FlipX,
        _ => RotateFlipType.RotateNoneFlipNone,
    };

    void Shoot()
    {
        if (!_ready || _shooting || _saving) return;
        _shooting = true; _shoot.Enabled = false;
        _status.Text = "Taking the photo on the Fold...";
        _cam.Send(new JsonObject { ["t"] = "shoot" });
    }

    async Task SaveAndClose(string? name, byte[] jpeg)
    {
        if (_saving) return;
        _saving = true; _shooting = false; _shoot.Enabled = false; _flip.Enabled = false;
        _status.Text = "Saving the photo...";
        string? error = null; bool declined = false;
        try
        {
            var (_, ok) = await Task.Run(() => SavePhoto(_target, name, jpeg));
            declined = !ok;
        }
        catch (Exception ex) { error = ex.Message; }
        _saving = false;
        if (error != null)
        {
            MessageBox.Show(this, $"Couldn't save the photo:\n{error}", "Take Photo", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _shoot.Enabled = _flip.Enabled = _ready; _status.Text = "Photo not saved.";
            return;
        }
        if (declined)
        {
            MessageBox.Show(this, "Administrator permission wasn't given, so the photo wasn't saved here.", "Take Photo", MessageBoxButtons.OK, MessageBoxIcon.Information);
            _shoot.Enabled = _flip.Enabled = _ready; _status.Text = "Photo not saved.";
            return;
        }
        Close();
    }

    /// Writes the phone's JPEG unchanged into target (a unique name; staging + UAC for protected folders).
    /// Returns the path written (the staged path for protected folders) and false if UAC was declined.
    public static (string path, bool ok) SavePhoto(string target, string? phoneName, byte[] jpeg)
    {
        string? staging = Deliver.CanWrite(target) ? null : Deliver.NewStaging();
        try
        {
            string dir = staging ?? target, file = SafeName(phoneName);
            string stem = Path.GetFileNameWithoutExtension(file), ext = Path.GetExtension(file);
            string path = Path.Combine(dir, file);
            for (int n = 2; ; n++)
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) fs.Write(jpeg);
                    break;
                }
                catch (IOException) when (File.Exists(path) && n < 10000) { path = Path.Combine(dir, $"{stem} ({n}){ext}"); }   // taken: next name
            }
            if (staging != null) { bool ok = Deliver.Elevated(staging, target); staging = null; return (path, ok); }   // Elevated deletes staging
            return (path, true);
        }
        finally { if (staging != null) try { Directory.Delete(staging, true); } catch { } }
    }

    static readonly string[] Reserved = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                                         "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];

    /// The phone's file name if it is a plain *.jpg/*.jpeg name of [A-Za-z0-9 _.()-] (not a reserved device name),
    /// else IMG_<time>.jpg.
    public static string SafeName(string? n)
    {
        n = Path.GetFileName((n ?? "").Replace('\\', '/')).Trim();
        string ext = Path.GetExtension(n).ToLowerInvariant(), stem = Path.GetFileNameWithoutExtension(n);
        bool ok = n.Length is > 4 and <= 120 && (ext == ".jpg" || ext == ".jpeg") && stem.Length > 0 && !n.StartsWith('.') && !stem.EndsWith('.')
                  && n.All(ch => ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or ' ' or '_' or '.' or '(' or ')' or '-')
                  && !Reserved.Contains(stem.Split('.')[0].Trim(), StringComparer.OrdinalIgnoreCase);
        return ok ? n : $"IMG_{DateTime.Now:yyyyMMdd_HHmmss}.jpg";
    }

    static string ShortPath(string p) => p.Length <= 60 ? p : "..." + p[^57..];
}
