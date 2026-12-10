#include "Identity.h"
#include <sddl.h>
#include <aclapi.h>
#include <cfgmgr32.h>
#include <stdio.h>
#include <wchar.h>

namespace foldlink {

namespace {

struct LocalSid {
    PSID p = nullptr;
    ~LocalSid() { if (p) LocalFree(p); }
};

void SetWhy(wchar_t* why, size_t n, const wchar_t* fmt, ...) {
    if (!why || !n) return;
    va_list a;
    va_start(a, fmt);
    _vsnwprintf_s(why, n, _TRUNCATE, fmt, a);
    va_end(a);
}

bool TokenUserSid(HANDLE token, wchar_t (&out)[kSidChars]) {
    alignas(TOKEN_USER) BYTE buf[sizeof(TOKEN_USER) + SECURITY_MAX_SID_SIZE];
    DWORD len = 0;
    if (!GetTokenInformation(token, TokenUser, buf, sizeof(buf), &len)) return false;
    LPWSTR s = nullptr;
    if (!ConvertSidToStringSidW(reinterpret_cast<TOKEN_USER*>(buf)->User.Sid, &s)) return false;
    bool ok = wcscpy_s(out, s) == 0;
    LocalFree(s);
    return ok;
}

bool SameSid(PSID sid, const wchar_t* expected) {
    LocalSid e;
    if (!sid || !ConvertStringSidToSidW(expected, &e.p)) return false;
    return EqualSid(sid, e.p) != FALSE;
}

// Token user of `token` equals expected (binary SID compare). `text` gets the user as a string for messages.
bool TokenUserIs(HANDLE token, const wchar_t* expected, wchar_t (&text)[kSidChars]) {
    alignas(TOKEN_USER) BYTE buf[sizeof(TOKEN_USER) + SECURITY_MAX_SID_SIZE];
    DWORD len = 0;
    text[0] = 0;
    if (!GetTokenInformation(token, TokenUser, buf, sizeof(buf), &len)) return false;
    PSID user = reinterpret_cast<TOKEN_USER*>(buf)->User.Sid;
    LPWSTR s = nullptr;
    if (ConvertSidToStringSidW(user, &s)) {
        wcscpy_s(text, s);
        LocalFree(s);
    }
    return SameSid(user, expected);
}

// Integrity level from the object's mandatory label (SACL). No label = Medium.
DWORD MandatoryLevel(PACL sacl) {
    if (!sacl) return SECURITY_MANDATORY_MEDIUM_RID;
    for (DWORD i = 0; i < sacl->AceCount; i++) {
        void* ace = nullptr;
        if (!GetAce(sacl, i, &ace)) continue;
        auto header = static_cast<ACE_HEADER*>(ace);
        if (header->AceType != SYSTEM_MANDATORY_LABEL_ACE_TYPE) continue;
        PSID sid = &static_cast<SYSTEM_MANDATORY_LABEL_ACE*>(ace)->SidStart;
        if (!IsValidSid(sid) || *GetSidSubAuthorityCount(sid) == 0) return SECURITY_MANDATORY_UNTRUSTED_RID;
        return *GetSidSubAuthority(sid, *GetSidSubAuthorityCount(sid) - 1);
    }
    return SECURITY_MANDATORY_MEDIUM_RID;
}

bool Accept(const wchar_t* candidate, wchar_t (&sid)[kSidChars]) {
    if (!IsValidSidString(candidate) || IsServiceSid(candidate)) return false;
    return wcscpy_s(sid, candidate) == 0;
}

} // namespace

const wchar_t* SidSourceName(SidSource s) {
    switch (s) {
    case SidSource::Attribute: return L"attribute";
    case SidSource::Registry: return L"device-interface registry";
    case SidSource::ProcessUser: return L"process user (fallback)";
    default: return L"none";
    }
}

bool IsValidSidString(const wchar_t* sid) {
    if (!sid) return false;
    size_t n = wcsnlen(sid, kSidChars);
    if (n < 5 || n >= kSidChars || wcsncmp(sid, L"S-1-", 4) != 0) return false;
    for (size_t i = 0; i < n; i++)
        if (!(sid[i] == L'S' || sid[i] == L'-' || (sid[i] >= L'0' && sid[i] <= L'9'))) return false;
    LocalSid p;
    return ConvertStringSidToSidW(sid, &p.p) != FALSE;
}

bool IsServiceSid(const wchar_t* sid) {
    return !_wcsicmp(sid, L"S-1-5-18") || !_wcsicmp(sid, L"S-1-5-19") || !_wcsicmp(sid, L"S-1-5-20");
}

SidSource ResolveUserSid(IMFAttributes* attributes, wchar_t (&sid)[kSidChars]) {
    sid[0] = 0;
    if (attributes) {
        wchar_t value[kSidChars] = {};
        if (SUCCEEDED(attributes->GetString(kAttrUserSid, value, ARRAYSIZE(value), nullptr)) && Accept(value, sid))
            return SidSource::Attribute;

        // Values written with IMFVirtualCamera::AddRegistryEntry live in the device interface key. Read-only.
        LPWSTR link = nullptr;
        UINT32 cch = 0;
        if (SUCCEEDED(attributes->GetAllocatedString(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK, &link, &cch))) {
            HKEY key = nullptr;
            if (CM_Open_Device_Interface_KeyW(link, KEY_QUERY_VALUE, RegDisposition_OpenExisting, &key, 0) == CR_SUCCESS) {
                DWORD bytes = sizeof(value);
                value[0] = 0;
                LSTATUS s = RegGetValueW(key, nullptr, kRegUserSid, RRF_RT_REG_SZ, nullptr, value, &bytes);
                RegCloseKey(key);
                if (s == ERROR_SUCCESS && Accept(value, sid)) {
                    CoTaskMemFree(link);
                    return SidSource::Registry;
                }
            }
            CoTaskMemFree(link);
        }
    }
    HANDLE token = nullptr;
    if (OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) {
        wchar_t own[kSidChars] = {};
        bool ok = TokenUserSid(token, own);
        CloseHandle(token);
        if (ok && Accept(own, sid)) return SidSource::ProcessUser;
    }
    sid[0] = 0;
    return SidSource::None;
}

bool VerifyPipeServer(HANDLE pipe, const wchar_t* expectedSid, bool requireFoldLinkImage, wchar_t* why, size_t whyChars) {
    // 1) Owner and mandatory label of the pipe object. Another user or a service cannot make the owner our SID; a
    //    Low-IL (sandboxed) process of the same user can, but its objects carry a label below Medium.
    PSID owner = nullptr;
    PACL sacl = nullptr;
    PSECURITY_DESCRIPTOR sd = nullptr;
    DWORD err = GetSecurityInfo(pipe, SE_KERNEL_OBJECT, OWNER_SECURITY_INFORMATION | LABEL_SECURITY_INFORMATION, &owner,
                                nullptr, nullptr, &sacl, &sd);
    if (err != ERROR_SUCCESS) {
        SetWhy(why, whyChars, L"owner/label query failed (%lu)", err);
        return false;
    }
    DWORD level = MandatoryLevel(sacl);
    if (level < SECURITY_MANDATORY_MEDIUM_RID) {
        LocalFree(sd);
        SetWhy(why, whyChars, L"pipe integrity label 0x%lx is below Medium", level);
        return false;
    }
    bool ownerOk = SameSid(owner, expectedSid);
    wchar_t ownerText[kSidChars] = L"?";
    if (!ownerOk) {
        LPWSTR s = nullptr;
        if (owner && ConvertSidToStringSidW(owner, &s)) {
            wcscpy_s(ownerText, s);
            LocalFree(s);
        }
    }
    LocalFree(sd);
    if (!ownerOk) {
        SetWhy(why, whyChars, L"pipe owner %s is not %s", ownerText, expectedSid);
        return false;
    }

    // 2) The server process, where we may open it (FrameServer runs as LocalService and usually cannot).
    ULONG pid = 0;
    if (!GetNamedPipeServerProcessId(pipe, &pid)) {
        SetWhy(why, whyChars, L"no server pid (%lu)", GetLastError());
        return false;
    }
    HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (!process) {
        if (requireFoldLinkImage) {
            SetWhy(why, whyChars, L"cannot open server process %lu to check its image (%lu)", pid, GetLastError());
            return false;
        }
        return true;   // owner check passed; that is the binding check
    }
    bool ok = true;
    HANDLE token = nullptr;
    if (OpenProcessToken(process, TOKEN_QUERY, &token)) {
        wchar_t user[kSidChars] = {};
        if (!TokenUserIs(token, expectedSid, user)) {
            SetWhy(why, whyChars, L"server process %lu runs as %s, not %s", pid, user, expectedSid);
            ok = false;
        }
        CloseHandle(token);
    } else if (requireFoldLinkImage) {
        SetWhy(why, whyChars, L"cannot read server process %lu token (%lu)", pid, GetLastError());
        ok = false;
    }
    if (ok && requireFoldLinkImage) {
        wchar_t image[MAX_PATH * 2] = {};
        DWORD n = ARRAYSIZE(image);
        if (!QueryFullProcessImageNameW(process, 0, image, &n)) {
            SetWhy(why, whyChars, L"cannot read server image name (%lu)", GetLastError());
            ok = false;
        } else {
            const wchar_t* name = wcsrchr(image, L'\\');
            name = name ? name + 1 : image;
            if (_wcsicmp(name, kServerImageName) != 0) {
                SetWhy(why, whyChars, L"server image %s is not %s", name, kServerImageName);
                ok = false;
            }
        }
    }
    CloseHandle(process);
    return ok;
}

} // namespace foldlink
