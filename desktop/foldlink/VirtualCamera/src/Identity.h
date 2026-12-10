// Whose FoldLink may feed this camera: SID lookup and pipe-server verification (see Protocol.h).
#pragma once
#include "Common.h"

namespace foldlink {

constexpr size_t kSidChars = 192;   // SECURITY_MAX_SID_STRING_CHARACTERS is 187

enum class SidSource { None, Attribute, Registry, ProcessUser };
const wchar_t* SidSourceName(SidSource s);

// Plain "S-1-..." string that ConvertStringSidToSid accepts; safe to append to a pipe name.
bool IsValidSidString(const wchar_t* sid);
// LocalSystem, LocalService, NetworkService.
bool IsServiceSid(const wchar_t* sid);

// Cheap, read-only. attributes may be null. Order: kAttrUserSid attribute, device interface registry value via the
// symbolic link attribute, then the current process user (unless a service account). Returns None if nothing usable.
SidSource ResolveUserSid(IMFAttributes* attributes, wchar_t (&sid)[kSidChars]);

// Called on a freshly connected pipe, before anything is sent. True only if the pipe's owner is expectedSid and, when
// the server process can be opened, its token user is expectedSid too; requireFoldLinkImage additionally needs the
// server image to be FoldLink.exe (which needs the process to be openable). `why` gets a short reason on failure.
bool VerifyPipeServer(HANDLE pipe, const wchar_t* expectedSid, bool requireFoldLinkImage, wchar_t* why, size_t whyChars);

} // namespace foldlink
