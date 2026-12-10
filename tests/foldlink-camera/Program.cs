// Headless self-test of the camera feature (no phone, no adb, never the live FoldLink):
//   * FoldLink's LinkServer + CameraFeature run in-process as a *test instance*: temp data dir, loopback on a free port,
//     pipe names with a ".test-<random>" suffix, no virtual camera. The real port 47821, the real pipes and the
//     FoldLink mutex are never touched.
//   * A fake phone pairs over the real TLS WebSocket (one-time token, pinned certificate) and plays the phone side of
//     the camera.* protocol.
//   * FoldImport's real pipe client (FoldLinkCamera) and save path (FoldCameraForm.SavePhoto) take a photo.
//   * A fake webcam media source speaks the FLVC/FLVF pipe protocol and checks the NV12 pixels.
//   * Placement (multi-monitor) with the owner's 4-monitor layout.
// Usage: FoldLinkCameraTest.exe                 run everything, exit code 0 = pass
//        FoldLinkCameraTest.exe --placement-live  also open invisible windows on every real monitor and check them
//        FoldLinkCameraTest.exe --interactive     start the test instance + fake phone and open FoldImport's Take
//                                                 Photo window against it (on-screen check, no phone needed)
using System.Collections.Concurrent;
using System.Drawing.Imaging;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using FL = FoldLink;
using FI = FoldImport;

static class Program
{
    static int _fail, _pass;

    static void Check(bool ok, string what)
    {
        if (ok) { _pass++; Console.WriteLine($"  ok   {what}"); }
        else { _fail++; Console.WriteLine($"  FAIL {what}"); }
    }

    static void Section(string name) => Console.WriteLine($"\n== {name}");

    [STAThread]
    static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        try
        {
            PlacementTests();
            if (args.Contains("--placement-live")) PlacementLive();
            ConverterTests();
            using var inst = TestInstance.Start();
            if (args.Contains("--interactive")) return Interactive(inst);
            LinkTests(inst);
        }
        catch (Exception e) { _fail++; Console.WriteLine("  FAIL exception: " + e); }
        Console.WriteLine($"\n{_pass} passed, {_fail} failed");
        return _fail == 0 ? 0 : 1;
    }

    // ---- Placement ---------------------------------------------------------------------------------------------

    static void PlacementTests()
    {
        Section("Placement (3440x1440 primary, 1920x1080 above, two 1440x2560 portrait)");
        var screens = new List<(Rectangle bounds, Rectangle work)>
        {
            (new Rectangle(0, 0, 3440, 1440), new Rectangle(0, 0, 3440, 1392)),          // taskbar 48 px
            (new Rectangle(714, -1080, 1920, 1080), new Rectangle(714, -1080, 1920, 1080)),
            (new Rectangle(-1440, -1111, 1440, 2560), new Rectangle(-1440, -1111, 1440, 2560)),
            (new Rectangle(3440, -1109, 1440, 2560), new Rectangle(3440, -1109, 1440, 2560)),
        };
        var size = new Size(720, 640);
        Rectangle At(Point p) => FI.Placement.CenterOn(FI.Placement.WorkAreaFor(screens, p), size);
        Check(At(new Point(100, 100)) == new Rectangle(1360, 376, 720, 640), "primary: centred in the working area");
        Check(At(new Point(1000, -500)) == new Rectangle(1314, -860, 720, 640), "top monitor (negative y): centred");
        Check(At(new Point(-700, 0)) == new Rectangle(-1080, -151, 720, 640), "left portrait (negative x and y): centred");
        Check(At(new Point(3500, 1000)) == new Rectangle(3800, -149, 720, 640), "right portrait: centred");
        Check(At(new Point(-1, -1111)) == new Rectangle(-1080, -151, 720, 640), "left portrait top-right pixel");
        Check(FI.Placement.WorkAreaFor(screens, new Point(0, -1100)) == screens[2].work, "point in a gap -> nearest monitor");
        Check(FI.Placement.CenterOn(screens[1].work, new Size(4000, 3000)) == new Rectangle(714, -1080, 1920, 1080), "too big -> shrunk to the monitor");
        Check(FI.Placement.NearPoint(screens[3].work, new Size(250, 180), new Point(4870, 1440), 20) == new Rectangle(4630, 1271, 250, 180), "chooser near the bottom-right corner stays on its monitor");
        Check(FI.Placement.NearPoint(screens[2].work, new Size(250, 180), new Point(-1435, -1105), 20) == new Rectangle(-1440, -1111, 250, 180), "chooser near the top-left corner (negative) stays on its monitor");
        Check(FI.Placement.Scale(size, 144) == new Size(1080, 960) && FI.Placement.Scale(size, 120) == new Size(900, 800), "DPI scaling of design units");
    }

    /// Opens an invisible window (Opacity 0, no taskbar button) on each real monitor and checks where it lands.
    static void PlacementLive()
    {
        Section("Placement on this PC's real monitors (invisible windows)");
        foreach (var s in Screen.AllScreens)
        {
            var c = new Point(s.Bounds.X + s.Bounds.Width / 2, s.Bounds.Y + s.Bounds.Height / 2);
            FI.Placement.Anchor = c;
            int dpi = FI.Placement.DpiAt(c);
            using var f = new Form { ClientSize = new Size(720, 640), Opacity = 0, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.Sizable };
            var probe = new Button { Bounds = new Rectangle(10, 10, 100, 30) };
            f.Controls.Add(probe);
            FI.Placement.Apply(f);
            f.Show(); Application.DoEvents();
            var b = f.Bounds; var wa = s.WorkingArea;
            bool inside = wa.Contains(b) || (b.Width >= wa.Width || b.Height >= wa.Height);
            int cx = b.X + b.Width / 2 - (wa.X + wa.Width / 2), cy = b.Y + b.Height / 2 - (wa.Y + wa.Height / 2);
            Console.WriteLine($"     {s.DeviceName} {s.Bounds} dpi {dpi}: window {b}, client {f.ClientSize}, DeviceDpi {f.DeviceDpi}, button {probe.Size}");
            Check(inside && Math.Abs(cx) <= 2 && Math.Abs(cy) <= 2, $"{s.DeviceName}: centred on its working area");
            Check(f.DeviceDpi == dpi, $"{s.DeviceName}: window DPI {f.DeviceDpi} = monitor DPI {dpi}");
            var want = FI.Placement.Scale(new Size(720, 640), dpi);
            Check(Math.Abs(f.ClientSize.Width - Math.Min(want.Width, wa.Width)) <= 24 && Math.Abs(probe.Width - 100 * dpi / 96) <= 2, $"{s.DeviceName}: scaled for {dpi} DPI");
            f.Close();
        }
    }

    // ---- NV12 conversion (pure) --------------------------------------------------------------------------------

    static readonly Color Red = Color.FromArgb(220, 30, 30), Blue = Color.FromArgb(30, 60, 220), Green = Color.FromArgb(40, 200, 70);

    /// The picture as it must look upright on the PC: red left half, blue right half.
    static Bitmap Upright(int w, int h)
    {
        var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(b);
        using var r = new SolidBrush(Red); using var bl = new SolidBrush(Blue);
        g.FillRectangle(r, 0, 0, w / 2, h); g.FillRectangle(bl, w / 2, 0, w - w / 2, h);
        return b;
    }

    /// What a phone would send so that "rotate rot clockwise, then mirror" gives the upright picture back.
    static byte[] AsSent(Bitmap upright, int rot, bool mirror)
    {
        using var b = (Bitmap)upright.Clone();
        if (mirror) b.RotateFlip(RotateFlipType.RotateNoneFlipX);
        b.RotateFlip(((360 - rot) % 360) switch { 90 => RotateFlipType.Rotate90FlipNone, 180 => RotateFlipType.Rotate180FlipNone, 270 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone });
        return Jpeg(b, 92);
    }

    static byte[] Jpeg(Bitmap b, long quality)
    {
        var enc = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        using var ms = new MemoryStream();
        b.Save(ms, enc, ep);
        return ms.ToArray();
    }

    static (int y, int u, int v) Sample(byte[] nv12, int w, int h, int x, int y) =>
        (nv12[y * w + x], nv12[w * h + (y / 2) * w + (x & ~1)], nv12[w * h + (y / 2) * w + (x & ~1) + 1]);

    static bool Near((int y, int u, int v) got, Color c, int tol = 4)
    {
        var (y, u, v) = FL.Nv12.Yuv(c.R, c.G, c.B);
        return Math.Abs(got.y - y) <= tol && Math.Abs(got.u - u) <= tol && Math.Abs(got.v - v) <= tol;
    }

    static string Fmt((int y, int u, int v) s) => $"Y{s.y} U{s.u} V{s.v}";

    /// Checks an NV12 frame of the upright red|blue picture filling the frame.
    static void CheckPattern(byte[] nv12, int w, int h, string what)
    {
        var left = Sample(nv12, w, h, w / 4, h / 2); var right = Sample(nv12, w, h, 3 * w / 4, h / 2);
        Check(Near(left, Red) && Near(right, Blue), $"{what}: left red {Fmt(left)}, right blue {Fmt(right)}");
    }

    static void ConverterTests()
    {
        Section("JPEG -> rotate/mirror -> letterbox -> NV12 (BT.709 limited)");
        Check(FL.Nv12.Yuv(0, 0, 0) == (16, 128, 128) && FL.Nv12.Yuv(255, 255, 255) == (235, 128, 128), "black = 16/128/128, white = 235/128/128");
        var (ry, ru, rv) = FL.Nv12.Yuv(255, 0, 0);
        Check(Math.Abs(ry - 63) <= 1 && Math.Abs(ru - 102) <= 1 && Math.Abs(rv - 240) <= 1, $"pure red = Y{ry} U{ru} V{rv} (BT.709: 63/102/240)");

        using (var solid = new Bitmap(320, 180))
        {
            using (var g = Graphics.FromImage(solid)) g.Clear(Green);
            var nv = FL.Nv12.FromJpeg(Jpeg(solid, 95), 0, false, 640, 360);
            Check(nv.Length == 640 * 360 * 3 / 2, "NV12 size = w*h*3/2");
            var s = Sample(nv, 640, 360, 320, 180);
            Check(Near(s, Green) && Near(Sample(nv, 640, 360, 1, 1), Green) && Near(Sample(nv, 640, 360, 638, 358), Green), $"solid green fills the frame edge to edge ({Fmt(s)})");
        }
        using var up = Upright(320, 180);
        foreach (int rot in new[] { 0, 90, 180, 270 })
            foreach (bool mirror in new[] { false, true })
                CheckPattern(FL.Nv12.FromJpeg(AsSent(up, rot, mirror), rot, mirror, 640, 360), 640, 360, $"rot {rot} mirror {mirror}");
        using (var four3 = new Bitmap(240, 180))
        {
            using (var g = Graphics.FromImage(four3)) g.Clear(Green);
            var nv = FL.Nv12.FromJpeg(Jpeg(four3, 95), 0, false, 640, 360);
            var bar = Sample(nv, 640, 360, 20, 180); var mid = Sample(nv, 640, 360, 320, 180);
            Check(bar.y == 16 && bar.u == 128 && bar.v == 128 && Near(mid, Green) && Near(Sample(nv, 640, 360, 90, 180), Green) && Sample(nv, 640, 360, 600, 180).y == 16,
                  $"4:3 into 16:9 letterboxed: bar {Fmt(bar)}, picture {Fmt(mid)}");
        }
        using (var big = Upright(1920, 1080))
        {
            var jpeg = AsSent(big, 90, true);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 10; i++) FL.Nv12.FromJpeg(jpeg, 90, true, 1920, 1080);
            Console.WriteLine($"     1080p JPEG -> NV12 (rot 90, mirror): {sw.ElapsedMilliseconds / 10} ms/frame");
        }
    }

    // ---- link + pipes ------------------------------------------------------------------------------------------

    static void LinkTests(TestInstance inst)
    {
        Section($"Test instance: port {FL.LinkServer.Port} on loopback, pipes *{FL.CameraFeature.InstanceSuffix}, data {FL.Paths.Dir}");
        Check(FL.LinkServer.Port != 47821 && FL.CameraFeature.PhotoPipeName.EndsWith(inst.Suffix) && FL.CameraFeature.WebcamPipeName == $"CustomGalaxy.FoldLink.VCam.{FL.SecurePipe.CurrentUserSid}{inst.Suffix}",
              "never the real port or pipe names");

        Section("Pipes: security");
        using (var p = FI.FoldLinkCamera.TryConnect(2000))
        {
            Check(p != null, "FoldImport connects and verifies the pipe server runs as the current user");
        }
        CheckPipeAcl(FL.CameraFeature.PhotoPipeName, webcam: false);
        CheckPipeAcl(FL.CameraFeature.WebcamPipeName, webcam: true);
        try { using var squat = FL.SecurePipe.Create(FL.CameraFeature.PhotoPipeName, FL.SecurePipe.UserOnlySddl, first: true); Check(false, "a second 'first instance' of the Take Photo pipe is refused"); }
        catch (System.ComponentModel.Win32Exception) { Check(true, "a second 'first instance' of the Take Photo pipe is refused (FILE_FLAG_FIRST_PIPE_INSTANCE)"); }

        // webcam pipe squatted: FoldLink reports it unavailable (no virtual camera), and available once it can own the name
        {
            string name = FL.CameraFeature.WebcamPipeName + ".squat";
            var squat = FL.SecurePipe.Create(name, FL.SecurePipe.WebcamSddl, first: true);
            var states = new BlockingCollection<bool>();
            using var cts = new CancellationTokenSource();
            _ = Task.Run(() => FL.SecurePipe.Listen(name, FL.SecurePipe.WebcamSddl, _ => Task.CompletedTask, cts.Token, ok => states.Add(ok)));
            Check(states.TryTake(out bool s1, 3000) && !s1, "squatted webcam pipe -> unavailable (virtual camera not created)");
            squat.Dispose();
            Check(states.TryTake(out bool s2, 8000) && s2, "name free again -> available (virtual camera may be created)");
            for (int i = 0; i < 20; i++)
            {
                using var quick = new NamedPipeClientStream(".", name, PipeDirection.InOut);
                try { quick.Connect(1000); } catch { }
            }
            Thread.Sleep(300);
            bool stillOk = !states.TryTake(out _, 500);
            using (var after = new NamedPipeClientStream(".", name, PipeDirection.InOut))
            {
                bool connected = false;
                try { after.Connect(2000); connected = true; } catch { }
                Check(stillOk && connected, "20 clients connecting and closing at once: the pipe stays available and keeps accepting");
            }
            cts.Cancel();
        }

        Section("Take Photo with the phone offline");
        using (var cam = FI.FoldLinkCamera.TryConnect(2000)!)
        {
            var first = Task.Run(() => cam.OpenAsync("back")).Result;
            Check(first?["state"]?.ToString() == "offline", $"FoldLink answers offline ({first?.ToJsonString()}) -> FoldImport falls back to CameraForm");
        }

        Section("Fake phone pairs over TLS");
        using var phone = FakePhone.Connect(inst);
        Check(phone.Welcome?["key"] != null, "paired with the one-time token, got a device key");
        Wait(() => inst.Link.PhoneName != null, 3000);
        Check(inst.Link.PhoneName == "Fake Fold", "FoldLink shows the phone as connected");

        PhotoSessionTests(inst, phone);
        WebcamTests(inst, phone);

        Section("Phone disconnect during Take Photo");
        using (var cam = FI.FoldLinkCamera.TryConnect(2000)!)
        {
            var got = new BlockingCollection<JsonObject>();
            cam.Message += (m, _) => { if (m["t"]?.ToString() == "state") got.Add(m); };
            bool closed = false; cam.Closed += () => closed = true;
            var first = Task.Run(() => cam.OpenAsync("back")).Result;
            cam.StartReading();
            WaitState(got, "ready", 3000);
            phone.Drop();
            var off = WaitState(got, "offline", 3000);
            Check(off != null, "FoldImport gets state offline");
            Wait(() => closed, 3000);
            Check(closed, "and the pipe closes");
        }
    }

    static void CheckPipeAcl(string name, bool webcam)
    {
        try
        {
            using var c = new NamedPipeClientStream(".", name, PipeDirection.InOut);
            c.Connect(2000);
            var acl = c.GetAccessControl();
            string sddl = acl.GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            string me = FL.SecurePipe.CurrentUserSid;
            if (webcam)
            {
                var owner = acl.GetOwner(typeof(System.Security.Principal.SecurityIdentifier))?.Value;
                Check(owner == me, $"webcam pipe owner is the current user ({(owner == me ? "<me>" : owner)})");
            }
            bool ok = webcam
                ? sddl.Contains(";;;SY)") && sddl.Contains("(A;;0x12019b;;;LS)") && sddl.Contains(me) && !sddl.Contains(";;;WD)") && !sddl.Contains(";;;AN)")
                : sddl.Contains(me) && sddl.Split("(A;").Length == 2;
            Check(ok && sddl.StartsWith("D:P"), $"{(webcam ? "webcam" : "Take Photo")} pipe DACL {sddl.Replace(me, "<me>")}");
        }
        catch (Exception e) { Check(false, $"{name} ACL: {e.Message}"); }
    }

    static void PhotoSessionTests(TestInstance inst, FakePhone phone)
    {
        Section("Take Photo session (FoldImport's pipe client)");
        var cam = FI.FoldLinkCamera.TryConnect(2000)!;
        var msgs = new BlockingCollection<(JsonObject m, byte[]? bin)>();
        cam.Message += (m, b) => msgs.Add((m, b));
        bool closed = false; cam.Closed += () => closed = true;
        var first = Task.Run(() => cam.OpenAsync("back")).Result;
        Check(first?["state"]?.ToString() == "opening" && first?["phone"]?.ToString() == "Fake Fold", $"first answer: {first?.ToJsonString()}");
        var open = phone.Expect("camera.open", 3000);
        Check(open?["mode"]?.ToString() == "photo" && open?["facing"]?.ToString() == "back" && open?["sid"]?.ToString()?.Length > 0, $"phone gets {open?.ToJsonString()}");
        cam.StartReading();
        var ready = Next(msgs, x => x.m["t"]?.ToString() == "state" && x.m["state"]?.ToString() == "ready", 3000);
        Check(ready != null && ready.Value.m["facing"]?.ToString() == "back", "state ready (back)");
        Check(ready?.m["photo"]?.ToString() == FakePhone.PhotoSize && FI.FoldCameraForm.Megapixels(FakePhone.PhotoSize) == "50" && FI.FoldCameraForm.Megapixels("1600x1200") == "1.9",
              "photo size forwarded (status shows \"50 MP\")");
        var frames = new List<(JsonObject m, byte[]? bin)>();
        for (int i = 0; i < 3; i++) if (Next(msgs, x => x.m["t"]?.ToString() == "frame", 3000) is { } f) frames.Add(f);
        Check(frames.Count == 3 && frames.All(f => f.m["rot"]?.GetValue<int>() == 90 && f.m["mirror"]?.GetValue<bool>() == false && f.bin != null && phone.SentFrames.ContainsKey(Sha(f.bin))),
              "3 preview frames relayed byte-for-byte with rot 90, mirror false");

        cam.Send(new JsonObject { ["t"] = "flip" });
        Check(phone.Expect("camera.flip", 3000)?["sid"]?.ToString() == open?["sid"]?.ToString(), "Flip reaches the phone");
        var front = Next(msgs, x => x.m["t"]?.ToString() == "state" && x.m["facing"]?.ToString() == "front", 3000);
        Check(front != null, "state ready (front)");
        var ff = Next(msgs, x => x.m["t"]?.ToString() == "frame" && x.m["mirror"]?.GetValue<bool>() == true, 3000);
        Check(ff != null && ff.Value.m["rot"]?.GetValue<int>() == 270, "front frames: rot 270, mirror true");

        cam.Send(new JsonObject { ["t"] = "shoot" });
        Check(phone.Expect("camera.shoot", 3000) != null, "Take Photo reaches the phone");
        var photo = Next(msgs, x => x.m["t"]?.ToString() == "photo", 5000);
        Check(photo != null && photo.Value.bin != null && photo.Value.bin.AsSpan().SequenceEqual(phone.PhotoBytes),
              $"photo sent in 3 parts (a status message and a stray frame header in between) received as one: {photo?.bin?.Length} bytes identical");
        Check(photo?.m["name"]?.ToString() == FakePhone.PhotoName, "photo name from the phone");

        phone.PhotoMode = "malformed";
        cam.Send(new JsonObject { ["t"] = "shoot" });
        var bad = Next(msgs, x => x.m["t"]?.ToString() is "shot" or "photo", 5000);
        Check(bad?.m["t"]?.ToString() == "shot" && bad?.m["why"]?.ToString() == "bad_photo", $"length mismatch -> {bad?.m.ToJsonString()}");

        phone.PhotoMode = "legacy";
        cam.Send(new JsonObject { ["t"] = "shoot" });
        var legacy = Next(msgs, x => x.m["t"]?.ToString() is "shot" or "photo", 5000);
        Check(legacy?.m["t"]?.ToString() == "photo" && legacy?.bin != null && legacy.Value.bin.AsSpan().SequenceEqual(phone.SmallPhoto), "photo without \"parts\" (one binary) still works");

        phone.SendPhotoNow();                                         // the Fold's own shutter, window open
        var unsolicited = Next(msgs, x => x.m["t"]?.ToString() is "shot" or "photo", 1500);
        var frU = Next(msgs, x => x.m["t"]?.ToString() == "frame", 3000);
        Check(unsolicited?.m["t"]?.ToString() == "photo" && unsolicited?.bin != null && (unsolicited.Value.bin.AsSpan().SequenceEqual(phone.PhotoBytes) || unsolicited.Value.bin.AsSpan().SequenceEqual(phone.SmallPhoto))
              && frU != null && frU.Value.bin != null && phone.SentFrames.ContainsKey(Sha(frU.Value.bin)),
              "a photo from the Fold's own shutter is relayed intact while the Take Photo window is open, and preview frames continue");

        phone.PhotoMode = "abort";
        cam.Send(new JsonObject { ["t"] = "shoot" });
        var abort = Next(msgs, x => x.m["t"]?.ToString() is "shot" or "photo", 5000);
        Check(abort?.m["t"]?.ToString() == "shot" && abort?.m["why"]?.ToString() == "link_busy", $"phone aborts after 1 of 3 parts -> {abort?.m.ToJsonString()}");
        phone.PhotoMode = "parts";
        var fr0 = Next(msgs, x => x.m["t"]?.ToString() == "frame", 3000);
        Check(fr0 != null && fr0.Value.bin != null && phone.SentFrames.ContainsKey(Sha(fr0.Value.bin)), "after the abort, preview frames are relayed (not taken as photo parts)");
        cam.Send(new JsonObject { ["t"] = "shoot" });
        var again = Next(msgs, x => x.m["t"]?.ToString() is "shot" or "photo", 5000);
        Check(again?.m["t"]?.ToString() == "photo" && again?.bin != null && again.Value.bin.AsSpan().SequenceEqual(phone.PhotoBytes), "then a fresh complete photo arrives intact");
        var fr = Next(msgs, x => x.m["t"]?.ToString() == "frame", 3000);
        Check(fr != null && fr.Value.bin != null && phone.SentFrames.ContainsKey(Sha(fr.Value.bin)), "preview frames continue after the photos");

        string target = Path.Combine(FL.Paths.Dir, "target");
        Directory.CreateDirectory(target);
        var (p1, ok1) = FI.FoldCameraForm.SavePhoto(target, photo?.m["name"]?.ToString(), photo!.Value.bin!);
        var (p2, ok2) = FI.FoldCameraForm.SavePhoto(target, photo?.m["name"]?.ToString(), photo!.Value.bin!);
        Check(ok1 && ok2 && Path.GetFileName(p1) == FakePhone.PhotoName && Path.GetFileName(p2) == "IMG_20261203_141502 (2).jpg", $"saved as {Path.GetFileName(p1)}, then {Path.GetFileName(p2)}");
        var saved = File.ReadAllBytes(p1);
        Check(saved.AsSpan().SequenceEqual(phone.PhotoBytes) && Encoding.ASCII.GetString(saved, 6, 4) == "Exif", "saved file is byte-identical (EXIF kept, no re-encode)");
        Check(FI.FoldCameraForm.SafeName("..\\evil.exe").StartsWith("IMG_") && FI.FoldCameraForm.SafeName("a/b/IMG_1.jpg") == "IMG_1.jpg"
              && FI.FoldCameraForm.SafeName("con.jpg").StartsWith("IMG_2") && FI.FoldCameraForm.SafeName("LPT1.x.jpg").StartsWith("IMG_2")
              && FI.FoldCameraForm.SafeName("a;b%.jpg").StartsWith("IMG_2") && FI.FoldCameraForm.SafeName("Shot (1)_x-y.jpeg") == "Shot (1)_x-y.jpeg",
              "phone names: only [A-Za-z0-9 _.()-], no device names, else IMG_<time>.jpg");

        cam.Send(new JsonObject { ["t"] = "close" });
        var close = phone.Expect("camera.close", 3000);
        Check(close?["sid"]?.ToString() == open?["sid"]?.ToString(), "closing the window sends camera.close");
        Wait(() => closed, 3000);
        Check(closed, "pipe closed");
        cam.Dispose();

        Section("Closing the camera on the phone closes the window");
        cam = FI.FoldLinkCamera.TryConnect(2000)!;
        var states = new BlockingCollection<JsonObject>();
        cam.Message += (m, _) => { if (m["t"]?.ToString() == "state") states.Add(m); };
        closed = false; cam.Closed += () => closed = true;
        Task.Run(() => cam.OpenAsync("front")).Wait();
        open = phone.Expect("camera.open", 3000);
        Check(open?["facing"]?.ToString() == "front", "open with facing front");
        cam.StartReading();
        WaitState(states, "ready", 3000);
        phone.SendState("closed");
        Check(WaitState(states, "closed", 3000) != null, "FoldImport gets state closed");
        Wait(() => closed, 3000);
        Check(closed, "pipe closed by FoldLink");
        Thread.Sleep(300);
        Check(!phone.Has("camera.close"), "no camera.close echoed back for a phone-side close");
        cam.Dispose();

        Section("Window killed (pipe drops without close)");
        cam = FI.FoldLinkCamera.TryConnect(2000)!;
        Task.Run(() => cam.OpenAsync("back")).Wait();
        open = phone.Expect("camera.open", 3000);
        Thread.Sleep(300);
        cam.Dispose();
        Check(phone.Expect("camera.close", 3000)?["sid"]?.ToString() == open?["sid"]?.ToString(), "camera.close sent to the phone");

        Section("Needs-tap / denied states reach FoldImport");
        cam = FI.FoldLinkCamera.TryConnect(2000)!;
        states = new BlockingCollection<JsonObject>();
        cam.Message += (m, _) => { if (m["t"]?.ToString() == "state") states.Add(m); };
        phone.NextOpenReply = "needs_tap";
        Task.Run(() => cam.OpenAsync("back")).Wait();
        open = phone.Expect("camera.open", 3000);
        cam.StartReading();
        Check(WaitState(states, "needs_tap", 3000) != null, "needs_tap forwarded");
        Check(FI.FoldCameraForm.StatusText("opening", "look_at_fold", "Fold", null, "") == "Look at your Fold"
              && FI.FoldCameraForm.StatusText("needs_tap", "background", "Fold", null, "") == "Tap the notification on your Fold"
              && FI.FoldCameraForm.StatusText("needs_tap", "no_overlay", "Fold", null, "") == "Tap the notification on your Fold"
              && FI.FoldCameraForm.StatusText("needs_tap", "in_call", "Fold", null, "") == "On a call - tap the notification on your Fold"
              && FI.FoldCameraForm.StatusText("opening", null, "Fold", null, "") == "Opening the camera on Fold...",
              "window texts: Look at your Fold / Tap the notification / on a call");
        Check(FI.FoldCameraForm.StatusText("needs_tap", "no_overlay,locked", "Fold", null, "") == "Unlock your Fold and tap the notification"
              && FI.FoldCameraForm.StatusText("needs_tap", "no_wake,locked", "Fold", null, "") == "Unlock your Fold and tap the notification"
              && FI.FoldCameraForm.StatusText("needs_tap", "in_call,locked", "Fold", null, "") == "On a call - unlock your Fold and tap the notification"
              && FI.FoldCameraForm.StatusText("denied", "locked", "Fold", null, "") == "Unlock your Fold to allow camera access"
              && FI.FoldCameraForm.StatusText("denied", "camera_permission", "Fold", null, "") == "Allow camera access on the Fold",
              "window texts on a locked Fold: unlock first");
        phone.SendState("opening", "look_at_fold");
        Check(WaitState(states, "opening", 3000)?["why"]?.ToString() == "look_at_fold", "opening look_at_fold forwarded");
        phone.SendState("denied", "no permission");
        var den = WaitState(states, "denied", 3000);
        Check(den?["why"]?.ToString() == "no permission", "denied forwarded with why");
        phone.SendShotFailed("busy");
        cam.Dispose();
        phone.Expect("camera.close", 3000);
    }

    static void WebcamTests(TestInstance inst, FakePhone phone)
    {
        Section("Webcam pipe (fake media source)");
        phone.WebcamFrame = () => (AsSent(_upright640, 90, true), 90, true);
        using var src = new FakeWebcamSource(FL.CameraFeature.WebcamPipeName, 640, 360);
        var f0 = src.ReadFrame(3000);
        Check(f0 != null && f0.Value.flags == 1 && f0.Value.w == 640 && f0.Value.h == 360, $"placeholder frame first (flags {f0?.flags})");
        if (f0 != null) Check(Near(Sample(f0.Value.payload, 640, 360, 320, 180), FL.CameraFeature.Slate, 2), "placeholder is the dark slate");
        var open = phone.Expect("camera.open", 3000);
        Check(open?["mode"]?.ToString() == "webcam" && open?["w"]?.GetValue<int>() == 640 && open?["h"]?.GetValue<int>() == 360, $"phone gets {open?.ToJsonString()}");
        (byte[] payload, int w, int h, uint flags, uint fmt, ulong reserved)? live = null;
        for (int i = 0; i < 30 && live == null; i++) { var f = src.ReadFrame(3000); if (f == null) break; if (f.Value.flags == 0) live = f; }
        Check(live != null && live.Value.fmt == 1 && live.Value.reserved == 0 && live.Value.payload.Length == 640 * 360 * 3 / 2, "FLVF header: NV12, 640x360, payload w*h*3/2, reserved 0, flags 0");
        if (live != null) CheckPattern(live.Value.payload, 640, 360, "webcam frame (phone rot 90, mirror) upright");
        int n = 0; var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 1000 && src.ReadFrame(2000) != null) n++;
        Console.WriteLine($"     {n} webcam frames in 1 s (fake phone sends 15 fps)");
        Check(n >= 8, "frames keep flowing");

        Section("Take Photo takes over the webcam, then gives it back");
        var cam = FI.FoldLinkCamera.TryConnect(2000)!;
        Task.Run(() => cam.OpenAsync("back")).Wait();
        Check(phone.Expect("camera.close", 3000)?["sid"]?.ToString() == open?["sid"]?.ToString(), "webcam session closed on the phone");
        Check(phone.Expect("camera.open", 3000)?["mode"]?.ToString() == "photo", "photo session opened");
        cam.Dispose();
        phone.Expect("camera.close", 3000);
        var reopen = phone.Expect("camera.open", 3000);
        Check(reopen?["mode"]?.ToString() == "webcam", "webcam session reopened after the photo window closed");

        Section("Webcam source disconnect: 3 s grace");
        src.Dispose();
        Thread.Sleep(1500);
        Check(!phone.Has("camera.close"), "no close within 1.5 s");
        Check(phone.Expect("camera.close", 4000)?["sid"]?.ToString() == reopen?["sid"]?.ToString(), "camera.close after the grace period");
    }

    static readonly Bitmap _upright640 = Upright(320, 180);

    static (JsonObject m, byte[]? bin)? Next(BlockingCollection<(JsonObject m, byte[]? bin)> q, Func<(JsonObject m, byte[]? bin), bool> pred, int ms)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end)
            if (q.TryTake(out var x, Math.Max(1, (int)(end - DateTime.UtcNow).TotalMilliseconds)) && pred(x)) return x;
        return null;
    }

    static JsonObject? WaitState(BlockingCollection<JsonObject> q, string state, int ms)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end)
            if (q.TryTake(out var x, Math.Max(1, (int)(end - DateTime.UtcNow).TotalMilliseconds)) && x["state"]?.ToString() == state) return x;
        return null;
    }

    static void Wait(Func<bool> cond, int ms) { var end = DateTime.UtcNow.AddMilliseconds(ms); while (!cond() && DateTime.UtcNow < end) Thread.Sleep(20); }
    public static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    // ---- interactive ---------------------------------------------------------------------------------------------

    static int Interactive(TestInstance inst)
    {
        using var phone = FakePhone.Connect(inst);
        phone.Animated = true;
        string target = Path.Combine(FL.Paths.Dir, "target");
        Directory.CreateDirectory(target);
        string dir = Path.GetDirectoryName(typeof(FI.FoldLinkCamera).Assembly.Location)!;
        string exe = Path.Combine(dir, "FoldImport.exe");
        Console.WriteLine($"Fake phone connected. Opening {exe} --mode menu against the test instance; photos go to {target}");
        using var p = System.Diagnostics.Process.Start(exe, $"--mode menu --target \"{target}\" --foldlink-instance {inst.Suffix.TrimStart('.')}");
        p.WaitForExit();
        foreach (var f in Directory.GetFiles(target)) Console.WriteLine($"saved {Path.GetFileName(f)} {new FileInfo(f).Length} bytes, identical: {File.ReadAllBytes(f).AsSpan().SequenceEqual(phone.PhotoBytes)}");
        return 0;
    }
}

/// FoldLink's LinkServer + CameraFeature in this process, isolated from the live FoldLink.
sealed class TestInstance : IDisposable
{
    public required FL.LinkServer Link;
    public required FL.CameraFeature Feature;
    public required string Suffix;
    public required Control Ui;

    public static TestInstance Start()
    {
        string name = "test-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        FL.Paths.Dir = Path.Combine(Path.GetTempPath(), "FoldLinkCameraTest", name);
        Directory.CreateDirectory(FL.Paths.Dir);
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); int port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        FL.LinkServer.Port = port;
        FL.LinkServer.BindAddress = IPAddress.Loopback;
        FL.CameraFeature.InstanceSuffix = "." + name;
        FL.CameraFeature.AllowVirtualCamera = false;
        FI.FoldLinkCamera.InstanceSuffix = "." + name;

        TestInstance? inst = null;
        var ready = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            var ui = new Control(); ui.CreateControl();
            var link = new FL.LinkServer();
            var feature = new FL.CameraFeature();
            var host = new FL.FeatureHost { Link = link, Ui = ui, Icon = new NotifyIcon() };
            ((FL.IFeature)feature).Attach(host);
            link.Connected += n => ui.BeginInvoke(() => { if (n == null) ((FL.IFeature)feature).OnDisconnected(); else ((FL.IFeature)feature).OnConnected(n); });
            link.Message += m => ui.BeginInvoke(() => { if (feature.Types.Contains(m["t"]?.ToString() ?? "")) ((FL.IFeature)feature).OnMessage(m); });
            link.Binary += b => ui.BeginInvoke(() => ((FL.IFeature)feature).OnBinary(b));
            link.StartAsync().Wait();
            inst = new TestInstance { Link = link, Feature = feature, Suffix = "." + name, Ui = ui };
            ready.Set();
            Application.Run();
        }) { IsBackground = true, Name = "test FoldLink UI" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!ready.Wait(20000)) throw new TimeoutException("test FoldLink didn't start");
        Thread.Sleep(200);   // pipe listeners
        return inst!;
    }

    public void Dispose()
    {
        try { Ui.BeginInvoke(() => ((FL.IFeature)Feature).OnExit()); } catch { }
        Thread.Sleep(100);
        try { Directory.Delete(FL.Paths.Dir, true); } catch { }
    }
}

/// The phone side of the camera.* protocol over the real TLS WebSocket.
sealed class FakePhone : IDisposable
{
    public const string PhotoName = "IMG_20261203_141502.jpg";
    readonly ClientWebSocket _ws = new();
    readonly SemaphoreSlim _send = new(1, 1);
    readonly List<JsonObject> _inbox = new();
    public JsonObject? Welcome;
    public readonly byte[] PhotoBytes = MakePhoto(9 << 20);       // ~9 MiB, sent in 3 parts
    public readonly byte[] SmallPhoto = MakePhoto(0);             // sent the old way (no "parts")
    public string PhotoMode = "parts";                              // parts | legacy | malformed
    public const string PhotoSize = "8160x6120";
    public readonly ConcurrentDictionary<string, bool> SentFrames = new();
    public string? NextOpenReply;
    public bool Animated;
    public Func<(byte[] jpeg, int rot, bool mirror)>? WebcamFrame;
    string? _sid, _mode; string _facing = "back";
    CancellationTokenSource? _stream;
    readonly byte[] _back, _front;
    int _tick;

    FakePhone()
    {
        using var b = new Bitmap(320, 240); using (var g = Graphics.FromImage(b)) { g.Clear(Color.SteelBlue); g.FillRectangle(Brushes.Orange, 0, 0, 160, 60); }
        _back = Jpeg(b);
        using var f = new Bitmap(320, 240); using (var g = Graphics.FromImage(f)) { g.Clear(Color.DarkOliveGreen); g.FillEllipse(Brushes.Gold, 100, 60, 120, 120); }
        _front = Jpeg(f);
    }

    public static FakePhone Connect(TestInstance inst)
    {
        var p = new FakePhone();
        string link = inst.Link.NewPairingLink();
        var q = System.Web.HttpUtility.ParseQueryString(new Uri(link).Query);
        string fp = q["fp"]!, token = q["t"]!;
        p._ws.Options.RemoteCertificateValidationCallback = (_, cert, _, _) => cert != null && Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).Equals(fp, StringComparison.OrdinalIgnoreCase);
        p._ws.ConnectAsync(new Uri($"wss://127.0.0.1:{FL.LinkServer.Port}/link"), default).Wait(5000);
        p.SendJson(new JsonObject { ["t"] = "hello", ["device"] = "Fake Fold", ["token"] = token }).Wait();
        p.Welcome = p.ReceiveJson().Result;
        _ = Task.Run(p.ReceiveLoop);
        return p;
    }

    async Task ReceiveLoop()
    {
        try
        {
            while (_ws.State == WebSocketState.Open)
            {
                var m = await ReceiveJson();
                if (m == null) break;
                lock (_inbox) _inbox.Add(m);
                await Handle(m);
            }
        }
        catch { }
    }

    async Task Handle(JsonObject m)
    {
        string t = m["t"]?.ToString() ?? "";
        string? sid = m["sid"]?.ToString();
        switch (t)
        {
            case "camera.open":
                _stream?.Cancel();
                _sid = sid; _mode = m["mode"]?.ToString(); _facing = m["facing"]?.ToString() ?? "back";
                await SendJson(new JsonObject { ["t"] = "camera.state", ["sid"] = sid, ["state"] = "opening" });
                string reply = NextOpenReply ?? "ready"; NextOpenReply = null;
                await SendJson(new JsonObject { ["t"] = "camera.state", ["sid"] = sid, ["state"] = reply, ["facing"] = _facing, ["photo"] = PhotoSize });
                if (reply == "ready") StartStream();
                break;
            case "camera.flip" when sid == _sid:
                _facing = _facing == "back" ? "front" : "back";
                await SendJson(new JsonObject { ["t"] = "camera.state", ["sid"] = sid, ["state"] = "ready", ["facing"] = _facing });
                break;
            case "camera.shoot" when sid == _sid:
                await SendPhoto(sid);
                break;
            case "camera.close" when sid == _sid:
                _stream?.Cancel(); _sid = null;
                break;
        }
    }

    void StartStream()
    {
        var cts = _stream = new CancellationTokenSource();
        string? sid = _sid;
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                byte[] jpeg; int rot; bool mirror;
                if (_mode == "webcam" && WebcamFrame != null) (jpeg, rot, mirror) = WebcamFrame();
                else
                {
                    bool front = _facing == "front";
                    jpeg = Animated ? AnimatedFrame(front) : front ? _front : _back;
                    rot = front ? 270 : 90; mirror = front;
                }
                SentFrames[Program.Sha(jpeg)] = true;
                await SendPair(new JsonObject { ["t"] = "camera.frame", ["sid"] = sid, ["seq"] = _tick++, ["rot"] = rot, ["mirror"] = mirror, ["w"] = 320, ["h"] = 240, ["bytes"] = jpeg.Length }, jpeg);
                try { await Task.Delay(66, cts.Token); } catch { break; }
            }
        });
    }

    byte[] AnimatedFrame(bool front)
    {
        using var b = new Bitmap(640, 480);
        using (var g = Graphics.FromImage(b))
        {
            g.Clear(front ? Color.DarkOliveGreen : Color.SteelBlue);
            int x = (_tick * 8) % 640;
            g.FillEllipse(Brushes.Gold, x, 180, 120, 120);
            using var font = new Font("Segoe UI", 28);
            g.DrawString($"FAKE FOLD  {(front ? "front" : "rear")}  (top)", font, Brushes.White, 20, 20);
        }
        return Jpeg(b);
    }

    public void SendState(string state, string? why = null)
    {
        var m = new JsonObject { ["t"] = "camera.state", ["sid"] = _sid, ["state"] = state };
        if (why != null) m["why"] = why;
        if (state == "closed") { _stream?.Cancel(); }
        SendJson(m).Wait();
    }

    public void SendPhotoNow() => SendPhoto(_sid).Wait();

    public void SendShotFailed(string why) => SendJson(new JsonObject { ["t"] = "camera.shot", ["sid"] = _sid, ["ok"] = false, ["why"] = why }).Wait();

    /// Next message of this type received since the last Expect of it (drains it), or null after ms.
    public JsonObject? Expect(string type, int ms)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        do
        {
            lock (_inbox)
            {
                int i = _inbox.FindIndex(x => x["t"]?.ToString() == type);
                if (i >= 0) { var m = _inbox[i]; _inbox.RemoveRange(0, i + 1); return m; }
            }
            Thread.Sleep(15);
        } while (DateTime.UtcNow < end);
        return null;
    }

    public bool Has(string type) { lock (_inbox) return _inbox.Any(x => x["t"]?.ToString() == type); }

    public void Drop() { _stream?.Cancel(); try { _ws.Abort(); } catch { } }

    async Task SendJson(JsonObject m)
    {
        await _send.WaitAsync();
        try { await _ws.SendAsync(Encoding.UTF8.GetBytes(m.ToJsonString()), WebSocketMessageType.Text, true, default); }
        finally { _send.Release(); }
    }

    /// camera.photo + parts, holding the send lock so no preview frame gets in between (the phone pauses preview);
    /// a status message, a camera.state and a stray camera.frame header (no binary) are sent between the parts.
    async Task SendPhoto(string? sid)
    {
        await _send.WaitAsync();
        try
        {
            async Task Text(JsonObject m) => await _ws.SendAsync(Encoding.UTF8.GetBytes(m.ToJsonString()), WebSocketMessageType.Text, true, default);
            async Task Bin(ReadOnlyMemory<byte> d) => await _ws.SendAsync(d, WebSocketMessageType.Binary, true, default);
            if (PhotoMode == "legacy")
            {
                await Text(new JsonObject { ["t"] = "camera.photo", ["sid"] = sid, ["bytes"] = SmallPhoto.Length, ["name"] = PhotoName });
                await Bin(SmallPhoto);
                return;
            }
            byte[] photo = PhotoBytes;
            int parts = 3, size = (photo.Length + parts - 1) / parts;
            await Text(new JsonObject { ["t"] = "camera.photo", ["sid"] = sid, ["bytes"] = photo.Length, ["name"] = PhotoName, ["parts"] = parts });
            int cut = PhotoMode == "malformed" ? 10 : 0;              // last part 10 bytes short
            for (int i = 0; i < parts; i++)
            {
                if (PhotoMode == "abort" && i == 1)
                {
                    // the phone gives up after 1 of 3 parts
                    await Text(new JsonObject { ["t"] = "camera.shot", ["sid"] = sid, ["ok"] = false, ["why"] = "link_busy" });
                    return;
                }
                int off = i * size, len = Math.Min(size, photo.Length - off) - (i == parts - 1 ? cut : 0);
                await Bin(photo.AsMemory(off, len));
                if (i == 0)
                {
                    await Text(new JsonObject { ["t"] = "status", ["battery"] = 80, ["charging"] = false });
                    await Text(new JsonObject { ["t"] = "camera.frame", ["sid"] = sid, ["seq"] = -1, ["rot"] = 0, ["mirror"] = false, ["w"] = 1, ["h"] = 1, ["bytes"] = 1 });
                }
            }
        }
        catch { }
        finally { _send.Release(); }
    }

    async Task SendPair(JsonObject header, byte[] data)
    {
        await _send.WaitAsync();
        try
        {
            await _ws.SendAsync(Encoding.UTF8.GetBytes(header.ToJsonString()), WebSocketMessageType.Text, true, default);
            await _ws.SendAsync(data, WebSocketMessageType.Binary, true, default);
        }
        catch { }
        finally { _send.Release(); }
    }

    async Task<JsonObject?> ReceiveJson()
    {
        var buf = new byte[1 << 16]; using var ms = new MemoryStream();
        while (true)
        {
            var r = await _ws.ReceiveAsync(buf, default);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buf, 0, r.Count);
            if (r.EndOfMessage) break;
        }
        return JsonNode.Parse(ms.ToArray()) as JsonObject;
    }

    static byte[] Jpeg(Bitmap b) { using var ms = new MemoryStream(); b.Save(ms, ImageFormat.Jpeg); return ms.ToArray(); }

    /// A "full resolution" JPEG with an EXIF APP1 block (Orientation = 1) right after SOI, like the phone's, padded with
    /// random COM segments to about padTo bytes (still a valid JPEG).
    static byte[] MakePhoto(int padTo)
    {
        using var b = new Bitmap(1600, 1200);
        using (var g = Graphics.FromImage(b)) { g.Clear(Color.MidnightBlue); g.FillRectangle(Brushes.Coral, 200, 200, 800, 500); }
        byte[] jpg = Jpeg(b);
        byte[] tiff = { (byte)'I', (byte)'I', 0x2A, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0 };
        var app1 = new List<byte> { 0xFF, 0xE1 };
        int len = 2 + 6 + tiff.Length;
        app1.Add((byte)(len >> 8)); app1.Add((byte)len);
        app1.AddRange("Exif\0\0"u8.ToArray()); app1.AddRange(tiff);
        var pad = new List<byte>();
        while (jpg.Length + app1.Count + pad.Count < padTo)
        {
            var seg = RandomNumberGenerator.GetBytes(65533);
            pad.Add(0xFF); pad.Add(0xFE); pad.Add(0xFF); pad.Add(0xFF); pad.AddRange(seg);   // COM, length 65535
        }
        return jpg.Take(2).Concat(app1).Concat(pad).Concat(jpg.Skip(2)).ToArray();
    }

    public void Dispose() { _stream?.Cancel(); try { _ws.Abort(); _ws.Dispose(); } catch { } }
}

/// The native media source's side of the webcam pipe.
sealed class FakeWebcamSource : IDisposable
{
    readonly NamedPipeClientStream _p;

    public FakeWebcamSource(string pipe, int w, int h)
    {
        _p = new NamedPipeClientStream(".", pipe, PipeDirection.InOut);
        _p.Connect(3000);
        var hello = new byte[16];
        "FLVC"u8.CopyTo(hello);
        BitConverter.TryWriteBytes(hello.AsSpan(4), 1u);
        BitConverter.TryWriteBytes(hello.AsSpan(8), (uint)w);
        BitConverter.TryWriteBytes(hello.AsSpan(12), (uint)h);
        _p.Write(hello);
    }

    public (byte[] payload, int w, int h, uint flags, uint fmt, ulong reserved)? ReadFrame(int ms)
    {
        var t = Task.Run(() =>
        {
            var hdr = new byte[32];
            _p.ReadExactly(hdr);
            if (Encoding.ASCII.GetString(hdr, 0, 4) != "FLVF") throw new InvalidDataException("no FLVF");
            int w = (int)BitConverter.ToUInt32(hdr, 4), h = (int)BitConverter.ToUInt32(hdr, 8);
            uint fmt = BitConverter.ToUInt32(hdr, 12), len = BitConverter.ToUInt32(hdr, 16);
            ulong reserved = BitConverter.ToUInt64(hdr, 20); uint flags = BitConverter.ToUInt32(hdr, 28);
            var payload = new byte[len];
            _p.ReadExactly(payload);
            return (payload, w, h, flags, fmt, reserved);
        });
        try { return t.Wait(ms) ? t.Result : null; } catch { return null; }
    }

    public void Dispose() { try { _p.Dispose(); } catch { } }
}
