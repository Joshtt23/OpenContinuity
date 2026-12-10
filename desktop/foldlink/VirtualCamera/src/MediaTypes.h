// Offered media types and the pixel helpers (slate, NV12 copy, NV12 -> YUY2).
#pragma once
#include "Common.h"

namespace foldlink {

struct TypeInfo {
    const GUID* subtype;
    uint32_t width;
    uint32_t height;
};

// Index 0 is the default (first) type.
constexpr DWORD kMediaTypeCount = 3;
extern const TypeInfo kMediaTypes[kMediaTypeCount];

HRESULT CreateMediaType(DWORD index, IMFMediaType** out);
bool IsSupportedType(const GUID& subtype, uint32_t width, uint32_t height);

// dst must hold Nv12Bytes(w, h); UV must already be kSlateUV (only Y is written).
void FillSlate(uint8_t* nv12, uint32_t w, uint32_t h);
// Copies a packed NV12 frame into a pitched NV12 buffer (UV plane at dst + pitch * h).
void CopyNv12(const uint8_t* src, uint32_t w, uint32_t h, uint8_t* dst, LONG pitch);
// Converts a packed NV12 frame into a pitched YUY2 buffer (Y0 U Y1 V).
void Nv12ToYuy2(const uint8_t* src, uint32_t w, uint32_t h, uint8_t* dst, LONG pitch);

} // namespace foldlink
