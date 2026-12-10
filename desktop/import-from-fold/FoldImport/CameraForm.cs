// CameraForm: live view of the paired Galaxy's camera on the PC (Windows "Use as a connected camera", exposed as
// "<phone> (Windows Virtual Camera)"), with Take Photo. The photo is saved straight into --target.
// Opened by FoldImport --mode camera.
using System.Drawing.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace FoldImport;

sealed class CameraForm : Form
{
    readonly string _target;
    readonly string? _match;
    readonly PictureBox _view = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
    readonly Label _status = new() { Dock = DockStyle.Top, Height = 28, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, BackColor = Color.FromArgb(30, 30, 30) };
    readonly Button _shoot = new() { Text = "Take Photo", Width = 140, Height = 40, Enabled = false };
    readonly Button _cancel = new() { Text = "Cancel", Width = 100, Height = 40 };
    MediaCapture? _capture;
    MediaFrameReader? _reader;
    Bitmap? _last;                       // latest frame, unrotated
    readonly object _lock = new();
    readonly int _rotation = 0;          // rotation removed by request; kept 0
    bool _closing;
    readonly bool _selfTest;

    public CameraForm(string target, string? match, bool selfTest = false)
    {
        _target = target; _match = match; _selfTest = selfTest;
        Text = "Fold Camera";
        ClientSize = new Size(720, 640);
        TopMost = true;
        BackColor = Color.FromArgb(30, 30, 30);
        KeyPreview = true;

        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8), BackColor = Color.FromArgb(30, 30, 30) };
        foreach (var b in new[] { _shoot, _cancel }) { b.FlatStyle = FlatStyle.System; bar.Controls.Add(b); }
        Controls.Add(_view); Controls.Add(bar); Controls.Add(_status);
        AcceptButton = _shoot; CancelButton = _cancel;

        _shoot.Click += (_, _) => TakePhoto();
        _cancel.Click += (_, _) => Close();
        Shown += async (_, _) => await StartAsync();
        FormClosing += async (_, _) => await StopAsync();
        Placement.Apply(this);
    }

    async Task StartAsync()
    {
        try
        {
            _status.Text = "Connecting to the Fold's camera... (unlock the phone if it asks)";
            var cams = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            var cam = cams.FirstOrDefault(d => _match != null && d.Name.Contains(_match, StringComparison.OrdinalIgnoreCase))
                   ?? cams.FirstOrDefault(d => d.Name.Contains("Windows Virtual Camera", StringComparison.OrdinalIgnoreCase));
            if (cam == null)
            {
                Fail("The Fold camera isn't available.\n\nTurn on Settings > Bluetooth & devices > Mobile devices > " +
                     "your phone > \"Use as a connected camera\", then try again.");
                return;
            }
            Text = $"Fold Camera - {cam.Name}";
            _capture = new MediaCapture();
            await _capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                VideoDeviceId = cam.Id,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                SharingMode = MediaCaptureSharingMode.ExclusiveControl,
            });
            var src = _capture.FrameSources.Values
                .Where(s => s.Info.SourceKind == MediaFrameSourceKind.Color)
                .OrderByDescending(s => s.Info.MediaStreamType == Windows.Media.Capture.MediaStreamType.VideoRecord)
                .First();
            // highest resolution the phone offers over the link
            var best = src.SupportedFormats.OrderByDescending(f => (long)f.VideoFormat.Width * f.VideoFormat.Height)
                                           .ThenByDescending(f => f.FrameRate.Denominator == 0 ? 0 : f.FrameRate.Numerator / f.FrameRate.Denominator)
                                           .FirstOrDefault();
            if (best != null) { try { await src.SetFormatAsync(best); } catch { /* keep the default format */ } }
            _reader = await _capture.CreateFrameReaderAsync(src, MediaEncodingSubtypes.Bgra8);
            _reader.FrameArrived += OnFrame;
            var st = await _reader.StartAsync();
            if (st != MediaFrameReaderStartStatus.Success) { Fail($"Camera didn't start ({st})."); return; }
            _status.Text = "Waiting for the Fold's picture... (unlock the phone; tap the notification if it asks)";
            if (_selfTest) _ = Task.Delay(40000).ContinueWith(_ => { if (!_shoot.Enabled) { Console.Error.WriteLine("no live frame in 40 s"); Environment.Exit(3); } });
        }
        catch (Exception ex) { Fail($"Couldn't open the Fold camera:\n{ex.Message}"); }
    }

    void OnFrame(MediaFrameReader r, MediaFrameArrivedEventArgs e)
    {
        using var f = r.TryAcquireLatestFrame();
        var sb = f?.VideoMediaFrame?.SoftwareBitmap;
        if (sb == null) return;
        using var bgra = SoftwareBitmap.Convert(sb, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var bytes = new byte[w * h * 4];
        bgra.CopyToBuffer(bytes.AsBuffer());
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        for (int y = 0; y < h; y++)
            System.Runtime.InteropServices.Marshal.Copy(bytes, y * w * 4, data.Scan0 + y * data.Stride, w * 4);
        bmp.UnlockBits(data);
        // the virtual camera sends black frames until the phone's stream is up: only a frame with picture content
        // makes the camera "live" (sparse sample of the BGRA bytes)
        long sum = 0; int cnt = 0;
        for (int k = 0; k < bytes.Length; k += 4 * 997) { sum += bytes[k] + bytes[k + 1] + bytes[k + 2]; cnt += 3; }
        bool content = cnt > 0 && sum / cnt > 6;
        lock (_lock) { _last?.Dispose(); _last = bmp; }
        if (_closing) return;
        try
        {
            BeginInvoke(() =>
            {
                ShowFrame();
                if (content && !_shoot.Enabled)
                {
                    _shoot.Enabled = true;
                    _status.Text = $"Live from the Fold  -  saves to {_target}";
                    if (_selfTest) TakePhoto();
                }
            });
        }
        catch { }
    }

    Bitmap? Rotated()
    {
        lock (_lock)
        {
            if (_last == null) return null;
            var b = (Bitmap)_last.Clone();
            b.RotateFlip(_rotation switch { 90 => RotateFlipType.Rotate90FlipNone, 180 => RotateFlipType.Rotate180FlipNone, 270 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone });
            return b;
        }
    }

    void ShowFrame()
    {
        var b = Rotated();
        if (b == null) return;
        var old = _view.Image; _view.Image = b; old?.Dispose();
    }

    // The phone streams portrait video inside a landscape frame: trim black side/top bars (columns/rows that are
    // all near-black) so the saved photo is just the picture.
    static Bitmap TrimBars(Bitmap src)
    {
        int w = src.Width, h = src.Height;
        var d = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        var px = new byte[d.Stride * h];
        System.Runtime.InteropServices.Marshal.Copy(d.Scan0, px, 0, px.Length);
        src.UnlockBits(d);
        bool ColDark(int x) { for (int y = 0; y < h; y += 4) { int o = y * d.Stride + x * 4; if (px[o] + px[o + 1] + px[o + 2] > 36) return false; } return true; }
        bool RowDark(int y) { for (int x = 0; x < w; x += 4) { int o = y * d.Stride + x * 4; if (px[o] + px[o + 1] + px[o + 2] > 36) return false; } return true; }
        int l = 0, r = w - 1, t = 0, b = h - 1;
        while (l < r && ColDark(l)) l++;
        while (r > l && ColDark(r)) r--;
        while (t < b && RowDark(t)) t++;
        while (b > t && RowDark(b)) b--;
        int cw = r - l + 1, ch = b - t + 1;
        if (cw < w / 4 || ch < h / 4 || (cw == w && ch == h)) return (Bitmap)src.Clone();   // nothing to trim, or a dark scene
        return src.Clone(new Rectangle(l, t, cw, ch), src.PixelFormat);
    }

    void TakePhoto()
    {
        using var raw = Rotated();
        if (raw == null) return;
        using var b = TrimBars(raw);
        if (b == null) return;
        try
        {
            string? staging = Deliver.CanWrite(_target) ? null : Deliver.NewStaging();
            string dir = staging ?? _target;
            string name = $"Fold_{DateTime.Now:yyyyMMdd_HHmmss}", path = Path.Combine(dir, name + ".jpg");
            for (int n = 2; File.Exists(path); n++) path = Path.Combine(dir, $"{name} ({n}).jpg");
            var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
            b.Save(path, jpeg, ep);
            if (staging != null && !Deliver.Elevated(staging, _target))
            {
                MessageBox.Show(this, "Administrator permission wasn't given, so the photo wasn't saved here.", "Fold Camera", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Couldn't save the photo:\n{ex.Message}", "Fold Camera", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    void Fail(string msg)
    {
        _status.Text = "Camera unavailable";
        if (_selfTest) { Console.Error.WriteLine(msg); Environment.Exit(2); }
        MessageBox.Show(this, msg, "Fold Camera", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        Close();
    }

    async Task StopAsync()
    {
        _closing = true;
        try { if (_reader != null) { _reader.FrameArrived -= OnFrame; await _reader.StopAsync(); _reader.Dispose(); } } catch { }
        try { _capture?.Dispose(); } catch { }
        _reader = null; _capture = null;
    }
}
