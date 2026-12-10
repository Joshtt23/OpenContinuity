// IMFActivate handed to Frame Server: it may set attributes, then calls ActivateObject to get the media source.
#pragma once
#include "Common.h"

namespace foldlink {

class MediaSource;

class Activator final : public IMFActivate {
public:
    static HRESULT Create(Activator** out);

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // IMFAttributes (delegated to an internal store)
    STDMETHODIMP GetItem(REFGUID k, PROPVARIANT* v) override { return _a->GetItem(k, v); }
    STDMETHODIMP GetItemType(REFGUID k, MF_ATTRIBUTE_TYPE* t) override { return _a->GetItemType(k, t); }
    STDMETHODIMP CompareItem(REFGUID k, REFPROPVARIANT v, BOOL* r) override { return _a->CompareItem(k, v, r); }
    STDMETHODIMP Compare(IMFAttributes* o, MF_ATTRIBUTES_MATCH_TYPE m, BOOL* r) override { return _a->Compare(o, m, r); }
    STDMETHODIMP GetUINT32(REFGUID k, UINT32* v) override { return _a->GetUINT32(k, v); }
    STDMETHODIMP GetUINT64(REFGUID k, UINT64* v) override { return _a->GetUINT64(k, v); }
    STDMETHODIMP GetDouble(REFGUID k, double* v) override { return _a->GetDouble(k, v); }
    STDMETHODIMP GetGUID(REFGUID k, GUID* v) override { return _a->GetGUID(k, v); }
    STDMETHODIMP GetStringLength(REFGUID k, UINT32* n) override { return _a->GetStringLength(k, n); }
    STDMETHODIMP GetString(REFGUID k, LPWSTR s, UINT32 n, UINT32* l) override { return _a->GetString(k, s, n, l); }
    STDMETHODIMP GetAllocatedString(REFGUID k, LPWSTR* s, UINT32* l) override { return _a->GetAllocatedString(k, s, l); }
    STDMETHODIMP GetBlobSize(REFGUID k, UINT32* n) override { return _a->GetBlobSize(k, n); }
    STDMETHODIMP GetBlob(REFGUID k, UINT8* b, UINT32 n, UINT32* l) override { return _a->GetBlob(k, b, n, l); }
    STDMETHODIMP GetAllocatedBlob(REFGUID k, UINT8** b, UINT32* l) override { return _a->GetAllocatedBlob(k, b, l); }
    STDMETHODIMP GetUnknown(REFGUID k, REFIID r, LPVOID* p) override { return _a->GetUnknown(k, r, p); }
    STDMETHODIMP SetItem(REFGUID k, REFPROPVARIANT v) override { return _a->SetItem(k, v); }
    STDMETHODIMP DeleteItem(REFGUID k) override { return _a->DeleteItem(k); }
    STDMETHODIMP DeleteAllItems() override { return _a->DeleteAllItems(); }
    STDMETHODIMP SetUINT32(REFGUID k, UINT32 v) override { return _a->SetUINT32(k, v); }
    STDMETHODIMP SetUINT64(REFGUID k, UINT64 v) override { return _a->SetUINT64(k, v); }
    STDMETHODIMP SetDouble(REFGUID k, double v) override { return _a->SetDouble(k, v); }
    STDMETHODIMP SetGUID(REFGUID k, REFGUID v) override { return _a->SetGUID(k, v); }
    STDMETHODIMP SetString(REFGUID k, LPCWSTR v) override { return _a->SetString(k, v); }
    STDMETHODIMP SetBlob(REFGUID k, const UINT8* b, UINT32 n) override { return _a->SetBlob(k, b, n); }
    STDMETHODIMP SetUnknown(REFGUID k, IUnknown* p) override { return _a->SetUnknown(k, p); }
    STDMETHODIMP LockStore() override { return _a->LockStore(); }
    STDMETHODIMP UnlockStore() override { return _a->UnlockStore(); }
    STDMETHODIMP GetCount(UINT32* n) override { return _a->GetCount(n); }
    STDMETHODIMP GetItemByIndex(UINT32 i, GUID* k, PROPVARIANT* v) override { return _a->GetItemByIndex(i, k, v); }
    STDMETHODIMP CopyAllItems(IMFAttributes* d) override { return _a->CopyAllItems(d); }

    // IMFActivate
    STDMETHODIMP ActivateObject(REFIID riid, void** ppv) override;
    STDMETHODIMP ShutdownObject() override;   // shuts the source down and forgets it
    STDMETHODIMP DetachObject() override;     // forgets the source (the caller owns its shutdown)

private:
    Activator();
    ~Activator();

    volatile LONG _refs = 1;
    SRWLOCK _lock = SRWLOCK_INIT;
    ComPtr<IMFAttributes> _a;
    ComPtr<IMFMediaSourceEx> _source;   // created once on first ActivateObject
};

} // namespace foldlink
