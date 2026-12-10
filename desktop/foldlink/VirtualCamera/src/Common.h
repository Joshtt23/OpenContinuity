// FoldLink virtual camera media source (CustomGalaxy).
// Structure follows smourier/VCamSample (MIT, https://github.com/smourier/VCamSample): activator -> media source ->
// one IMFMediaStream2, IKsControl that exposes nothing. The code here is our own.
#pragma once
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mferror.h>
#include <mfobjects.h>
#include <ks.h>
#include <ksproxy.h>
#include <ksmedia.h>
#include <wrl/client.h>
#include <new>
#include <stdint.h>
#include "Protocol.h"

using Microsoft::WRL::ComPtr;

extern "C" const CLSID CLSID_FoldLinkCamera;

namespace foldlink {

// Live COM objects + server locks (DllCanUnloadNow).
extern volatile LONG g_objects;
extern HMODULE g_module;
inline void ObjectCreated() { InterlockedIncrement(&g_objects); }
inline void ObjectDestroyed() { InterlockedDecrement(&g_objects); }

// Small SRW lock guard (no exceptions).
class SrwGuard {
public:
    explicit SrwGuard(SRWLOCK& l) : _l(l) { AcquireSRWLockExclusive(&_l); }
    ~SrwGuard() { ReleaseSRWLockExclusive(&_l); }
    SrwGuard(const SrwGuard&) = delete;
    SrwGuard& operator=(const SrwGuard&) = delete;
private:
    SRWLOCK& _l;
};

// Debug trace (OutputDebugString; visible with DebugView / a debugger attached to FrameServer's svchost).
void Trace(const wchar_t* fmt, ...);

} // namespace foldlink
