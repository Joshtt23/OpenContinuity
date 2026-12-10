#include "MediaTypes.h"
#include <string.h>

namespace foldlink {

const TypeInfo kMediaTypes[kMediaTypeCount] = {
    { &MFVideoFormat_NV12, 1920, 1080 },
    { &MFVideoFormat_NV12, 1280, 720 },
    { &MFVideoFormat_YUY2, 1920, 1080 },
};

HRESULT CreateMediaType(DWORD index, IMFMediaType** out) {
    if (!out) return E_POINTER;
    *out = nullptr;
    if (index >= kMediaTypeCount) return MF_E_NO_MORE_TYPES;
    const TypeInfo& t = kMediaTypes[index];
    const bool nv12 = *t.subtype == MFVideoFormat_NV12;
    const UINT32 stride = nv12 ? t.width : t.width * 2;
    const UINT32 size = nv12 ? Nv12Bytes(t.width, t.height) : t.width * t.height * 2;

    ComPtr<IMFMediaType> type;
    HRESULT hr = MFCreateMediaType(&type);
    if (FAILED(hr)) return hr;
    hr = type->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    if (SUCCEEDED(hr)) hr = type->SetGUID(MF_MT_SUBTYPE, *t.subtype);
    if (SUCCEEDED(hr)) hr = MFSetAttributeSize(type.Get(), MF_MT_FRAME_SIZE, t.width, t.height);
    if (SUCCEEDED(hr)) hr = MFSetAttributeRatio(type.Get(), MF_MT_FRAME_RATE, 30, 1);
    if (SUCCEEDED(hr)) hr = MFSetAttributeRatio(type.Get(), MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
    if (SUCCEEDED(hr)) hr = type->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
    if (SUCCEEDED(hr)) hr = type->SetUINT32(MF_MT_ALL_SAMPLES_INDEPENDENT, TRUE);
    if (SUCCEEDED(hr)) hr = type->SetUINT32(MF_MT_FIXED_SIZE_SAMPLES, TRUE);
    if (SUCCEEDED(hr)) hr = type->SetUINT32(MF_MT_DEFAULT_STRIDE, stride);
    if (SUCCEEDED(hr)) hr = type->SetUINT32(MF_MT_SAMPLE_SIZE, size);
    if (SUCCEEDED(hr)) hr = type->SetUINT32(MF_MT_AVG_BITRATE, size * 8 * 30);
    // FoldLink converts with BT.709 limited range
    if (SUCCEEDED(hr)) hr = type->SetUINT32(MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709);
    if (SUCCEEDED(hr)) hr = type->SetUINT32(MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235);
    if (SUCCEEDED(hr)) hr = type->SetUINT32(MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709);
    if (SUCCEEDED(hr)) hr = type->SetUINT32(MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709);
    if (SUCCEEDED(hr)) *out = type.Detach();
    return hr;
}

bool IsSupportedType(const GUID& subtype, uint32_t width, uint32_t height) {
    for (const auto& t : kMediaTypes)
        if (*t.subtype == subtype && t.width == width && t.height == height) return true;
    return false;
}

void FillSlate(uint8_t* nv12, uint32_t w, uint32_t h) {
    memset(nv12, kSlateY, static_cast<size_t>(w) * h);
    // centred square, a quarter of the height, even-aligned
    uint32_t side = (h / 4) & ~1u;
    uint32_t x0 = ((w - side) / 2) & ~1u;
    uint32_t y0 = ((h - side) / 2) & ~1u;
    for (uint32_t y = y0; y < y0 + side; y++) memset(nv12 + static_cast<size_t>(y) * w + x0, kSlateMarkerY, side);
}

void CopyNv12(const uint8_t* src, uint32_t w, uint32_t h, uint8_t* dst, LONG pitch) {
    if (pitch == static_cast<LONG>(w)) {
        memcpy(dst, src, Nv12Bytes(w, h));
        return;
    }
    for (uint32_t y = 0; y < h; y++) memcpy(dst + static_cast<ptrdiff_t>(y) * pitch, src + static_cast<size_t>(y) * w, w);
    const uint8_t* srcUV = src + static_cast<size_t>(w) * h;
    uint8_t* dstUV = dst + static_cast<ptrdiff_t>(pitch) * h;
    for (uint32_t y = 0; y < h / 2; y++)
        memcpy(dstUV + static_cast<ptrdiff_t>(y) * pitch, srcUV + static_cast<size_t>(y) * w, w);
}

void Nv12ToYuy2(const uint8_t* src, uint32_t w, uint32_t h, uint8_t* dst, LONG pitch) {
    const uint8_t* srcUV = src + static_cast<size_t>(w) * h;
    for (uint32_t y = 0; y < h; y++) {
        const uint8_t* yRow = src + static_cast<size_t>(y) * w;
        const uint8_t* uvRow = srcUV + static_cast<size_t>(y / 2) * w;
        uint8_t* d = dst + static_cast<ptrdiff_t>(y) * pitch;
        for (uint32_t x = 0; x < w; x += 2) {
            d[0] = yRow[x];
            d[1] = uvRow[x];       // U
            d[2] = yRow[x + 1];
            d[3] = uvRow[x + 1];   // V
            d += 4;
        }
    }
}

} // namespace foldlink
