// FoldLink.exe --selftest-display: headless test of Fold Display's PC side (DisplayFeature.cs, Apollo.cs).
//   * ApolloConfig on a fake config folder; ApolloLogin parsing; the DPAPI secret round trip.
//   * ApolloWeb against a FAKE Apollo web API (Kestrel on 127.0.0.1, random port, a throwaway self-signed cert):
//     cookie login, close, re-login after the session was taken, wrong password, and a different pinned cert
//     (refused before any request reaches the server).
//   * DisplayController with a fake phone and a fake monitor: start message, phone states, on/off, timeouts, no secret.
// Never talks to the real Apollo, the phone or the display configuration (VirtualMonitor.Attached is only printed).
// Everything is written under %TEMP%\FoldLinkSelfTest-display-*, deleted afterwards. Exit code 0 = all passed.
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace FoldLink;

static class DisplaySelfTest
{
    static int _failed, _passed;
    static void Check(bool ok, string what)
    {
        if (ok) _passed++; else _failed++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
    }

    const string HostUuid = "0F1E2D3C-4B5A-6978-8796-A5B4C3D2E1F0", AppUuid = "6C4DF76E-2CC3-4F09-4793-586DC16A32A9";

    public static int Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "FoldLinkSelfTest-display-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        string oldPaths = Paths.Dir, oldSecrets = Secrets.Dir;
        Paths.Dir = Path.Combine(root, "log");
        Secrets.Dir = Path.Combine(root, "secrets");
        try
        {
            Config(root);
            Login();
            Secret();
            WebAndController(root).GetAwaiter().GetResult();
            Controller().GetAwaiter().GetResult();
            Console.WriteLine("(info) virtual monitor attached right now: " + VirtualMonitor.Attached());
            string log = File.Exists(Path.Combine(Paths.Dir, "foldlink.log")) ? File.ReadAllText(Path.Combine(Paths.Dir, "foldlink.log")) : "";
            Check(!log.Contains("s3cret-PW") && !log.Contains("owner"), "the log never contains the Apollo login");
        }
        finally
        {
            Paths.Dir = oldPaths; Secrets.Dir = oldSecrets;
            try { Directory.Delete(root, true); } catch { }
        }
        Console.WriteLine($"display: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ config / login / secret

    static string FakeConfig(string root, string name, int port, X509Certificate2 cert, string? conf = null, bool appUuid = true)
    {
        string dir = Path.Combine(root, name);
        Directory.CreateDirectory(Path.Combine(dir, "credentials"));
        File.WriteAllText(Path.Combine(dir, "sunshine.conf"), conf ?? $"# test\nport = {port - 1}\nsunshine_name = TestPC\noutput_name = {{x}}\n");
        File.WriteAllText(Path.Combine(dir, "sunshine_state.json"),
            $"{{\"username\":\"owner\",\"salt\":\"x\",\"password\":\"hash\",\"root\":{{\"uniqueid\":\"{HostUuid}\",\"named_devices\":[]}}}}");
        File.WriteAllText(Path.Combine(dir, "apps.json"),
            "{\"env\":{},\"apps\":[{\"name\":\"Steam Big Picture\",\"uuid\":\"955EE9F3-0E1D-6C26-EA88-074D6E8FB1D6\"},{\"name\":\"Desktop\"" +
            (appUuid ? $",\"uuid\":\"{AppUuid}\"" : "") + "}],\"version\":2}");
        File.WriteAllText(Path.Combine(dir, "credentials", "cacert.pem"), cert.ExportCertificatePem());
        return dir;
    }

    static void Config(string root)
    {
        using var cert = TestCert("A");
        var a = ApolloConfig.Read(FakeConfig(root, "cfg1", 50001, cert));
        Check(a.HostUuid == HostUuid && a.HostName == "TestPC" && a.AppUuid == AppUuid && a.AppName == "Desktop", "config: host uuid/name and the Desktop app uuid");
        Check(a.WebPort == 50001, "config: web port = port + 1");
        Check(a.CertPath.EndsWith(Path.Combine("credentials", "cacert.pem")) && File.Exists(a.CertPath), "config: cert = credentials\\cacert.pem");

        var d = ApolloConfig.Read(FakeConfig(root, "cfg2", 0, cert, conf: "output_name = {x}\n", appUuid: false));
        Check(d.WebPort == 47990 && d.HostName == Environment.MachineName && d.AppUuid == null && d.AppName == "Desktop",
              "config: defaults (47990, computer name; Desktop without uuid -> by name)");

        string bad = FakeConfig(root, "cfg3", 50001, cert);
        File.WriteAllText(Path.Combine(bad, "sunshine_state.json"), "{\"root\":{}}");
        bool threw = false;
        try { ApolloConfig.Read(bad); } catch (InvalidDataException) { threw = true; }
        Check(threw, "config: no uniqueid -> error");
    }

    static void Login()
    {
        var l = ApolloLogin.Parse("{\"user\":\"owner\",\"password\":\"s3cret-PW\"}");
        Check(l?.User == "owner" && l.Password == "s3cret-PW", "login: {user, password}");
        Check(ApolloLogin.Parse("{\"username\":\"owner\",\"password\":\"p\"}")?.User == "owner", "login: username accepted");
        Check(ApolloLogin.Parse("{\"user\":\"owner\"}") == null && ApolloLogin.Parse("owner:pw") == null && ApolloLogin.Parse("") == null
              && ApolloLogin.Parse("[1]") == null, "login: malformed -> null");
        Check(!l!.ToString()!.Contains("s3cret"), "login: ToString hides the password");
    }

    static void Secret()
    {
        Check(Secrets.Read("apollo-web") == null, "secret: missing -> null");
        Directory.CreateDirectory(Secrets.Dir);
        byte[] enc = ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes("{\"user\":\"owner\",\"password\":\"s3cret-PW\"}"), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(Path.Combine(Secrets.Dir, "apollo-web.bin"), enc);
        Check(ApolloLogin.Parse(Secrets.Read("apollo-web"))?.Password == "s3cret-PW", "secret: DPAPI round trip (set-secret.ps1 format)");
    }

    // ------------------------------------------------------------------ fake Apollo

    sealed class FakeApollo : IAsyncDisposable
    {
        public int Port, Logins, Closes, Requests, BadContentType;
        public string? Cookie;
        WebApplication? _app;

        public async Task Start(X509Certificate2 cert)
        {
            Port = FreePort();
            var b = WebApplication.CreateSlimBuilder();
            b.Logging.ClearProviders();
            b.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, Port, l => l.UseHttps(cert)));
            _app = b.Build();
            _app.MapPost("/api/login", async ctx =>
            {
                Interlocked.Increment(ref Requests);
                var body = JsonNode.Parse(await new StreamReader(ctx.Request.Body).ReadToEndAsync()) as JsonObject;
                if (body?["username"]?.GetValue<string>() != "owner" || body["password"]?.GetValue<string>() != "s3cret-PW")
                {
                    ctx.Response.StatusCode = 401;
                    await ctx.Response.WriteAsync("{\"status_code\":401,\"status\":false,\"error\":\"Unauthorized\"}");
                    return;
                }
                Logins++;
                Cookie = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                ctx.Response.Headers.Append("Set-Cookie", $"auth={Cookie}; Path=/; Max-Age=1296000; HttpOnly; SameSite=Strict; Secure");
            });
            _app.MapPost("/api/apps/close", async ctx =>
            {
                Interlocked.Increment(ref Requests);
                if (ctx.Request.ContentType?.StartsWith("application/json") != true) { BadContentType++; ctx.Response.StatusCode = 400; return; }
                if (Cookie == null || ctx.Request.Cookies["auth"] != Cookie)
                {
                    ctx.Response.StatusCode = 401;
                    await ctx.Response.WriteAsync("{\"status_code\":401,\"status\":false,\"error\":\"Unauthorized\"}");
                    return;
                }
                Closes++;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync("{\"status\":true}");
            });
            await _app.StartAsync();
        }

        public async ValueTask DisposeAsync() { if (_app != null) await _app.DisposeAsync(); }
    }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    static X509Certificate2 TestCert(string tag)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN=Sunshine Gamestream Host {tag}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var c = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return new X509Certificate2(c.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.UserKeySet);
    }

    static readonly ApolloLogin Good = new() { User = "owner", Password = "s3cret-PW" };

    static async Task WebAndController(string root)
    {
        using var certA = TestCert("A");
        using var certB = TestCert("B");
        await using var fake = new FakeApollo();
        await fake.Start(certA);

        Check(ApolloProcess.ListenerPid(fake.Port) == Environment.ProcessId, "listener check: finds the fake server's process on its port");
        Check(!ApolloProcess.Owns(fake.Port), "listener check: a process that isn't ApolloService('s child) is not Apollo");
        Console.WriteLine("(info) Apollo web port 47990 served by ApolloService right now: " + ApolloProcess.Owns(47990));
        int sentBefore = fake.Requests;
        using (var web = new ApolloWeb(fake.Port, certA))   // the real listener check: refuses the fake
            Check(await web.CloseApp(Good) == ApolloResult.NotApollo && fake.Requests == sentBefore, "web: listener not Apollo -> NotApollo, login never sent");
        Func<bool> yes = () => true;   // the fake stands in for Apollo from here on
        using (var web = new ApolloWeb(fake.Port, certA, yes))
        {
            Check(await web.CloseApp(Good) == ApolloResult.Ok && fake.Logins == 1 && fake.Closes == 1, "web: login + close with the pinned cert");
            Check(await web.CloseApp(Good) == ApolloResult.Ok && fake.Logins == 1 && fake.Closes == 2, "web: second close reuses the session cookie");
            fake.Cookie = "taken-by-a-browser-login";
            Check(await web.CloseApp(Good) == ApolloResult.Ok && fake.Logins == 2 && fake.Closes == 3, "web: 401 -> logs in again once");
            Check(fake.BadContentType == 0, "web: close is sent as application/json");
        }
        using (var web = new ApolloWeb(fake.Port, certA, yes))
            Check(await web.CloseApp(new ApolloLogin { User = "owner", Password = "wrong" }) == ApolloResult.LoginFailed && fake.Closes == 3,
                  "web: wrong password -> LoginFailed, nothing closed");
        int before = fake.Requests;
        using (var web = new ApolloWeb(fake.Port, certB, yes))
            Check(await web.CloseApp(Good) == ApolloResult.CertMismatch && fake.Requests == before, "web: other certificate pinned -> refused, no request sent");
        using (var web = new ApolloWeb(FreePort(), certA, yes))
            Check(await web.CloseApp(Good) == ApolloResult.Unreachable, "web: nothing listening -> Unreachable");

        // the real wiring (ApolloConfig + ApolloCloser) against the fake
        string cfg = FakeConfig(root, "cfgWeb", fake.Port, certA);
        var phone = new List<JsonObject>();
        bool attached = false;
        var c = new DisplayController
        {
            Send = m => { phone.Add(m); return Task.FromResult(true); },
            PhoneConnected = () => true,
            MonitorAttached = () => attached,
            ReadApollo = () => ApolloConfig.Read(cfg),
            ReadSecret = () => Secrets.Read(ApolloLogin.SecretName),
            Web = a => new ApolloCloser(a, yes),
        };
        await c.Toggle();
        var start = phone.LastOrDefault();
        Check(start?["t"]?.GetValue<string>() == "display.start" && start["hostUuid"]?.GetValue<string>() == HostUuid
              && start["appUuid"]?.GetValue<string>() == AppUuid && start["appName"]?.GetValue<string>() == "Desktop"
              && start["hostName"]?.GetValue<string>() == "TestPC", "controller+config: display.start carries host/app from Apollo's files");
        attached = true; c.Tick();
        int closes = fake.Closes;
        await c.Toggle();
        Check(fake.Closes == closes + 1 && c.Status == "Turning off…", "controller+web: off -> Apollo close through the pinned client");
        attached = false; c.Tick();
        Check(c.Status == "Off" && !c.On, "controller+web: monitor detached -> Off");
        c.Dispose();
    }

    // ------------------------------------------------------------------ controller with fakes

    sealed class FakeCloser : IApolloCloser
    {
        public ApolloResult Result = ApolloResult.Ok;
        public int Calls;
        public TaskCompletionSource? Gate;   // set: CloseApp waits for it (a slow Apollo)
        public string Key => "fake";
        public async Task<ApolloResult> CloseApp(ApolloLogin login) { Calls++; if (Gate != null) await Gate.Task; return Result; }
        public void Dispose() { }
    }

    static async Task Controller()
    {
        var phone = new List<JsonObject>();
        bool attached = false, connected = true, sendOk = true;
        string? secret = "{\"user\":\"owner\",\"password\":\"s3cret-PW\"}";
        var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var closer = new FakeCloser();
        var info = new ApolloInfo(HostUuid, "TestPC", null, "Desktop", 47990, "unused.pem");
        var c = new DisplayController
        {
            Send = m => { phone.Add(m); return Task.FromResult(sendOk); },
            PhoneConnected = () => connected,
            MonitorAttached = () => attached,
            ReadApollo = () => info,
            ReadSecret = () => secret,
            Web = _ => closer,
            Now = () => now,
        };
        JsonObject State(string s, string why) => new() { ["t"] = "display.state", ["state"] = s, ["why"] = why };

        c.Tick();
        Check(c.Status == "Off" && !c.On && c.Enabled, "ctl: idle -> Off");
        await c.Toggle();
        Check(phone.Count == 1 && phone[0]["appUuid"] == null && phone[0]["appName"]?.GetValue<string>() == "Desktop", "ctl: no app uuid -> start by app name");
        Check(c.Status == "Starting…" && !c.On, "ctl: Starting…");
        c.OnMessage(State("needs_tap", "locked"));
        Check(c.Status == "Unlock the Fold" && c.Tip.Contains("notification"), "ctl: needs_tap locked -> Unlock the Fold");
        await c.Toggle();
        Check(phone.Last()["t"]?.GetValue<string>() == "display.cancel" && c.Status == "Off", "ctl: off before the stream is up -> display.cancel");
        c.OnMessage(State("starting", "launched"));
        Check(c.Status == "Off", "ctl: stale phone state after cancel is ignored");

        await c.Toggle();
        c.OnMessage(State("needs_tap", "no_overlay"));
        attached = true; c.Tick();
        Check(c.On && phone.Last()["t"]?.GetValue<string>() == "display.cancel", "ctl: stream up while a tap is pending -> display.cancel");
        attached = false; c.Tick();

        await c.Toggle();
        c.OnMessage(State("failed", "in_call"));
        Check(c.Status == "On a call" && !c.On, "ctl: failed in_call -> On a call");
        await c.Toggle();
        c.OnMessage(State("starting", "launched"));
        now += TimeSpan.FromSeconds(30); attached = true;
        Check(c.Tick() && c.On && c.Status == "On", "ctl: monitor attached -> On");

        secret = null;
        await c.Toggle();
        Check(closer.Calls == 0 && c.Status == "Set Apollo login" && c.Tip.Contains("set-secret.ps1 apollo-web") && c.On, "ctl: no secret -> explains, stays on");
        secret = "not json";
        await c.Toggle();
        Check(closer.Calls == 0 && c.Status == "Set Apollo login" && c.Tip.Contains("{\"user\""), "ctl: malformed secret -> explains");
        secret = "{\"user\":\"owner\",\"password\":\"s3cret-PW\"}";
        closer.Result = ApolloResult.LoginFailed;
        await c.Toggle();
        Check(closer.Calls == 1 && c.Status == "Apollo login failed", "ctl: login refused -> Apollo login failed");
        closer.Result = ApolloResult.CertMismatch;
        await c.Toggle();
        Check(c.Status == "Apollo cert changed", "ctl: cert mismatch reported");
        closer.Result = ApolloResult.Ok;
        await c.Toggle();
        Check(closer.Calls == 3 && c.Status == "Turning off…" && c.On, "ctl: close ok -> Turning off…");
        now += DisplayController.StopTimeout + TimeSpan.FromSeconds(1);
        c.Tick();
        Check(c.Status == "Still on", "ctl: monitor still attached after the stop timeout -> Still on");

        closer.Gate = new TaskCompletionSource();   // Apollo answers slower than the stop timeout
        var slow = c.Toggle();
        now += DisplayController.StopTimeout + TimeSpan.FromSeconds(5);
        c.Tick();
        Check(c.Status == "Turning off…" && !c.Enabled, "ctl: no stop timeout while Apollo is still answering (busy, not clickable)");
        await c.Toggle();
        Check(closer.Calls == 4, "ctl: a second click while busy does nothing");
        closer.Gate.SetResult(); await slow; closer.Gate = null;
        now += TimeSpan.FromSeconds(5);
        c.Tick();
        Check(c.Status == "Turning off…", "ctl: stop timeout restarts when Apollo answered ok");
        attached = false; c.Tick();
        Check(c.Status == "Off" && !c.On, "ctl: monitor detached -> Off");

        await c.Toggle();
        now += DisplayController.StartTimeout + TimeSpan.FromSeconds(1);
        c.Tick();
        Check(c.Status == "Didn't start" && phone.Last()["t"]?.GetValue<string>() == "display.cancel",
              "ctl: no stream within the start timeout -> Didn't start, phone notification cancelled");
        now += DisplayController.FailedShown + TimeSpan.FromSeconds(1);
        c.Tick();
        Check(c.Status == "Off", "ctl: failure shown for a while, then Off");

        connected = false;
        Check(!c.Enabled && c.Status == "Not connected", "ctl: phone not connected -> disabled");
        int sent = phone.Count;
        await c.Toggle();
        Check(phone.Count == sent && c.Status == "Not connected", "ctl: toggle without the phone sends nothing");
        connected = true; sendOk = false;
        await c.Toggle();
        Check(c.Status == "Not connected", "ctl: send failed -> Not connected");
        sendOk = true;
        await c.Toggle();
        c.OnDisconnected();
        Check(c.Status == "Off", "ctl: link lost while starting -> Off");
        c.OnMessage(new JsonObject { ["t"] = "display.state", ["state"] = 5 });
        Check(c.Status == "Off", "ctl: malformed state ignored");

        info = info with { HostName = "Bad\nName" };
        await c.Toggle();
        Check(phone.Last()["t"]?.GetValue<string>() == "display.start" && phone.Last()["hostName"] == null, "ctl: a host name the phone would refuse is left out");
        c.OnMessage(State("failed", "bad_request"));
        Check(c.Status == "Bad Apollo data", "ctl: phone refused the request -> reported");
        closer.Result = ApolloResult.NotApollo; attached = true; c.Tick();
        await c.Toggle();
        Check(c.Status == "Apollo not verified" && c.Tip.Contains("not sent"), "ctl: listener not Apollo -> Apollo not verified");
    }
}
