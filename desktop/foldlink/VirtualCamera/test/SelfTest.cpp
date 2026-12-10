// FoldLinkCameraTest: headless self-test for FoldLinkCamera.dll. No registration, no virtual camera: it LoadLibrary's
// the DLL, gets the media source from DllGetClassObject and reads it through a Source Reader, while a test pipe server
// in this process (pipe name passed via FOLDLINK_VCAM_PIPE, never the real FoldLink name) plays FoldLink's role.
// Usage: FoldLinkCameraTest.exe [path\to\FoldLinkCamera.dll]      exit code 0 = pass
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mferror.h>
#include <mfreadwrite.h>
#include <ks.h>
#include <ksproxy.h>
#include <ksmedia.h>
#include <wrl/client.h>
#include <stdio.h>
#include <vector>
#include <atomic>
#include <mutex>
#include <string>
#include <sddl.h>
#include "../src/Protocol.h"

using Microsoft::WRL::ComPtr;
using namespace foldlink;

static const CLSID CLSID_FoldLinkCamera = { 0x50e90ec3, 0x0e31, 0x4d67, { 0xa2, 0x6f, 0xea, 0xca, 0x7e, 0x70, 0xce, 0x67 } };

static int g_failures = 0;
#define CHECK(cond, ...)                                                    \
    do {                                                                    \
        if (!(cond)) {                                                      \
            printf("  FAIL %s:%d: %s -- ", __FILE__, __LINE__, #cond);      \
            printf(__VA_ARGS__);                                            \
            printf("\n");                                                   \
            g_failures++;                                                   \
        }                                                                   \
    } while (0)
#define CHECK_HR(expr)                                                      \
    do {                                                                    \
        HRESULT _hr = (expr);                                               \
        if (FAILED(_hr)) {                                                  \
            printf("  FAIL %s:%d: %s -> 0x%08lX\n", __FILE__, __LINE__, #expr, _hr); \
            g_failures++;                                                   \
            return false;                                                   \
        }                                                                   \
    } while (0)

static std::wstring g_userSid;   // this process's user SID

static std::wstring CurrentUserSid() {
    HANDLE token = nullptr;
    std::wstring out;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return out;
    alignas(TOKEN_USER) BYTE buf[sizeof(TOKEN_USER) + SECURITY_MAX_SID_SIZE];
    DWORD len = 0;
    LPWSTR s = nullptr;
    if (GetTokenInformation(token, TokenUser, buf, sizeof(buf), &len) &&
        ConvertSidToStringSidW(reinterpret_cast<TOKEN_USER*>(buf)->User.Sid, &s)) {
        out = s;
        LocalFree(s);
    }
    CloseHandle(token);
    return out;
}

static LONGLONG NowMs() { return static_cast<LONGLONG>(GetTickCount64()); }

// ---- pattern ------------------------------------------------------------------------------------------------------

static uint8_t PatY(uint32_t x, uint32_t y, int seed) { return static_cast<uint8_t>(16 + ((x / 8 + y / 8 + seed) % 200)); }
static uint8_t PatU(int seed) { return static_cast<uint8_t>(90 + seed); }
static uint8_t PatV(int seed) { return static_cast<uint8_t>(170 - seed); }

static void MakePattern(std::vector<uint8_t>& f, uint32_t w, uint32_t h, int seed) {
    f.resize(Nv12Bytes(w, h));
    for (uint32_t y = 0; y < h; y++)
        for (uint32_t x = 0; x < w; x++) f[static_cast<size_t>(y) * w + x] = PatY(x, y, seed);
    uint8_t* uv = f.data() + static_cast<size_t>(w) * h;
    for (size_t i = 0; i < static_cast<size_t>(w) * h / 2; i += 2) {
        uv[i] = PatU(seed);
        uv[i + 1] = PatV(seed);
    }
}

// ---- test pipe server ---------------------------------------------------------------------------------------------

enum class ConnMode { Pattern, BadPayload, BadSize };
struct ConnStep {
    ConnMode mode;
    int seed;
    int frames;   // Pattern: frames to send before the server hangs up (-1 = until the client goes)
};

class TestServer {
public:
    // name: full pipe name; the pipe is created with owner = this process's user (as FoldLink must do)
    // lowLabel: give the pipe a Low mandatory label, as a sandboxed (Low-IL) squatter's pipe would have
    explicit TestServer(std::wstring name, bool lowLabel = false) : _name(std::move(name)), _lowLabel(lowLabel) {}
    ~TestServer() { Stop(); }

    void Start(std::vector<ConnStep> script) {
        _script = std::move(script);
        _stop = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        _thread = CreateThread(nullptr, 0, [](void* p) -> DWORD { static_cast<TestServer*>(p)->Run(); return 0; }, this, 0, nullptr);
    }
    void Stop() {
        if (!_thread) return;
        SetEvent(_stop);
        WaitForSingleObject(_thread, INFINITE);
        CloseHandle(_thread);
        CloseHandle(_stop);
        _thread = nullptr;
    }

    std::atomic<int> connections{ 0 };
    std::atomic<int> hellos{ 0 };             // connections on which a hello arrived
    std::atomic<int> badHeaderDropped{ 0 };   // client hung up after a malformed header
    std::atomic<int> clientGone{ 0 };          // client hung up during a pattern stream
    std::atomic<LONGLONG> clientGoneAt{ 0 };
    std::atomic<uint32_t> helloW{ 0 }, helloH{ 0 }, helloVersion{ 0 };
    std::atomic<bool> helloOk{ true };

private:
    bool Io(HANDLE pipe, HANDLE ev, bool write, void* data, DWORD bytes, DWORD timeoutMs = INFINITE) {
        auto p = static_cast<uint8_t*>(data);
        while (bytes) {
            OVERLAPPED ov = {};
            ov.hEvent = ev;
            ResetEvent(ev);
            BOOL ok = write ? WriteFile(pipe, p, bytes, nullptr, &ov) : ReadFile(pipe, p, bytes, nullptr, &ov);
            if (!ok && GetLastError() != ERROR_IO_PENDING) return false;
            HANDLE w[2] = { ev, _stop };
            DWORD r = WaitForMultipleObjects(2, w, FALSE, timeoutMs);
            DWORD done = 0;
            if (r != WAIT_OBJECT_0) {
                CancelIoEx(pipe, &ov);
                GetOverlappedResult(pipe, &ov, &done, TRUE);
                return false;
            }
            if (!GetOverlappedResult(pipe, &ov, &done, FALSE) || done == 0) return false;
            p += done;
            bytes -= done;
        }
        return true;
    }

    void Run() {
        HANDLE ev = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        std::wstring sddl = L"O:" + g_userSid + L"D:(A;;GA;;;" + g_userSid + L")(A;;GA;;;SY)" + std::wstring(_lowLabel ? L"S:(ML;;NW;;;LW)" : L"");
        PSECURITY_DESCRIPTOR psd = nullptr;
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl.c_str(), SDDL_REVISION_1, &psd, nullptr))
            printf("  server: bad SDDL %lu\n", GetLastError());
        SECURITY_ATTRIBUTES sa = { sizeof(sa), psd, FALSE };
        size_t step = 0;
        bool first = true;
        while (WaitForSingleObject(_stop, 0) != WAIT_OBJECT_0) {
            HANDLE pipe = CreateNamedPipeW(_name.c_str(), PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED | (first ? FILE_FLAG_FIRST_PIPE_INSTANCE : 0),
                                           PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_REJECT_REMOTE_CLIENTS, 1,
                                           4 << 20, 4096, 0, &sa);
            first = false;
            if (pipe == INVALID_HANDLE_VALUE) {
                printf("  server: CreateNamedPipe failed %lu\n", GetLastError());
                break;
            }
            OVERLAPPED ov = {};
            ov.hEvent = ev;
            ResetEvent(ev);
            BOOL ok = ConnectNamedPipe(pipe, &ov);
            DWORD err = GetLastError();
            bool connected = ok || err == ERROR_PIPE_CONNECTED;
            if (!connected && err == ERROR_IO_PENDING) {
                HANDLE w[2] = { ev, _stop };
                if (WaitForMultipleObjects(2, w, FALSE, INFINITE) == WAIT_OBJECT_0) {
                    DWORD d;
                    connected = GetOverlappedResult(pipe, &ov, &d, FALSE) != FALSE;
                } else {
                    CancelIoEx(pipe, &ov);
                    DWORD d;
                    GetOverlappedResult(pipe, &ov, &d, TRUE);
                }
            }
            if (connected) {
                connections++;
                const ConnStep& s = _script[step < _script.size() ? step : _script.size() - 1];
                step++;
                Serve(pipe, ev, s);
                DisconnectNamedPipe(pipe);
            }
            CloseHandle(pipe);
        }
        if (psd) LocalFree(psd);
        CloseHandle(ev);
    }

    void Serve(HANDLE pipe, HANDLE ev, const ConnStep& s) {
        HelloMessage hello = {};
        if (!Io(pipe, ev, false, &hello, sizeof(hello), 3000)) return;
        hellos++;
        helloW = hello.width;
        helloH = hello.height;
        helloVersion = hello.version;
        if (hello.magic != kHelloMagic || hello.version != kProtocolVersion) helloOk = false;
        const uint32_t w = hello.width, h = hello.height;

        if (s.mode != ConnMode::Pattern) {
            FrameHeader hdr = { kFrameMagic, w, h, kFormatNV12, Nv12Bytes(w, h), 0, 0 };
            if (s.mode == ConnMode::BadPayload) hdr.payloadBytes += 1;
            else { hdr.width = w / 2; hdr.height = h / 2; hdr.payloadBytes = Nv12Bytes(w / 2, h / 2); }
            Io(pipe, ev, true, &hdr, sizeof(hdr));
            std::vector<uint8_t> junk(64 * 1024, 0xAB);   // some bytes the client must not interpret
            Io(pipe, ev, true, junk.data(), static_cast<DWORD>(junk.size()), 1000);
            // The client must hang up: a read returns broken pipe.
            uint8_t b;
            LONGLONG t = NowMs();
            if (!Io(pipe, ev, false, &b, 1, 5000) && NowMs() - t < 4500 && WaitForSingleObject(_stop, 0) != WAIT_OBJECT_0)
                badHeaderDropped++;
            return;
        }

        std::vector<uint8_t> frame;
        MakePattern(frame, w, h, s.seed);
        FrameHeader hdr = { kFrameMagic, w, h, kFormatNV12, Nv12Bytes(w, h), 0, 0 };
        for (int i = 0; s.frames < 0 || i < s.frames; i++) {
            if (!Io(pipe, ev, true, &hdr, sizeof(hdr), 5000) || !Io(pipe, ev, true, frame.data(), hdr.payloadBytes, 5000)) {
                if (WaitForSingleObject(_stop, 0) != WAIT_OBJECT_0) {
                    clientGone++;
                    clientGoneAt = NowMs();
                }
                return;
            }
            if (WaitForSingleObject(_stop, 33) == WAIT_OBJECT_0) return;
        }
    }

    std::wstring _name;
    bool _lowLabel = false;
    std::vector<ConnStep> _script;
    HANDLE _stop = nullptr;
    HANDLE _thread = nullptr;
};

// ---- sample checks ------------------------------------------------------------------------------------------------

enum class Seen { Slate, Pattern, Other };

struct Frame {
    std::vector<uint8_t> bytes;
    LONGLONG time = 0;
};

static bool ReadOne(IMFSourceReader* reader, Frame& out) {
    DWORD stream = 0, flags = 0;
    LONGLONG ts = 0;
    ComPtr<IMFSample> sample;
    for (int tries = 0; tries < 50 && !sample; tries++) {
        CHECK_HR(reader->ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, &stream, &flags, &ts, &sample));
        if (flags & (MF_SOURCE_READERF_ERROR | MF_SOURCE_READERF_ENDOFSTREAM)) {
            printf("  FAIL reader flags 0x%lx\n", flags);
            g_failures++;
            return false;
        }
    }
    if (!sample) return false;
    ComPtr<IMFMediaBuffer> buf;
    CHECK_HR(sample->ConvertToContiguousBuffer(&buf));
    BYTE* p = nullptr;
    DWORD len = 0;
    CHECK_HR(buf->Lock(&p, nullptr, &len));
    out.bytes.assign(p, p + len);
    buf->Unlock();
    out.time = ts;
    return true;
}

static Seen ClassifyNv12(const Frame& f, uint32_t w, uint32_t h, int seed) {
    if (f.bytes.size() < Nv12Bytes(w, h)) return Seen::Other;
    const uint8_t* Y = f.bytes.data();
    const uint8_t* UV = Y + static_cast<size_t>(w) * h;
    auto y = [&](uint32_t x, uint32_t yy) { return Y[static_cast<size_t>(yy) * w + x]; };
    if (y(0, 0) == kSlateY && y(w - 1, h - 1) == kSlateY && y(w / 2, h / 2) == kSlateMarkerY && UV[0] == kSlateUV &&
        UV[Nv12Bytes(w, h) - static_cast<size_t>(w) * h - 1] == kSlateUV)
        return Seen::Slate;
    const uint32_t pts[][2] = { { 0, 0 }, { w - 1, 0 }, { 0, h - 1 }, { w - 1, h - 1 }, { w / 2, h / 2 }, { 333, 211 } };
    for (auto& pt : pts)
        if (y(pt[0], pt[1]) != PatY(pt[0], pt[1], seed)) return Seen::Other;
    const size_t uvRows = h / 2;
    const size_t uvIdx[] = { 0, static_cast<size_t>(w) * (uvRows / 2) + 100, static_cast<size_t>(w) * (uvRows - 1) + w - 2 };
    for (size_t i : uvIdx)
        if (UV[i] != PatU(seed) || UV[i + 1] != PatV(seed)) return Seen::Other;
    return Seen::Pattern;
}

static Seen ClassifyYuy2(const Frame& f, uint32_t w, uint32_t h, int seed) {
    if (f.bytes.size() < static_cast<size_t>(w) * h * 2) return Seen::Other;
    auto px = [&](uint32_t x, uint32_t y) { return f.bytes.data() + static_cast<size_t>(y) * w * 2 + (x & ~1u) * 2; };
    const uint32_t pts[][2] = { { 0, 0 }, { w - 2, h - 1 }, { w / 2, h / 2 }, { 334, 211 } };
    bool slate = px(0, 0)[0] == kSlateY && px(0, 0)[1] == kSlateUV && px(w / 2, h / 2)[0] == kSlateMarkerY;
    if (slate) return Seen::Slate;
    for (auto& pt : pts) {
        const uint8_t* p = px(pt[0], pt[1]);
        if (p[0] != PatY(pt[0], pt[1], seed) || p[2] != PatY(pt[0] + 1, pt[1], seed) || p[1] != PatU(seed) || p[3] != PatV(seed))
            return Seen::Other;
    }
    return Seen::Pattern;
}

struct Ctx {
    IMFSourceReader* reader;
    uint32_t w, h;
    bool yuy2;
};

static Seen Classify(const Ctx& c, const Frame& f, int seed) {
    return c.yuy2 ? ClassifyYuy2(f, c.w, c.h, seed) : ClassifyNv12(f, c.w, c.h, seed);
}

// Reads until `want` (with `seed`) is seen; returns the number of samples read, or -1 on timeout/failure.
static int ReadUntil(const Ctx& c, Seen want, int seed, DWORD timeoutMs) {
    LONGLONG end = NowMs() + timeoutMs;
    int n = 0;
    Frame f;
    while (NowMs() < end) {
        if (!ReadOne(c.reader, f)) return -1;
        n++;
        if (Classify(c, f, seed) == want) return n;
    }
    return -1;
}

// ---- source reader helpers ----------------------------------------------------------------------------------------

static bool MakeReader(IMFMediaSource* source, DWORD typeIndex, IMFSourceReader** reader) {
    ComPtr<IMFAttributes> attrs;
    CHECK_HR(MFCreateAttributes(&attrs, 1));
    attrs->SetUINT32(MF_READWRITE_DISABLE_CONVERTERS, TRUE);
    CHECK_HR(MFCreateSourceReaderFromMediaSource(source, attrs.Get(), reader));
    ComPtr<IMFMediaType> native;
    CHECK_HR((*reader)->GetNativeMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, typeIndex, &native));
    CHECK_HR((*reader)->SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, native.Get()));
    return true;
}

using GetClassObjectFn = HRESULT(STDAPICALLTYPE*)(REFCLSID, REFIID, LPVOID*);

static bool CreateSource(GetClassObjectFn get, IMFMediaSource** source) {
    ComPtr<IClassFactory> factory;
    CHECK_HR(get(CLSID_FoldLinkCamera, IID_PPV_ARGS(&factory)));
    CHECK_HR(factory->CreateInstance(nullptr, IID_PPV_ARGS(source)));
    return true;
}

// Production path: the activator (as Frame Server uses it) with FoldLink's user-SID attribute.
static bool CreateSourceWithSid(GetClassObjectFn get, const std::wstring& sid, IMFMediaSource** source) {
    ComPtr<IClassFactory> factory;
    CHECK_HR(get(CLSID_FoldLinkCamera, IID_PPV_ARGS(&factory)));
    ComPtr<IMFActivate> act;
    CHECK_HR(factory->CreateInstance(nullptr, IID_PPV_ARGS(&act)));
    CHECK_HR(act->SetString(kAttrUserSid, sid.c_str()));
    CHECK_HR(act->ActivateObject(IID_PPV_ARGS(source)));
    return true;
}

// ---- tests --------------------------------------------------------------------------------------------------------

static bool TestDescriptors(GetClassObjectFn get) {
    printf("[descriptors]\n");
    ComPtr<IClassFactory> factory;
    GUID bogus = { 1, 2, 3, { 4, 5, 6, 7, 8, 9, 10, 11 } };
    CHECK(get(bogus, IID_PPV_ARGS(&factory)) == CLASS_E_CLASSNOTAVAILABLE, "unknown CLSID accepted");
    ComPtr<IMFMediaSource> source;
    if (!CreateSource(get, &source)) return false;

    ComPtr<IMFMediaSourceEx> ex;
    ComPtr<IKsControl> ks;
    ComPtr<IMFGetService> gs;
    CHECK_HR(source.As(&ex));
    CHECK_HR(source.As(&ks));
    CHECK_HR(source.As(&gs));
    ComPtr<IUnknown> svc;
    CHECK(gs->GetService(GUID_NULL, IID_PPV_ARGS(&svc)) == MF_E_UNSUPPORTED_SERVICE, "GetService");
    KSPROPERTY prop = {};
    ULONG ret = 0;
    CHECK(ks->KsProperty(&prop, sizeof(prop), nullptr, 0, &ret) == HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND), "KsProperty");
    DWORD ch = 0;
    CHECK_HR(source->GetCharacteristics(&ch));
    CHECK(ch & MFMEDIASOURCE_IS_LIVE, "not live");
    CHECK(source->Pause() == MF_E_INVALID_STATE_TRANSITION, "Pause");

    ComPtr<IMFAttributes> sa;
    CHECK_HR(ex->GetStreamAttributes(0, &sa));
    GUID cat = GUID_NULL;
    CHECK_HR(sa->GetGUID(MF_DEVICESTREAM_STREAM_CATEGORY, &cat));
    CHECK(cat == PINNAME_VIDEO_CAPTURE, "stream category");
    CHECK(MFGetAttributeUINT32(sa.Get(), MF_DEVICESTREAM_STREAM_ID, 99) == 0, "stream id");
    CHECK(ex->GetStreamAttributes(1, &sa) == MF_E_INVALIDSTREAMNUMBER, "stream 1 should not exist");
    ComPtr<IMFAttributes> srcAttrs;
    CHECK_HR(ex->GetSourceAttributes(&srcAttrs));

    ComPtr<IMFPresentationDescriptor> pd;
    CHECK_HR(source->CreatePresentationDescriptor(&pd));
    DWORD count = 0;
    CHECK_HR(pd->GetStreamDescriptorCount(&count));
    CHECK(count == 1, "stream count %lu", count);
    BOOL selected = FALSE;
    ComPtr<IMFStreamDescriptor> sd;
    CHECK_HR(pd->GetStreamDescriptorByIndex(0, &selected, &sd));
    CHECK(selected, "stream 0 not selected");
    DWORD id = 99;
    CHECK_HR(sd->GetStreamIdentifier(&id));
    CHECK(id == 0, "stream identifier %lu", id);
    ComPtr<IMFMediaTypeHandler> handler;
    CHECK_HR(sd->GetMediaTypeHandler(&handler));
    DWORD types = 0;
    CHECK_HR(handler->GetMediaTypeCount(&types));
    CHECK(types == 3, "media type count %lu", types);
    struct Expect { GUID sub; UINT32 w, h; } expect[] = {
        { MFVideoFormat_NV12, 1920, 1080 }, { MFVideoFormat_NV12, 1280, 720 }, { MFVideoFormat_YUY2, 1920, 1080 } };
    for (DWORD i = 0; i < types && i < 3; i++) {
        ComPtr<IMFMediaType> t;
        CHECK_HR(handler->GetMediaTypeByIndex(i, &t));
        GUID sub;
        UINT32 w = 0, h = 0, num = 0, den = 0;
        CHECK_HR(t->GetGUID(MF_MT_SUBTYPE, &sub));
        CHECK_HR(MFGetAttributeSize(t.Get(), MF_MT_FRAME_SIZE, &w, &h));
        CHECK_HR(MFGetAttributeRatio(t.Get(), MF_MT_FRAME_RATE, &num, &den));
        CHECK(sub == expect[i].sub && w == expect[i].w && h == expect[i].h && num == 30 && den == 1,
              "type %lu: %ux%u %u/%u", i, w, h, num, den);
        printf("  type %lu: %s %ux%u @ %u/%u\n", i, sub == MFVideoFormat_NV12 ? "NV12" : "YUY2", w, h, num, den);
    }
    ComPtr<IMFMediaType> cur;
    CHECK_HR(handler->GetCurrentMediaType(&cur));
    UINT32 cw = 0, chh = 0;
    MFGetAttributeSize(cur.Get(), MF_MT_FRAME_SIZE, &cw, &chh);
    CHECK(cw == 1920 && chh == 1080, "default type %ux%u", cw, chh);

    CHECK_HR(source->Shutdown());
    CHECK(source->Shutdown() == MF_E_SHUTDOWN, "second Shutdown");
    CHECK(source->CreatePresentationDescriptor(&pd) == MF_E_SHUTDOWN, "use after Shutdown");
    return true;
}

static bool TestActivator(GetClassObjectFn get) {
    printf("[activator]\n");
    ComPtr<IClassFactory> factory;
    CHECK_HR(get(CLSID_FoldLinkCamera, IID_PPV_ARGS(&factory)));
    ComPtr<IMFActivate> act;
    CHECK_HR(factory->CreateInstance(nullptr, IID_PPV_ARGS(&act)));
    static const GUID key = { 0x1234, 1, 2, { 3, 4, 5, 6, 7, 8, 9, 10 } };
    CHECK_HR(act->SetUINT32(key, 42));
    ComPtr<IMFMediaSourceEx> source;
    CHECK_HR(act->ActivateObject(IID_PPV_ARGS(&source)));
    ComPtr<IMFMediaSourceEx> again;
    CHECK_HR(act->ActivateObject(IID_PPV_ARGS(&again)));
    CHECK(source.Get() == again.Get(), "ActivateObject must return the same source");
    ComPtr<IMFAttributes> attrs;
    CHECK_HR(source->GetSourceAttributes(&attrs));
    CHECK(MFGetAttributeUINT32(attrs.Get(), key, 0) == 42, "activator attributes not copied");
    // ShutdownObject shuts the source down; the next ActivateObject makes a fresh one.
    CHECK_HR(act->ShutdownObject());
    DWORD ch = 0;
    CHECK(source->GetCharacteristics(&ch) == MF_E_SHUTDOWN, "ShutdownObject did not shut the source down");
    ComPtr<IMFMediaSourceEx> fresh;
    CHECK_HR(act->ActivateObject(IID_PPV_ARGS(&fresh)));
    CHECK(fresh.Get() != source.Get(), "ActivateObject after ShutdownObject must create a new source");
    CHECK_HR(fresh->GetCharacteristics(&ch));
    // DetachObject forgets it without shutting it down; the caller owns it.
    CHECK_HR(act->DetachObject());
    CHECK_HR(fresh->GetCharacteristics(&ch));
    ComPtr<IMFMediaSourceEx> third;
    CHECK_HR(act->ActivateObject(IID_PPV_ARGS(&third)));
    CHECK(third.Get() != fresh.Get(), "ActivateObject after DetachObject must create a new source");
    CHECK_HR(fresh->Shutdown());
    CHECK_HR(third->Shutdown());
    return true;
}

static bool TestSlate(GetClassObjectFn get) {
    printf("[slate: no pipe server]\n");
    ComPtr<IMFMediaSource> source;
    if (!CreateSource(get, &source)) return false;
    ComPtr<IMFSourceReader> reader;
    if (!MakeReader(source.Get(), 0, &reader)) return false;
    Ctx c = { reader.Get(), 1920, 1080, false };
    Frame f;
    if (!ReadOne(reader.Get(), f)) return false;   // warm-up
    LONGLONG t0 = NowMs();
    LONGLONG firstTs = 0, lastTs = 0;
    const int N = 30;
    int slate = 0;
    for (int i = 0; i < N; i++) {
        if (!ReadOne(reader.Get(), f)) return false;
        if (i == 0) firstTs = f.time;
        lastTs = f.time;
        CHECK(f.bytes.size() == Nv12Bytes(1920, 1080), "sample size %zu", f.bytes.size());
        if (Classify(c, f, 0) == Seen::Slate) slate++;
    }
    LONGLONG elapsed = NowMs() - t0;
    double fps = (N - 1) * 1e7 / static_cast<double>(lastTs - firstTs);
    printf("  %d/%d slate frames, %lld ms for %d samples, timestamp rate %.1f fps\n", slate, N, elapsed, N, fps);
    CHECK(slate == N, "slate frames %d", slate);
    CHECK(elapsed >= 800 && elapsed <= 1400, "pacing: %lld ms for 30 samples", elapsed);
    CHECK(fps > 25 && fps < 35, "timestamp fps %.1f", fps);
    return true;
}

static bool TestPipe(GetClassObjectFn get, const std::wstring& pipeName) {
    printf("[pipe: pattern, server hang-up, malformed headers, recovery]\n");
    TestServer server(pipeName);
    ComPtr<IMFMediaSource> source;
    if (!CreateSourceWithSid(get, g_userSid, &source)) return false;
    ComPtr<IMFSourceReader> reader;
    if (!MakeReader(source.Get(), 0, &reader)) return false;
    Ctx c = { reader.Get(), 1920, 1080, false };

    // The source is started (by the reader) before the server exists: it must keep retrying.
    Frame f;
    if (!ReadOne(reader.Get(), f)) return false;
    CHECK(Classify(c, f, 0) == Seen::Slate, "expected slate before the server starts");
    server.Start({ { ConnMode::Pattern, 0, 45 }, { ConnMode::BadPayload, 0, 0 }, { ConnMode::BadSize, 0, 0 },
                   { ConnMode::Pattern, 50, -1 } });

    LONGLONG t0 = NowMs();
    int n = ReadUntil(c, Seen::Pattern, 0, 5000);
    CHECK(n > 0, "pattern 0 not seen within 5 s");
    printf("  pattern 0 after %lld ms (%d samples); hello %ux%u v%u\n", NowMs() - t0, n, server.helloW.load(),
           server.helloH.load(), server.helloVersion.load());
    CHECK(server.helloOk && server.helloW == 1920 && server.helloH == 1080, "hello");

    // The server hangs up after 45 frames -> slate -> reconnect -> two malformed headers -> pattern 50.
    n = ReadUntil(c, Seen::Slate, 0, 5000);
    CHECK(n > 0, "slate not seen after the server hung up");
    t0 = NowMs();
    n = ReadUntil(c, Seen::Pattern, 50, 10000);
    CHECK(n > 0, "pattern 50 not seen after the malformed connections");
    printf("  pattern 50 after %lld ms; connections %d, malformed headers dropped by client %d\n", NowMs() - t0,
           server.connections.load(), server.badHeaderDropped.load());
    CHECK(server.connections >= 4, "connections %d", server.connections.load());
    CHECK(server.badHeaderDropped == 2, "client should hang up on both malformed headers (%d)", server.badHeaderDropped.load());

    // Repeating the last frame: keep reading, everything stays pattern 50 at ~30 fps.
    int good = 0;
    for (int i = 0; i < 15; i++) {
        if (!ReadOne(reader.Get(), f)) return false;
        if (Classify(c, f, 50) == Seen::Pattern) good++;
    }
    CHECK(good == 15, "steady pattern %d/15", good);

    // Shutdown (reader release) must disconnect the pipe promptly.
    LONGLONG before = NowMs();
    int goneBefore = server.clientGone;
    reader.Reset();
    source.Reset();
    for (int i = 0; i < 40 && server.clientGone == goneBefore; i++) Sleep(50);
    CHECK(server.clientGone > goneBefore, "pipe not closed after shutdown");
    if (server.clientGone > goneBefore) printf("  pipe closed %lld ms after the reader was released\n", server.clientGoneAt - before);
    server.Stop();
    return true;
}

static bool TestType(GetClassObjectFn get, const std::wstring& pipeName, DWORD typeIndex, uint32_t w, uint32_t h, bool yuy2, int seed) {
    printf("[type %lu: %s %ux%u]\n", typeIndex, yuy2 ? "YUY2" : "NV12", w, h);
    TestServer server(pipeName);
    server.Start({ { ConnMode::Pattern, seed, -1 } });
    ComPtr<IMFMediaSource> source;
    if (!CreateSourceWithSid(get, g_userSid, &source)) return false;
    ComPtr<IMFSourceReader> reader;
    if (!MakeReader(source.Get(), typeIndex, &reader)) return false;
    Ctx c = { reader.Get(), w, h, yuy2 };
    Frame f;
    if (!ReadOne(reader.Get(), f)) return false;
    size_t expectBytes = yuy2 ? static_cast<size_t>(w) * h * 2 : Nv12Bytes(w, h);
    CHECK(f.bytes.size() == expectBytes, "sample size %zu, expected %zu", f.bytes.size(), expectBytes);
    int n = ReadUntil(c, Seen::Pattern, seed, 5000);
    CHECK(n > 0, "pattern not seen");
    CHECK(server.helloW == w && server.helloH == h, "hello %ux%u", server.helloW.load(), server.helloH.load());
    printf("  pattern seen after %d samples, hello %ux%u\n", n, server.helloW.load(), server.helloH.load());
    reader.Reset();
    source.Reset();
    server.Stop();
    return true;
}

// The source must refuse a server it cannot trust: it connects, checks, hangs up without sending the hello, and keeps
// showing the slate. viaActivatorSid empty = no attribute (process-user fallback, which also needs FoldLink.exe).
static bool TestRejected(GetClassObjectFn get, const std::wstring& base, const std::wstring& viaActivatorSid, const char* label,
                         bool lowLabel = false) {
    printf("[rejected: %s]\n", label);
    std::wstring sid = viaActivatorSid.empty() ? g_userSid : viaActivatorSid;
    TestServer server(base + L"." + sid, lowLabel);   // owner = this user, image = FoldLinkCameraTest.exe
    server.Start({ { ConnMode::Pattern, 3, -1 } });
    ComPtr<IMFMediaSource> source;
    if (viaActivatorSid.empty()) {
        if (!CreateSource(get, &source)) return false;
    } else if (!CreateSourceWithSid(get, viaActivatorSid, &source)) {
        return false;
    }
    ComPtr<IMFSourceReader> reader;
    if (!MakeReader(source.Get(), 0, &reader)) return false;
    Ctx c = { reader.Get(), 1920, 1080, false };
    Frame f;
    int slate = 0, n = 0;
    LONGLONG end = NowMs() + 2600;   // > 2 reconnect attempts
    while (NowMs() < end) {
        if (!ReadOne(reader.Get(), f)) return false;
        n++;
        if (Classify(c, f, 0) == Seen::Slate) slate++;
    }
    printf("  %d/%d slate frames; server saw %d connections, %d hellos\n", slate, n, server.connections.load(), server.hellos.load());
    CHECK(server.connections >= 1, "the source never tried the pipe");
    CHECK(server.hellos == 0, "the source sent a hello to an untrusted server");
    CHECK(slate == n, "non-slate frames from an untrusted server");
    reader.Reset();
    source.Reset();
    server.Stop();
    return true;
}

int wmain(int argc, wchar_t** argv) {
    setvbuf(stdout, nullptr, _IONBF, 0);
    wchar_t dllPath[MAX_PATH];
    if (argc > 1) {
        wcscpy_s(dllPath, argv[1]);
    } else {
        GetModuleFileNameW(nullptr, dllPath, MAX_PATH);
        wchar_t* slash = wcsrchr(dllPath, L'\\');
        if (slash) wcscpy_s(slash + 1, MAX_PATH - (slash + 1 - dllPath), L"FoldLinkCamera.dll");
    }
    // Unique test pipe: never the real FoldLink name.
    // Test pipe base (must carry the SelfTest prefix or the DLL ignores it); the DLL appends ".<SID>".
    g_userSid = CurrentUserSid();
    if (g_userSid.empty()) {
        printf("FAIL: cannot read the current user SID\n");
        return 2;
    }
    std::wstring base = std::wstring(kTestPipePrefix) + std::to_wstring(GetCurrentProcessId());
    SetEnvironmentVariableW(kPipeEnvOverride, base.c_str());
    std::wstring pipeName = base + L"." + g_userSid;
    printf("FoldLinkCamera self-test\n  dll  %ls\n  pipe %ls\n", dllPath, pipeName.c_str());

    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    MFStartup(MF_VERSION);
    HMODULE dll = LoadLibraryExW(dllPath, nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!dll) {
        printf("FAIL: LoadLibrary %lu\n", GetLastError());
        return 2;
    }
    auto get = reinterpret_cast<GetClassObjectFn>(GetProcAddress(dll, "DllGetClassObject"));
    auto canUnload = reinterpret_cast<HRESULT(STDAPICALLTYPE*)()>(GetProcAddress(dll, "DllCanUnloadNow"));
    if (!get || !canUnload || !GetProcAddress(dll, "DllRegisterServer") || !GetProcAddress(dll, "DllUnregisterServer")) {
        printf("FAIL: missing exports\n");
        return 2;
    }

    bool ok = TestDescriptors(get);
    ok = TestActivator(get) && ok;
    ok = TestSlate(get) && ok;
    ok = TestPipe(get, pipeName) && ok;
    ok = TestType(get, pipeName, 1, 1280, 720, false, 7) && ok;
    ok = TestType(get, pipeName, 2, 1920, 1080, true, 9) && ok;
    ok = TestRejected(get, base, L"S-1-5-21-1000-2000-3000-1001", "pipe owner is not the SID FoldLink configured") && ok;
    ok = TestRejected(get, base, L"", "no SID attribute, server image is not FoldLink.exe") && ok;
    ok = TestRejected(get, base, g_userSid, "right owner but Low integrity label (sandboxed squatter)", true) && ok;

    printf("[unload]\n");
    HRESULT unload = S_FALSE;
    for (int i = 0; i < 40 && (unload = canUnload()) != S_OK; i++) Sleep(50);
    CHECK(unload == S_OK, "DllCanUnloadNow: objects still alive (leak)");

    MFShutdown();
    CoUninitialize();
    if (!ok || g_failures) {
        printf("RESULT: FAIL (%d failures)\n", g_failures);
        return 1;
    }
    printf("RESULT: PASS\n");
    return 0;
}
