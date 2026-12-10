// FoldLinkCamera.dll: in-proc COM server for the FoldLink virtual camera media source.
// Structure after smourier/VCamSample (MIT). DllRegisterServer is only ever run by install-virtual-camera.ps1 (admin).
#include "Common.h"
#include "Activator.h"
#include "MediaSource.h"
#include <stdarg.h>
#include <stdio.h>

extern "C" const CLSID CLSID_FoldLinkCamera = { 0x50e90ec3, 0x0e31, 0x4d67, { 0xa2, 0x6f, 0xea, 0xca, 0x7e, 0x70, 0xce, 0x67 } };

namespace foldlink {

volatile LONG g_objects = 0;
HMODULE g_module = nullptr;

void Trace(const wchar_t* fmt, ...) {
    wchar_t buf[512];
    int n = swprintf_s(buf, L"[FoldLinkCamera %lu] ", GetCurrentProcessId());
    if (n < 0) return;
    va_list args;
    va_start(args, fmt);
    _vsnwprintf_s(buf + n, ARRAYSIZE(buf) - n, _TRUNCATE, fmt, args);
    va_end(args);
    wcscat_s(buf, L"\n");
    OutputDebugStringW(buf);
}

namespace {

class ClassFactory final : public IClassFactory {
public:
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == __uuidof(IUnknown) || riid == __uuidof(IClassFactory)) {
            *ppv = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    // Static object: lifetime is the module's; LockServer counts instead.
    STDMETHODIMP_(ULONG) AddRef() override { return 2; }
    STDMETHODIMP_(ULONG) Release() override { return 1; }

    STDMETHODIMP CreateInstance(IUnknown* outer, REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        // Direct media source for hosts that ask for it (the self-test); otherwise the activator (Frame Server).
        if (riid == __uuidof(IMFMediaSource) || riid == __uuidof(IMFMediaSourceEx) || riid == __uuidof(IMFMediaEventGenerator)) {
            MediaSource* source = nullptr;
            HRESULT hr = MediaSource::Create(nullptr, &source);
            if (FAILED(hr)) return hr;
            hr = source->QueryInterface(riid, ppv);
            source->Release();
            return hr;
        }
        Activator* activator = nullptr;
        HRESULT hr = Activator::Create(&activator);
        if (FAILED(hr)) return hr;
        hr = activator->QueryInterface(riid, ppv);
        activator->Release();
        return hr;
    }
    STDMETHODIMP LockServer(BOOL lock) override {
        if (lock) ObjectCreated();
        else ObjectDestroyed();
        return S_OK;
    }
};

ClassFactory g_factory;

const wchar_t kClsidKey[] = L"SOFTWARE\\Classes\\CLSID\\{50E90EC3-0E31-4D67-A26F-EACA7E70CE67}";

HRESULT SetString(HKEY key, const wchar_t* name, const wchar_t* value) {
    LSTATUS s = RegSetValueExW(key, name, 0, REG_SZ, reinterpret_cast<const BYTE*>(value),
                               static_cast<DWORD>((wcslen(value) + 1) * sizeof(wchar_t)));
    return HRESULT_FROM_WIN32(s);
}

} // namespace
} // namespace foldlink

using namespace foldlink;

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = module;
        DisableThreadLibraryCalls(module);
    }
    return TRUE;
}

STDAPI DllGetClassObject(REFCLSID clsid, REFIID riid, LPVOID* ppv) {
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (clsid != CLSID_FoldLinkCamera) return CLASS_E_CLASSNOTAVAILABLE;
    return g_factory.QueryInterface(riid, ppv);
}

STDAPI DllCanUnloadNow() { return g_objects == 0 ? S_OK : S_FALSE; }

STDAPI DllRegisterServer() {
    wchar_t path[MAX_PATH];
    DWORD n = GetModuleFileNameW(g_module, path, ARRAYSIZE(path));
    if (n == 0 || n >= ARRAYSIZE(path)) return E_FAIL;

    HKEY clsidKey = nullptr;
    HRESULT hr = HRESULT_FROM_WIN32(RegCreateKeyExW(HKEY_LOCAL_MACHINE, kClsidKey, 0, nullptr, 0, KEY_WRITE, nullptr, &clsidKey, nullptr));
    if (FAILED(hr)) return hr;
    hr = SetString(clsidKey, nullptr, kFriendlyName);
    HKEY inproc = nullptr;
    if (SUCCEEDED(hr)) hr = HRESULT_FROM_WIN32(RegCreateKeyExW(clsidKey, L"InprocServer32", 0, nullptr, 0, KEY_WRITE, nullptr, &inproc, nullptr));
    if (SUCCEEDED(hr)) hr = SetString(inproc, nullptr, path);
    if (SUCCEEDED(hr)) hr = SetString(inproc, L"ThreadingModel", L"Both");
    if (inproc) RegCloseKey(inproc);
    RegCloseKey(clsidKey);
    return hr;
}

STDAPI DllUnregisterServer() {
    LSTATUS s = RegDeleteTreeW(HKEY_LOCAL_MACHINE, kClsidKey);
    if (s == ERROR_FILE_NOT_FOUND) return S_OK;
    return HRESULT_FROM_WIN32(s);
}
