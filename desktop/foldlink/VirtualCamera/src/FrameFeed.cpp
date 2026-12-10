#include "FrameFeed.h"

namespace foldlink {

namespace {
constexpr DWORD kReconnectMs = 1000;
constexpr uint32_t kMaxDimension = 4096;
}

FrameFeed::FrameFeed() {}

FrameFeed::~FrameFeed() {
    Stop();
    if (_stop) CloseHandle(_stop);
    if (_ioEvent) CloseHandle(_ioEvent);
}

void FrameFeed::SetIdentity(SidSource source, const wchar_t* sid) {
    if (source == SidSource::None || !sid || wcscpy_s(_sid, sid) != 0) {
        _sidSource = SidSource::None;
        _sid[0] = 0;
        return;
    }
    _sidSource = source;
}

HRESULT FrameFeed::Start(uint32_t width, uint32_t height) {
    if (width == 0 || height == 0 || width > kMaxDimension || height > kMaxDimension || (width & 1) || (height & 1))
        return E_INVALIDARG;
    if (_thread) {
        if (width == _width && height == _height) return S_OK;
        Stop();
    }
    if (!_stop) _stop = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (!_ioEvent) _ioEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (!_stop || !_ioEvent) return HRESULT_FROM_WIN32(GetLastError());
    ResetEvent(_stop);
    _width = width;
    _height = height;

    if (_sidSource == SidSource::None) {
        Trace(L"feed: no user SID (service process without the FoldLink attribute): not connecting, slate only");
        return S_OK;
    }
    // Self-test only: FOLDLINK_VCAM_PIPE with the SelfTest prefix replaces the base name. Anything else is ignored.
    const wchar_t* base = kPipeBaseName;
    wchar_t over[160] = {};
    DWORD n = GetEnvironmentVariableW(kPipeEnvOverride, over, ARRAYSIZE(over));
    if (n > 0 && n < ARRAYSIZE(over) && wcsncmp(over, kTestPipePrefix, wcslen(kTestPipePrefix)) == 0) base = over;
    if (swprintf_s(_pipeName, L"%s.%s", base, _sid) < 0) return E_UNEXPECTED;

    _thread = CreateThread(nullptr, 0, ThreadProc, this, 0, nullptr);
    if (!_thread) return HRESULT_FROM_WIN32(GetLastError());
    Trace(L"feed start %ux%u pipe %s (SID from %s)", width, height, _pipeName, SidSourceName(_sidSource));
    return S_OK;
}

void FrameFeed::Stop() {
    if (!_thread) return;
    SetEvent(_stop);
    WaitForSingleObject(_thread, INFINITE);
    CloseHandle(_thread);
    _thread = nullptr;
    Publish(nullptr, false);
    Trace(L"feed stopped");
}

FrameBuffer FrameFeed::Latest() {
    SrwGuard g(_lock);
    return _latest;   // shared_ptr copy: no allocation, cannot throw
}

bool FrameFeed::Connected() {
    SrwGuard g(_lock);
    return _connected;
}

void FrameFeed::Publish(FrameBuffer frame, bool connected) {
    FrameBuffer old;
    {
        SrwGuard g(_lock);
        old.swap(_latest);
        _latest = std::move(frame);
        _connected = connected;
    }
    // old is released outside the lock
}

DWORD WINAPI FrameFeed::ThreadProc(void* self) {
    static_cast<FrameFeed*>(self)->Run();
    return 0;
}

void FrameFeed::Run() {
    while (WaitForSingleObject(_stop, 0) != WAIT_OBJECT_0) {
        // SECURITY_IDENTIFICATION: the server may identify but never impersonate this process (LocalService in FrameServer).
        HANDLE pipe = CreateFileW(_pipeName, GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
                                  FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr);
        if (pipe != INVALID_HANDLE_VALUE) {
            // Verify who serves the pipe before sending anything (name squatting, other users' FoldLink).
            wchar_t why[256] = {};
            if (!VerifyPipeServer(pipe, _sid, _sidSource == SidSource::ProcessUser, why, ARRAYSIZE(why))) {
                Trace(L"feed: rejected pipe server: %s", why);
                CloseHandle(pipe);
                if (WaitForSingleObject(_stop, kReconnectMs) == WAIT_OBJECT_0) break;
                continue;
            }
            Trace(L"feed connected");
            Session(pipe);
            CloseHandle(pipe);
            Publish(nullptr, false);   // back to the slate
            Trace(L"feed disconnected");
        }
        // Not found, busy, access denied (AppContainer readers), dropped or malformed: retry in about a second.
        if (WaitForSingleObject(_stop, kReconnectMs) == WAIT_OBJECT_0) break;
    }
}

// Reads or writes exactly `bytes`. Returns false on error, disconnect or stop.
bool FrameFeed::Transfer(HANDLE pipe, bool write, void* data, DWORD bytes) {
    auto p = static_cast<uint8_t*>(data);
    while (bytes) {
        OVERLAPPED ov = {};
        ov.hEvent = _ioEvent;
        ResetEvent(_ioEvent);
        BOOL ok = write ? WriteFile(pipe, p, bytes, nullptr, &ov) : ReadFile(pipe, p, bytes, nullptr, &ov);
        if (!ok && GetLastError() != ERROR_IO_PENDING && GetLastError() != ERROR_MORE_DATA) return false;
        HANDLE waits[2] = { _ioEvent, _stop };
        DWORD w = WaitForMultipleObjects(2, waits, FALSE, INFINITE);
        DWORD done = 0;
        if (w != WAIT_OBJECT_0) {
            CancelIoEx(pipe, &ov);
            GetOverlappedResult(pipe, &ov, &done, TRUE);   // wait for the cancel so `ov` and `p` stay valid
            return false;
        }
        if (!GetOverlappedResult(pipe, &ov, &done, FALSE) && GetLastError() != ERROR_MORE_DATA) return false;
        if (done == 0) return false;
        p += done;
        bytes -= done;
    }
    return true;
}

bool FrameFeed::Session(HANDLE pipe) {
    HelloMessage hello = { kHelloMagic, kProtocolVersion, _width, _height };
    if (!Transfer(pipe, true, &hello, sizeof(hello))) return false;

    const uint32_t expected = Nv12Bytes(_width, _height);
    FrameBuffer spare;
    for (;;) {
        FrameHeader h = {};
        if (!Transfer(pipe, false, &h, sizeof(h))) return false;
        if (h.magic != kFrameMagic || h.width != _width || h.height != _height || h.format != kFormatNV12 ||
            h.payloadBytes != expected) {
            Trace(L"feed: bad header (magic %08x %ux%u fmt %u bytes %u), dropping connection", h.magic, h.width,
                  h.height, h.format, h.payloadBytes);
            return false;
        }
        // Reuse the previous buffer when nobody else holds it any more.
        FrameBuffer buf;
        if (spare && spare.use_count() == 1) buf.swap(spare);
        spare.reset();
        if (!buf) {
            try {
                buf = std::make_shared<std::vector<uint8_t>>(expected);
            } catch (...) {
                return false;
            }
        }
        if (!Transfer(pipe, false, buf->data(), expected)) return false;
        FrameBuffer previous;
        {
            SrwGuard g(_lock);
            previous.swap(_latest);
            _latest = buf;
            _connected = true;
        }
        // Recycle the frame we just replaced (no longer reachable through _latest) if the stream is done with it.
        if (previous && previous.use_count() == 1) spare = std::move(previous);
    }
}

} // namespace foldlink
