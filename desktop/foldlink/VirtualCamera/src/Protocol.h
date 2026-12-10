// FoldLink virtual camera: shared constants and the webcam pipe protocol.
// Shared by the media source DLL and the self-test (the test implements the server side).
// FoldLink (desktop/foldlink/FoldLink, CameraFeature.cs) is the real pipe server; keep these in step with it.
#pragma once
#include <windows.h>
#include <stdint.h>

namespace foldlink {

// Media source CLSID (shared with FoldLink's MFCreateVirtualCamera call): {50E90EC3-0E31-4D67-A26F-EACA7E70CE67}
// The value is defined once in dllmain.cpp (CLSID_FoldLinkCamera).
constexpr wchar_t kClsidString[] = L"{50E90EC3-0E31-4D67-A26F-EACA7E70CE67}";
constexpr wchar_t kFriendlyName[] = L"FoldLink Camera Media Source";

// Webcam pipe. FoldLink = server, this DLL = client. The real name is per user:
//   \\.\pipe\CustomGalaxy.FoldLink.VCam.<user SID string>      e.g. ...VCam.S-1-5-21-111-222-333-1001
// The pipe's OWNER must be that SID (FoldLink sets it explicitly), and the client checks it before sending the hello.
constexpr wchar_t kPipeBaseName[] = L"\\\\.\\pipe\\CustomGalaxy.FoldLink.VCam";

// How the source learns whose FoldLink to talk to (read when the source is created, no I/O):
// 1) attribute kAttrUserSid (string) on the activator: FoldLink calls IMFVirtualCamera::SetString(kAttrUserSid, sid)
//    before Start (IMFVirtualCamera is an IMFAttributes; Microsoft's Windows-Camera VirtualCamera sample passes its
//    VCAM_DEVICE_INFO to its media source the same way);
// 2) registry value kRegUserSid in the camera's device interface key, written by
//    IMFVirtualCamera::AddRegistryEntry(L"FoldLinkUserSid", nullptr, REG_SZ, ...); read (read-only) only if the
//    activator carries MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK;
// 3) neither (e.g. a reader app that loads the DLL itself): the loading process's own user SID, unless that is a
//    service account (then: no connection, slate); the server must then also be an image named FoldLink.exe.
// {AC454080-D706-4551-AD52-99A40CF95A9B}
constexpr GUID kAttrUserSid = { 0xac454080, 0xd706, 0x4551, { 0xad, 0x52, 0x99, 0xa4, 0x0c, 0xf9, 0x5a, 0x9b } };
constexpr wchar_t kRegUserSid[] = L"FoldLinkUserSid";
constexpr wchar_t kServerImageName[] = L"FoldLink.exe";

// Self-test only: if this environment variable is set in the loading process AND starts with kTestPipePrefix, the
// DLL uses it instead of kPipeBaseName (the SID suffix and the owner checks still apply). Any other value is
// ignored, so the production pipe name cannot be redirected.
constexpr wchar_t kPipeEnvOverride[] = L"FOLDLINK_VCAM_PIPE";
constexpr wchar_t kTestPipePrefix[] = L"\\\\.\\pipe\\CustomGalaxy.FoldLink.VCam.SelfTest.";

constexpr uint32_t kHelloMagic = 0x43564C46;   // "FLVC" little-endian
constexpr uint32_t kFrameMagic = 0x46564C46;   // "FLVF" little-endian
constexpr uint32_t kProtocolVersion = 1;
constexpr uint32_t kFormatNV12 = 1;
constexpr uint32_t kFlagPlaceholder = 1;       // bit0: placeholder frame (no phone)

#pragma pack(push, 1)
// Client -> server, 16 bytes, sent once right after connecting.
struct HelloMessage {
    uint32_t magic;     // kHelloMagic
    uint32_t version;   // kProtocolVersion
    uint32_t width;     // media type the app chose
    uint32_t height;
};
// Server -> client, 32 bytes, followed by payloadBytes of NV12 (Y plane w*h, then interleaved UV w*h/2).
struct FrameHeader {
    uint32_t magic;         // kFrameMagic
    uint32_t width;         // must equal the hello's width
    uint32_t height;        // must equal the hello's height
    uint32_t format;        // kFormatNV12
    uint32_t payloadBytes;  // must equal width*height*3/2
    uint64_t reserved;      // 0
    uint32_t flags;         // kFlagPlaceholder
};
#pragma pack(pop)
static_assert(sizeof(HelloMessage) == 16, "hello is 16 bytes");
static_assert(sizeof(FrameHeader) == 32, "frame header is 32 bytes");

inline uint32_t Nv12Bytes(uint32_t w, uint32_t h) { return w * h * 3 / 2; }

// Slate frame (no pipe / no phone): dark grey with a lighter centred square. Values are BT.709 limited range.
constexpr uint8_t kSlateY = 40;
constexpr uint8_t kSlateMarkerY = 96;
constexpr uint8_t kSlateUV = 128;

} // namespace foldlink
