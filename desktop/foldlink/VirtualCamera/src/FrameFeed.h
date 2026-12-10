// FrameFeed: the webcam pipe client. Connects to FoldLink's pipe on a worker thread, sends the hello, reads FLVF
// frames and keeps only the latest one. Reconnects about every second while started. Never throws.
#pragma once
#include "Common.h"
#include "Identity.h"
#include <memory>
#include <vector>

namespace foldlink {

using FrameBuffer = std::shared_ptr<std::vector<uint8_t>>;

class FrameFeed {
public:
    FrameFeed();
    ~FrameFeed();
    FrameFeed(const FrameFeed&) = delete;
    FrameFeed& operator=(const FrameFeed&) = delete;

    // Whose FoldLink to connect to (from ResolveUserSid). Call before Start; no I/O. None -> never connects (slate).
    void SetIdentity(SidSource source, const wchar_t* sid);
    // Starts (or restarts, if the size changed) the worker for frames of width x height. Cheap if already running.
    HRESULT Start(uint32_t width, uint32_t height);
    // Stops the worker and closes the pipe. Blocks until the worker has exited (cancels pending I/O).
    void Stop();
    // Latest NV12 frame (exactly Nv12Bytes(w, h) bytes) or null when not connected / nothing received yet.
    FrameBuffer Latest();
    bool Connected();

private:
    static DWORD WINAPI ThreadProc(void* self);
    void Run();
    bool Session(HANDLE pipe);
    bool Transfer(HANDLE pipe, bool write, void* data, DWORD bytes);
    void Publish(FrameBuffer frame, bool connected);

    SRWLOCK _lock = SRWLOCK_INIT;
    HANDLE _thread = nullptr;
    HANDLE _stop = nullptr;      // manual-reset
    HANDLE _ioEvent = nullptr;   // manual-reset, used for overlapped I/O on the worker
    uint32_t _width = 0;
    uint32_t _height = 0;
    wchar_t _pipeName[256] = {};
    SidSource _sidSource = SidSource::None;
    wchar_t _sid[kSidChars] = {};
    FrameBuffer _latest;         // guarded by _lock
    bool _connected = false;     // guarded by _lock
};

} // namespace foldlink
