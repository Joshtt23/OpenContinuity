// The custom media source Frame Server loads for the "Fold Camera" virtual camera.
#pragma once
#include "Common.h"

namespace foldlink {

class MediaStream;

class MediaSource final : public IMFMediaSourceEx, public IMFGetService, public IKsControl {
public:
    // attributes: optional (from the activator); copied.
    static HRESULT Create(IMFAttributes* attributes, MediaSource** out);

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;
    // IMFMediaEventGenerator
    STDMETHODIMP GetEvent(DWORD flags, IMFMediaEvent** event) override;
    STDMETHODIMP BeginGetEvent(IMFAsyncCallback* callback, IUnknown* state) override;
    STDMETHODIMP EndGetEvent(IMFAsyncResult* result, IMFMediaEvent** event) override;
    STDMETHODIMP QueueEvent(MediaEventType type, REFGUID ext, HRESULT status, const PROPVARIANT* value) override;
    // IMFMediaSource
    STDMETHODIMP GetCharacteristics(DWORD* characteristics) override;
    STDMETHODIMP CreatePresentationDescriptor(IMFPresentationDescriptor** descriptor) override;
    STDMETHODIMP Start(IMFPresentationDescriptor* descriptor, const GUID* timeFormat, const PROPVARIANT* startPosition) override;
    STDMETHODIMP Stop() override;
    STDMETHODIMP Pause() override;
    STDMETHODIMP Shutdown() override;
    // IMFMediaSourceEx
    STDMETHODIMP GetSourceAttributes(IMFAttributes** attributes) override;
    STDMETHODIMP GetStreamAttributes(DWORD streamId, IMFAttributes** attributes) override;
    STDMETHODIMP SetD3DManager(IUnknown* manager) override;
    // IMFGetService
    STDMETHODIMP GetService(REFGUID service, REFIID riid, void** ppv) override;
    // IKsControl
    STDMETHODIMP KsProperty(PKSPROPERTY property, ULONG propertyLength, LPVOID data, ULONG dataLength, ULONG* returned) override;
    STDMETHODIMP KsMethod(PKSMETHOD method, ULONG methodLength, LPVOID data, ULONG dataLength, ULONG* returned) override;
    STDMETHODIMP KsEvent(PKSEVENT event, ULONG eventLength, LPVOID data, ULONG dataLength, ULONG* returned) override;

private:
    MediaSource();
    ~MediaSource();
    HRESULT Initialize(IMFAttributes* attributes);

    volatile LONG _refs = 1;
    SRWLOCK _controlLock = SRWLOCK_INIT;   // serialises Start/Stop/Shutdown
    SRWLOCK _lock = SRWLOCK_INIT;
    bool _mfStarted = false;
    bool _shutdown = false;
    ComPtr<IMFMediaEventQueue> _queue;
    ComPtr<IMFAttributes> _attributes;
    ComPtr<IMFPresentationDescriptor> _descriptor;
    ComPtr<IUnknown> _d3dManager;           // kept, unused: samples are system memory
    // Strong reference; the stream holds one on us too. Shutdown breaks the cycle (stream->Shutdown, then Release).
    MediaStream* _stream = nullptr;
};

} // namespace foldlink
