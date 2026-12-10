#include "MediaStream.h"
#include "MediaSource.h"
#include "MediaTypes.h"

namespace foldlink {

HRESULT MediaStream::Create(MediaSource* source, MediaStream** out) {
    if (!out) return E_POINTER;
    *out = nullptr;
    auto s = new (std::nothrow) MediaStream();
    if (!s) return E_OUTOFMEMORY;
    HRESULT hr = s->Initialize(source);
    if (FAILED(hr)) {
        s->Shutdown();
        s->Release();
        return hr;
    }
    *out = s;
    return S_OK;
}

MediaStream::MediaStream() { ObjectCreated(); }

MediaStream::~MediaStream() {
    Shutdown();
    if (_timer) CloseHandle(_timer);
    if (_wakeEvent) CloseHandle(_wakeEvent);
    ObjectDestroyed();
}

HRESULT MediaStream::Initialize(MediaSource* source) {
    if (!source) return E_INVALIDARG;
    _source = static_cast<IMFMediaSourceEx*>(source);

    _wakeEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    if (!_wakeEvent) return HRESULT_FROM_WIN32(GetLastError());
    // High-resolution timer keeps the 30 fps pacing tight without timeBeginPeriod; fall back to a normal one.
    _timer = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
    if (!_timer) _timer = CreateWaitableTimerExW(nullptr, nullptr, 0, TIMER_ALL_ACCESS);
    if (!_timer) return HRESULT_FROM_WIN32(GetLastError());

    HRESULT hr = MFCreateEventQueue(&_queue);
    if (FAILED(hr)) return hr;

    hr = MFCreateAttributes(&_attributes, 8);
    if (FAILED(hr)) return hr;
    _attributes->SetGUID(MF_DEVICESTREAM_STREAM_CATEGORY, PINNAME_VIDEO_CAPTURE);
    _attributes->SetUINT32(MF_DEVICESTREAM_STREAM_ID, kStreamId);
    _attributes->SetUINT32(MF_DEVICESTREAM_FRAMESERVER_SHARED, 1);
    _attributes->SetUINT32(MF_DEVICESTREAM_ATTRIBUTE_FRAMESOURCE_TYPES, MFFrameSourceTypes_Color);

    IMFMediaType* types[kMediaTypeCount] = {};
    for (DWORD i = 0; i < kMediaTypeCount && SUCCEEDED(hr); i++) hr = CreateMediaType(i, &types[i]);
    if (SUCCEEDED(hr)) hr = MFCreateStreamDescriptor(kStreamId, kMediaTypeCount, types, &_descriptor);
    if (SUCCEEDED(hr)) hr = _attributes->CopyAllItems(_descriptor.Get());
    if (SUCCEEDED(hr)) {
        ComPtr<IMFMediaTypeHandler> handler;
        hr = _descriptor->GetMediaTypeHandler(&handler);
        if (SUCCEEDED(hr)) hr = handler->SetCurrentMediaType(types[0]);   // NV12 1920x1080@30 is the default
    }
    for (auto t : types)
        if (t) t->Release();
    return hr;
}

// ---- IUnknown -------------------------------------------------------------------------------------------------

STDMETHODIMP MediaStream::QueryInterface(REFIID riid, void** ppv) {
    if (!ppv) return E_POINTER;
    if (riid == __uuidof(IUnknown) || riid == __uuidof(IMFMediaEventGenerator) || riid == __uuidof(IMFMediaStream) ||
        riid == __uuidof(IMFMediaStream2)) {
        *ppv = static_cast<IMFMediaStream2*>(this);
        AddRef();
        return S_OK;
    }
    *ppv = nullptr;
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) MediaStream::AddRef() { return InterlockedIncrement(&_refs); }

STDMETHODIMP_(ULONG) MediaStream::Release() {
    ULONG n = InterlockedDecrement(&_refs);
    if (n == 0) delete this;
    return n;
}

// ---- IMFMediaEventGenerator -------------------------------------------------------------------------------------

STDMETHODIMP MediaStream::GetEvent(DWORD flags, IMFMediaEvent** event) {
    ComPtr<IMFMediaEventQueue> q;
    {
        SrwGuard g(_lock);
        if (_shutdown) return MF_E_SHUTDOWN;
        q = _queue;
    }
    return q->GetEvent(flags, event);   // may block: never under our lock
}

STDMETHODIMP MediaStream::BeginGetEvent(IMFAsyncCallback* callback, IUnknown* state) {
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    return _queue->BeginGetEvent(callback, state);
}

STDMETHODIMP MediaStream::EndGetEvent(IMFAsyncResult* result, IMFMediaEvent** event) {
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    return _queue->EndGetEvent(result, event);
}

STDMETHODIMP MediaStream::QueueEvent(MediaEventType type, REFGUID ext, HRESULT status, const PROPVARIANT* value) {
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    return _queue->QueueEventParamVar(type, ext, status, value);
}

// ---- IMFMediaStream ---------------------------------------------------------------------------------------------

STDMETHODIMP MediaStream::GetMediaSource(IMFMediaSource** source) {
    if (!source) return E_POINTER;
    *source = nullptr;
    SrwGuard g(_lock);
    if (_shutdown || !_source) return MF_E_SHUTDOWN;
    return _source.CopyTo(source);
}

STDMETHODIMP MediaStream::GetStreamDescriptor(IMFStreamDescriptor** descriptor) {
    if (!descriptor) return E_POINTER;
    *descriptor = nullptr;
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    return _descriptor.CopyTo(descriptor);
}

STDMETHODIMP MediaStream::RequestSample(IUnknown* token) {
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    // PAUSED requests wait in the queue until the stream runs again
    if ((_state != MF_STREAM_STATE_RUNNING && _state != MF_STREAM_STATE_PAUSED) || !_thread) return MF_E_MEDIA_SOURCE_WRONGSTATE;
    if (_failed) return MF_E_INVALIDREQUEST;
    if (_pendingCount == kMaxPending) return MF_E_NOTACCEPTING;
    if (token) token->AddRef();
    _pending[(_pendingHead + _pendingCount) % kMaxPending] = token;
    _pendingCount++;
    SetEvent(_wakeEvent);
    return S_OK;
}

// ---- IMFMediaStream2 --------------------------------------------------------------------------------------------

STDMETHODIMP MediaStream::SetStreamState(MF_STREAM_STATE value) {
    SrwGuard control(_controlLock);
    {
        SrwGuard g(_lock);
        if (_shutdown) return MF_E_SHUTDOWN;
        if (_state == value) return S_OK;
    }
    switch (value) {
    case MF_STREAM_STATE_RUNNING: {
        HRESULT hr = StartMachinery();
        if (FAILED(hr)) return hr;
        SrwGuard g(_lock);
        _state = MF_STREAM_STATE_RUNNING;
        return S_OK;
    }
    case MF_STREAM_STATE_PAUSED: {
        SrwGuard g(_lock);
        if (_state != MF_STREAM_STATE_RUNNING) return MF_E_INVALID_STATE_TRANSITION;
        _state = MF_STREAM_STATE_PAUSED;   // keep the pipe connected; no samples are delivered while paused
        return S_OK;
    }
    case MF_STREAM_STATE_STOPPED:
        StopMachinery();
        {
            SrwGuard g(_lock);
            _state = MF_STREAM_STATE_STOPPED;
        }
        return S_OK;
    default:
        return MF_E_INVALID_STATE_TRANSITION;
    }
}

STDMETHODIMP MediaStream::GetStreamState(MF_STREAM_STATE* value) {
    if (!value) return E_POINTER;
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    *value = _state;
    return S_OK;
}

// ---- called by the source ---------------------------------------------------------------------------------------

HRESULT MediaStream::Start() {
    SrwGuard control(_controlLock);
    {
        SrwGuard g(_lock);
        if (_shutdown) return MF_E_SHUTDOWN;
    }
    HRESULT hr = StartMachinery();
    if (FAILED(hr)) return hr;
    SrwGuard g(_lock);
    _active = true;
    _state = MF_STREAM_STATE_RUNNING;
    PROPVARIANT t;
    PropVariantInit(&t);
    t.vt = VT_I8;
    t.hVal.QuadPart = MFGetSystemTime();
    return _queue->QueueEventParamVar(MEStreamStarted, GUID_NULL, S_OK, &t);
}

HRESULT MediaStream::Stop() {
    SrwGuard control(_controlLock);
    {
        SrwGuard g(_lock);
        if (_shutdown) return MF_E_SHUTDOWN;
    }
    StopMachinery();
    SrwGuard g(_lock);
    bool wasActive = _active;
    _active = false;
    _state = MF_STREAM_STATE_STOPPED;
    if (!wasActive) return S_OK;
    return _queue->QueueEventParamVar(MEStreamStopped, GUID_NULL, S_OK, nullptr);
}

void MediaStream::Shutdown() {
    SrwGuard control(_controlLock);
    StopMachinery();
    ComPtr<IMFMediaSource> source;
    ComPtr<IMFMediaEventQueue> queue;
    {
        SrwGuard g(_lock);
        if (_shutdown) return;
        _shutdown = true;
        _active = false;
        _state = MF_STREAM_STATE_STOPPED;
        source.Swap(_source);
        queue = _queue;
    }
    if (queue) queue->Shutdown();
    // `source` released here, outside our locks
}

void MediaStream::SetIdentity(SidSource source, const wchar_t* sid) {
    SrwGuard control(_controlLock);
    _feed.SetIdentity(source, sid);
}

bool MediaStream::IsActive() {
    SrwGuard g(_lock);
    return _active;
}

HRESULT MediaStream::GetAttributes(IMFAttributes** attributes) {
    if (!attributes) return E_POINTER;
    *attributes = nullptr;
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    return _attributes.CopyTo(attributes);
}

// ---- machinery (caller holds _controlLock, not _lock) ----------------------------------------------------------

HRESULT MediaStream::StartMachinery() {
    ComPtr<IMFMediaTypeHandler> handler;
    ComPtr<IMFMediaType> type;
    HRESULT hr = _descriptor->GetMediaTypeHandler(&handler);
    if (SUCCEEDED(hr)) hr = handler->GetCurrentMediaType(&type);
    if (FAILED(hr)) return hr;
    GUID subtype = GUID_NULL;
    UINT32 w = 0, h = 0;
    hr = type->GetGUID(MF_MT_SUBTYPE, &subtype);
    if (SUCCEEDED(hr)) hr = MFGetAttributeSize(type.Get(), MF_MT_FRAME_SIZE, &w, &h);
    if (FAILED(hr)) return hr;
    if (!IsSupportedType(subtype, w, h)) return MF_E_INVALIDMEDIATYPE;

    {
        SrwGuard g(_lock);
        if (_thread && (subtype != _subtype || w != _width || h != _height)) {
            // format changed while running: restart below
        } else if (_thread) {
            return S_OK;
        }
    }
    StopMachinery();

    {
        SrwGuard g(_lock);
        if (w != _width || h != _height || _slate.empty()) {
            try {
                _slate.assign(Nv12Bytes(w, h), kSlateUV);
            } catch (...) {
                return E_OUTOFMEMORY;
            }
            FillSlate(_slate.data(), w, h);
        }
        _subtype = subtype;
        _width = w;
        _height = h;
        _nextDue = 0;
        _quit = false;
        _failed = false;
    }
    hr = _feed.Start(w, h);
    if (FAILED(hr)) return hr;
    HANDLE thread = CreateThread(nullptr, 0, DeliveryThreadProc, this, 0, nullptr);
    if (!thread) {
        hr = HRESULT_FROM_WIN32(GetLastError());
        _feed.Stop();
        return hr;
    }
    SrwGuard g(_lock);
    _thread = thread;
    return S_OK;
}

void MediaStream::StopMachinery() {
    HANDLE thread;
    {
        SrwGuard g(_lock);
        thread = _thread;
        _thread = nullptr;
        _quit = true;
    }
    if (thread) {
        SetEvent(_wakeEvent);
        WaitForSingleObject(thread, INFINITE);
        CloseHandle(thread);
    }
    _feed.Stop();
    IUnknown* drop[kMaxPending];
    int n;
    {
        SrwGuard g(_lock);
        n = _pendingCount;
        for (int i = 0; i < n; i++) drop[i] = _pending[(_pendingHead + i) % kMaxPending];
        _pendingHead = 0;
        _pendingCount = 0;
    }
    for (int i = 0; i < n; i++)
        if (drop[i]) drop[i]->Release();
}

DWORD WINAPI MediaStream::DeliveryThreadProc(void* self) {
    static_cast<MediaStream*>(self)->DeliveryLoop();
    return 0;
}

void MediaStream::DeliveryLoop() {
    for (;;) {
        LONGLONG wait = -1;   // -1: until woken; >0: 100 ns until the next frame is due
        IUnknown* token = nullptr;
        bool deliver = false;
        {
            SrwGuard g(_lock);
            if (_quit) return;
            if (_pendingCount > 0 && _state == MF_STREAM_STATE_RUNNING && !_failed) {
                LONGLONG now = MFGetSystemTime();
                if (_nextDue != 0 && now < _nextDue) {
                    wait = _nextDue - now;
                } else {
                    // 30 fps clock; after a gap (no requests) restart it instead of bursting to catch up
                    if (_nextDue == 0 || now - _nextDue > kFrameDuration) _nextDue = now;
                    _nextDue += kFrameDuration;
                    token = _pending[_pendingHead];
                    _pending[_pendingHead] = nullptr;
                    _pendingHead = (_pendingHead + 1) % kMaxPending;
                    _pendingCount--;
                    deliver = true;
                    HRESULT hr = DeliverOneLocked(token);   // under _lock so no sample follows MEStreamStopped
                    if (FAILED(hr)) {
                        // one MEError, then stop delivering until the stream is restarted
                        Trace(L"deliver failed 0x%08x; stream stops delivering", hr);
                        _failed = true;
                        _queue->QueueEventParamVar(MEError, GUID_NULL, hr, nullptr);
                    }
                }
            }
        }
        if (deliver) {
            if (token) token->Release();
            continue;
        }
        if (wait > 0) {
            LARGE_INTEGER due;
            due.QuadPart = -wait;
            HANDLE handles[2] = { _wakeEvent, _timer };
            if (SetWaitableTimerEx(_timer, &due, 0, nullptr, nullptr, nullptr, 0))
                WaitForMultipleObjects(2, handles, FALSE, INFINITE);
            else
                WaitForSingleObject(_wakeEvent, static_cast<DWORD>(wait / 10000) + 1);
        } else {
            WaitForSingleObject(_wakeEvent, INFINITE);
        }
    }
}

HRESULT MediaStream::DeliverOneLocked(IUnknown* token) {
    FrameBuffer frame = _feed.Latest();
    const uint8_t* nv12 = (frame && frame->size() == Nv12Bytes(_width, _height)) ? frame->data() : _slate.data();
    ComPtr<IMFSample> sample;
    HRESULT hr = BuildSample(nv12, &sample);
    if (FAILED(hr)) return hr;
    sample->SetSampleTime(MFGetSystemTime());   // QPC-based
    sample->SetSampleDuration(kFrameDuration);
    sample->SetUINT32(MFSampleExtension_CleanPoint, 1);
    if (token) sample->SetUnknown(MFSampleExtension_Token, token);
    return _queue->QueueEventParamUnk(MEMediaSample, GUID_NULL, S_OK, sample.Get());
}

HRESULT MediaStream::BuildSample(const uint8_t* nv12, IMFSample** out) {
    ComPtr<IMFMediaBuffer> buffer;
    HRESULT hr = MFCreate2DMediaBuffer(_width, _height, _subtype.Data1, FALSE, &buffer);
    if (FAILED(hr)) return hr;
    ComPtr<IMF2DBuffer2> b2;
    hr = buffer.As(&b2);
    if (FAILED(hr)) return hr;
    BYTE* scan0 = nullptr;
    BYTE* start = nullptr;
    LONG pitch = 0;
    DWORD length = 0;
    hr = b2->Lock2DSize(MF2DBuffer_LockFlags_Write, &scan0, &pitch, &start, &length);
    if (FAILED(hr)) return hr;
    if (_subtype == MFVideoFormat_NV12)
        CopyNv12(nv12, _width, _height, scan0, pitch);
    else
        Nv12ToYuy2(nv12, _width, _height, scan0, pitch);
    b2->Unlock2D();
    DWORD contiguous = 0;
    hr = b2->GetContiguousLength(&contiguous);
    if (SUCCEEDED(hr)) hr = buffer->SetCurrentLength(contiguous);
    if (FAILED(hr)) return hr;
    ComPtr<IMFSample> sample;
    hr = MFCreateSample(&sample);
    if (SUCCEEDED(hr)) hr = sample->AddBuffer(buffer.Get());
    if (SUCCEEDED(hr)) *out = sample.Detach();
    return hr;
}

} // namespace foldlink
