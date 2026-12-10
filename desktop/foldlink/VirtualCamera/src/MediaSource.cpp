#include "MediaSource.h"
#include "MediaStream.h"
#include "Identity.h"

namespace foldlink {

HRESULT MediaSource::Create(IMFAttributes* attributes, MediaSource** out) {
    if (!out) return E_POINTER;
    *out = nullptr;
    auto s = new (std::nothrow) MediaSource();
    if (!s) return E_OUTOFMEMORY;
    HRESULT hr = s->Initialize(attributes);
    if (FAILED(hr)) {
        s->Shutdown();
        s->Release();
        return hr;
    }
    *out = s;
    return S_OK;
}

MediaSource::MediaSource() { ObjectCreated(); }

MediaSource::~MediaSource() {
    Shutdown();
    if (_mfStarted) MFShutdown();
    ObjectDestroyed();
}

// Light work only: the pipe is opened in Start, never here.
HRESULT MediaSource::Initialize(IMFAttributes* attributes) {
    HRESULT hr = MFStartup(MF_VERSION, MFSTARTUP_LITE);   // reference-counted; the host normally started MF already
    if (FAILED(hr)) return hr;
    _mfStarted = true;

    hr = MFCreateAttributes(&_attributes, 4);
    if (FAILED(hr)) return hr;
    if (attributes) {
        hr = attributes->CopyAllItems(_attributes.Get());
        if (FAILED(hr)) return hr;
    }

    // One "legacy" sensor profile (<= 30 fps). Optional: a failure here does not stop the camera.
    {
        ComPtr<IMFSensorProfileCollection> collection;
        ComPtr<IMFSensorProfile> profile;
        if (SUCCEEDED(MFCreateSensorProfileCollection(&collection)) &&
            SUCCEEDED(MFCreateSensorProfile(KSCAMERAPROFILE_Legacy, 0, nullptr, &profile)) &&
            SUCCEEDED(profile->AddProfileFilter(MediaStream::kStreamId, L"((RES==;FRT<=30,1;SUT==))")) &&
            SUCCEEDED(collection->AddProfile(profile.Get()))) {
            _attributes->SetUnknown(MF_DEVICEMFT_SENSORPROFILE_COLLECTION, collection.Get());
        }
    }

    hr = MFCreateEventQueue(&_queue);
    if (FAILED(hr)) return hr;
    hr = MediaStream::Create(this, &_stream);
    if (FAILED(hr)) return hr;

    // Whose FoldLink feeds this camera: activator attribute, device-interface registry, or the process user.
    wchar_t sid[kSidChars] = {};
    SidSource from = ResolveUserSid(_attributes.Get(), sid);
    Trace(L"source: user SID from %s: %s", SidSourceName(from), from == SidSource::None ? L"-" : sid);
    _stream->SetIdentity(from, sid);

    ComPtr<IMFStreamDescriptor> sd;
    hr = _stream->GetStreamDescriptor(&sd);
    if (FAILED(hr)) return hr;
    IMFStreamDescriptor* sds[] = { sd.Get() };
    hr = MFCreatePresentationDescriptor(1, sds, &_descriptor);
    if (FAILED(hr)) return hr;
    return _descriptor->SelectStream(0);
}

// ---- IUnknown -------------------------------------------------------------------------------------------------

STDMETHODIMP MediaSource::QueryInterface(REFIID riid, void** ppv) {
    if (!ppv) return E_POINTER;
    if (riid == __uuidof(IUnknown) || riid == __uuidof(IMFMediaEventGenerator) || riid == __uuidof(IMFMediaSource) ||
        riid == __uuidof(IMFMediaSourceEx)) {
        *ppv = static_cast<IMFMediaSourceEx*>(this);
    } else if (riid == __uuidof(IMFGetService)) {
        *ppv = static_cast<IMFGetService*>(this);
    } else if (riid == __uuidof(IKsControl)) {
        *ppv = static_cast<IKsControl*>(this);
    } else {
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    AddRef();
    return S_OK;
}

STDMETHODIMP_(ULONG) MediaSource::AddRef() { return InterlockedIncrement(&_refs); }

STDMETHODIMP_(ULONG) MediaSource::Release() {
    ULONG n = InterlockedDecrement(&_refs);
    if (n == 0) delete this;
    return n;
}

// ---- IMFMediaEventGenerator -------------------------------------------------------------------------------------

STDMETHODIMP MediaSource::GetEvent(DWORD flags, IMFMediaEvent** event) {
    ComPtr<IMFMediaEventQueue> q;
    {
        SrwGuard g(_lock);
        if (_shutdown) return MF_E_SHUTDOWN;
        q = _queue;
    }
    return q->GetEvent(flags, event);
}

STDMETHODIMP MediaSource::BeginGetEvent(IMFAsyncCallback* callback, IUnknown* state) {
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    return _queue->BeginGetEvent(callback, state);
}

STDMETHODIMP MediaSource::EndGetEvent(IMFAsyncResult* result, IMFMediaEvent** event) {
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    return _queue->EndGetEvent(result, event);
}

STDMETHODIMP MediaSource::QueueEvent(MediaEventType type, REFGUID ext, HRESULT status, const PROPVARIANT* value) {
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    return _queue->QueueEventParamVar(type, ext, status, value);
}

// ---- IMFMediaSource ---------------------------------------------------------------------------------------------

STDMETHODIMP MediaSource::GetCharacteristics(DWORD* characteristics) {
    if (!characteristics) return E_POINTER;
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    *characteristics = MFMEDIASOURCE_IS_LIVE;
    return S_OK;
}

STDMETHODIMP MediaSource::CreatePresentationDescriptor(IMFPresentationDescriptor** descriptor) {
    if (!descriptor) return E_POINTER;
    *descriptor = nullptr;
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    return _descriptor->Clone(descriptor);
}

STDMETHODIMP MediaSource::Start(IMFPresentationDescriptor* descriptor, const GUID* timeFormat, const PROPVARIANT* startPosition) {
    if (!descriptor) return E_INVALIDARG;
    if (timeFormat && *timeFormat != GUID_NULL) return MF_E_UNSUPPORTED_TIME_FORMAT;
    if (startPosition && startPosition->vt != VT_EMPTY && startPosition->vt != VT_I8) return MF_E_UNSUPPORTED_TIME_FORMAT;

    SrwGuard control(_controlLock);
    MediaStream* stream;
    ComPtr<IMFMediaEventQueue> queue;
    {
        SrwGuard g(_lock);
        if (_shutdown) return MF_E_SHUTDOWN;
        stream = _stream;
        queue = _queue;
    }

    DWORD count = 0;
    HRESULT hr = descriptor->GetStreamDescriptorCount(&count);
    if (FAILED(hr)) return hr;
    if (count != 1) return E_INVALIDARG;
    BOOL selected = FALSE;
    ComPtr<IMFStreamDescriptor> sd;
    hr = descriptor->GetStreamDescriptorByIndex(0, &selected, &sd);
    if (FAILED(hr)) return hr;
    DWORD id = 0;
    hr = sd->GetStreamIdentifier(&id);
    if (FAILED(hr)) return hr;
    if (id != MediaStream::kStreamId) return E_INVALIDARG;

    if (selected) {
        bool wasActive = stream->IsActive();
        // Start the stream (pipe worker + delivery thread) first: on failure nothing has been announced.
        hr = stream->Start();
        if (FAILED(hr)) return hr;
        hr = queue->QueueEventParamUnk(wasActive ? MEUpdatedStream : MENewStream, GUID_NULL, S_OK,
                                       static_cast<IMFMediaStream2*>(stream));
        if (FAILED(hr)) {
            stream->Stop();
            return hr;
        }
        SrwGuard g(_lock);
        _descriptor->SelectStream(0);
    } else {
        if (stream->IsActive()) stream->Stop();
        SrwGuard g(_lock);
        _descriptor->DeselectStream(0);
    }

    PROPVARIANT t;
    PropVariantInit(&t);
    t.vt = VT_I8;
    t.hVal.QuadPart = MFGetSystemTime();
    return queue->QueueEventParamVar(MESourceStarted, GUID_NULL, S_OK, &t);
}

STDMETHODIMP MediaSource::Stop() {
    SrwGuard control(_controlLock);
    MediaStream* stream;
    ComPtr<IMFMediaEventQueue> queue;
    {
        SrwGuard g(_lock);
        if (_shutdown) return MF_E_SHUTDOWN;
        stream = _stream;
        queue = _queue;
    }
    HRESULT hr = stream->Stop();   // disconnects the pipe
    if (FAILED(hr)) return hr;
    return queue->QueueEventParamVar(MESourceStopped, GUID_NULL, S_OK, nullptr);
}

STDMETHODIMP MediaSource::Pause() {
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    return MF_E_INVALID_STATE_TRANSITION;   // live source: no pause
}

STDMETHODIMP MediaSource::Shutdown() {
    SrwGuard control(_controlLock);
    MediaStream* stream;
    ComPtr<IMFMediaEventQueue> queue;
    {
        SrwGuard g(_lock);
        if (_shutdown) return MF_E_SHUTDOWN;
        _shutdown = true;
        stream = _stream;
        _stream = nullptr;
        queue.Swap(_queue);
        _d3dManager.Reset();
    }
    if (stream) {
        stream->Shutdown();   // stops the pipe and the delivery thread, releases its reference on us
        stream->Release();
    }
    if (queue) queue->Shutdown();
    Trace(L"source shut down");
    return S_OK;
}

// ---- IMFMediaSourceEx -------------------------------------------------------------------------------------------

STDMETHODIMP MediaSource::GetSourceAttributes(IMFAttributes** attributes) {
    if (!attributes) return E_POINTER;
    *attributes = nullptr;
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    return _attributes.CopyTo(attributes);
}

STDMETHODIMP MediaSource::GetStreamAttributes(DWORD streamId, IMFAttributes** attributes) {
    if (!attributes) return E_POINTER;
    *attributes = nullptr;
    MediaStream* stream;
    {
        SrwGuard g(_lock);
        if (_shutdown) return MF_E_SHUTDOWN;
        if (streamId != MediaStream::kStreamId) return MF_E_INVALIDSTREAMNUMBER;
        stream = _stream;
        stream->AddRef();
    }
    HRESULT hr = stream->GetAttributes(attributes);
    stream->Release();
    return hr;
}

STDMETHODIMP MediaSource::SetD3DManager(IUnknown* manager) {
    SrwGuard g(_lock);
    if (_shutdown) return MF_E_SHUTDOWN;
    _d3dManager = manager;   // samples are system-memory 2D buffers; the manager is not needed
    return S_OK;
}

// ---- IMFGetService ----------------------------------------------------------------------------------------------

STDMETHODIMP MediaSource::GetService(REFGUID, REFIID, void** ppv) {
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    return MF_E_UNSUPPORTED_SERVICE;
}

// ---- IKsControl: no properties, methods or events ---------------------------------------------------------------

STDMETHODIMP MediaSource::KsProperty(PKSPROPERTY, ULONG, LPVOID, ULONG, ULONG* returned) {
    if (returned) *returned = 0;
    return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND);
}

STDMETHODIMP MediaSource::KsMethod(PKSMETHOD, ULONG, LPVOID, ULONG, ULONG* returned) {
    if (returned) *returned = 0;
    return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND);
}

STDMETHODIMP MediaSource::KsEvent(PKSEVENT, ULONG, LPVOID, ULONG, ULONG* returned) {
    if (returned) *returned = 0;
    return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND);
}

} // namespace foldlink
