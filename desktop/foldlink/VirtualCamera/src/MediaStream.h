// The single video stream (stream id 0, PINNAME_VIDEO_CAPTURE). Delivers one sample per RequestSample, paced by its
// own 30 fps QPC clock on a delivery thread, repeating the latest pipe frame or the slate.
#pragma once
#include "Common.h"
#include "FrameFeed.h"
#include <vector>

namespace foldlink {

class MediaSource;

class MediaStream final : public IMFMediaStream2 {
public:
    static HRESULT Create(MediaSource* source, MediaStream** out);

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;
    // IMFMediaEventGenerator
    STDMETHODIMP GetEvent(DWORD flags, IMFMediaEvent** event) override;
    STDMETHODIMP BeginGetEvent(IMFAsyncCallback* callback, IUnknown* state) override;
    STDMETHODIMP EndGetEvent(IMFAsyncResult* result, IMFMediaEvent** event) override;
    STDMETHODIMP QueueEvent(MediaEventType type, REFGUID ext, HRESULT status, const PROPVARIANT* value) override;
    // IMFMediaStream
    STDMETHODIMP GetMediaSource(IMFMediaSource** source) override;
    STDMETHODIMP GetStreamDescriptor(IMFStreamDescriptor** descriptor) override;
    STDMETHODIMP RequestSample(IUnknown* token) override;
    // IMFMediaStream2
    STDMETHODIMP SetStreamState(MF_STREAM_STATE value) override;
    STDMETHODIMP GetStreamState(MF_STREAM_STATE* value) override;

    // Called by the source (under no source lock that the stream ever takes).
    HRESULT Start();          // selected + started: queues MEStreamStarted
    HRESULT Stop();           // queues MEStreamStopped
    void Shutdown();
    bool IsActive();
    HRESULT GetAttributes(IMFAttributes** attributes);
    // Before the first Start: whose FoldLink pipe to use (see Identity.h).
    void SetIdentity(SidSource source, const wchar_t* sid);

    static constexpr DWORD kStreamId = 0;
    static constexpr LONGLONG kFrameDuration = 333333;   // 100 ns units, 30 fps

private:
    MediaStream();
    ~MediaStream();
    HRESULT Initialize(MediaSource* source);
    // Caller holds _controlLock (serialises Start/Stop/SetStreamState/Shutdown) but not _lock.
    HRESULT StartMachinery();   // reads the current type, starts the feed and the delivery thread
    void StopMachinery();       // stops both and drops pending requests
    HRESULT DeliverOneLocked(IUnknown* token);   // caller holds _lock
    HRESULT BuildSample(const uint8_t* nv12, IMFSample** out);
    static DWORD WINAPI DeliveryThreadProc(void* self);
    void DeliveryLoop();

    volatile LONG _refs = 1;
    SRWLOCK _controlLock = SRWLOCK_INIT;     // outer: state changes; never taken by the delivery thread
    SRWLOCK _lock = SRWLOCK_INIT;            // inner: fields below
    // Strong reference back to the source. Source and stream reference each other; IMFMediaSource::Shutdown (which
    // MF requires of every host) breaks the cycle by calling our Shutdown, which releases this.
    ComPtr<IMFMediaSource> _source;
    ComPtr<IMFMediaEventQueue> _queue;
    ComPtr<IMFStreamDescriptor> _descriptor;
    ComPtr<IMFAttributes> _attributes;
    MF_STREAM_STATE _state = MF_STREAM_STATE_STOPPED;
    bool _active = false;                    // selected and started by the source
    bool _shutdown = false;

    // Format chosen at start.
    GUID _subtype = GUID_NULL;
    uint32_t _width = 0;
    uint32_t _height = 0;
    std::vector<uint8_t> _slate;             // NV12 slate for _width x _height

    // Delivery.
    HANDLE _thread = nullptr;
    HANDLE _wakeEvent = nullptr;             // auto-reset: new request, stop
    HANDLE _timer = nullptr;                 // waitable timer for the 30 fps clock
    bool _quit = false;
    static constexpr int kMaxPending = 64;
    IUnknown* _pending[kMaxPending] = {};    // tokens (may be null), AddRef'd
    int _pendingHead = 0;
    int _pendingCount = 0;
    LONGLONG _nextDue = 0;                   // MFGetSystemTime units
    bool _failed = false;                    // a delivery failed: one MEError sent, no more samples until restart

    FrameFeed _feed;
};

} // namespace foldlink
