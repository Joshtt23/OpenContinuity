#include "Activator.h"
#include "MediaSource.h"

namespace foldlink {

HRESULT Activator::Create(Activator** out) {
    if (!out) return E_POINTER;
    *out = nullptr;
    auto a = new (std::nothrow) Activator();
    if (!a) return E_OUTOFMEMORY;
    HRESULT hr = MFCreateAttributes(&a->_a, 4);
    if (FAILED(hr)) {
        a->Release();
        return hr;
    }
    *out = a;
    return S_OK;
}

Activator::Activator() { ObjectCreated(); }
Activator::~Activator() { ObjectDestroyed(); }

STDMETHODIMP Activator::QueryInterface(REFIID riid, void** ppv) {
    if (!ppv) return E_POINTER;
    if (riid == __uuidof(IUnknown) || riid == __uuidof(IMFAttributes) || riid == __uuidof(IMFActivate)) {
        *ppv = static_cast<IMFActivate*>(this);
        AddRef();
        return S_OK;
    }
    *ppv = nullptr;
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) Activator::AddRef() { return InterlockedIncrement(&_refs); }

STDMETHODIMP_(ULONG) Activator::Release() {
    ULONG n = InterlockedDecrement(&_refs);
    if (n == 0) delete this;
    return n;
}

STDMETHODIMP Activator::ActivateObject(REFIID riid, void** ppv) {
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    SrwGuard g(_lock);
    DWORD ch = 0;
    if (_source && _source->GetCharacteristics(&ch) == MF_E_SHUTDOWN) _source.Reset();   // recreate after Shutdown
    if (!_source) {
        MediaSource* source = nullptr;
        HRESULT hr = MediaSource::Create(_a.Get(), &source);
        if (FAILED(hr)) return hr;
        _source.Attach(static_cast<IMFMediaSourceEx*>(source));
    }
    return _source->QueryInterface(riid, ppv);
}

STDMETHODIMP Activator::ShutdownObject() {
    ComPtr<IMFMediaSourceEx> source;
    {
        SrwGuard g(_lock);
        source.Swap(_source);
    }
    if (source) source->Shutdown();
    return S_OK;
}

STDMETHODIMP Activator::DetachObject() {
    SrwGuard g(_lock);
    _source.Reset();
    return S_OK;
}

} // namespace foldlink
