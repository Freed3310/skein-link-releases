#pragma once
#include <windows.h>
#include <lm.h>
#include <wincred.h>
#include <string>
#include <vector>
#pragma comment(lib,"Netapi32.lib")
#pragma comment(lib,"Credui.lib")
#pragma comment(lib,"Advapi32.lib")

enum class AccountKind { Unknown, Local, Microsoft };

inline AccountKind AccountName(const USER_INFO_24& info, PSID expected,
    const wchar_t* local, std::wstring& name)
{
    name.clear();
    if (!expected || !info.usri24_user_sid || !EqualSid(info.usri24_user_sid,expected))
        return AccountKind::Unknown;
    if (!info.usri24_internet_identity)
    {
        name=local;
        return AccountKind::Local;
    }
    const auto provider=info.usri24_internet_provider_name;
    const auto user=info.usri24_internet_principal_name;
    if (!provider || _wcsicmp(provider,L"MicrosoftAccount") || !user || !*user || wcschr(user,L'\\'))
        return AccountKind::Unknown;
    name=std::wstring(L"MicrosoftAccount\\")+user;
    return AccountKind::Microsoft;
}

inline AccountKind PrepareAccount(PSID expected, std::vector<BYTE>& input)
{
    input.clear();
    wchar_t user[UNLEN+1]{},machine[MAX_COMPUTERNAME_LENGTH+1]{};
    DWORD n=ARRAYSIZE(user),m=ARRAYSIZE(machine);
    if (!GetUserNameW(user,&n) || !GetComputerNameW(machine,&m)) return AccountKind::Unknown;
    LPBYTE raw=nullptr;
    if (NetUserGetInfo(nullptr,user,24,&raw)!=NERR_Success || !raw) return AccountKind::Unknown;
    std::wstring local=std::wstring(machine)+L"\\"+user, name;
    auto kind=AccountName(*reinterpret_cast<USER_INFO_24*>(raw),expected,local.c_str(),name);
    NetApiBufferFree(raw);
    if (kind==AccountKind::Unknown) return kind;
    DWORD size=0;
    wchar_t empty[]=L"";
    if (CredPackAuthenticationBufferW(0,name.data(),empty,nullptr,&size) ||
        GetLastError()!=ERROR_INSUFFICIENT_BUFFER || !size || size>65536) return AccountKind::Unknown;
    input.resize(size);
    if (!CredPackAuthenticationBufferW(0,name.data(),empty,input.data(),&size))
    {
        input.clear();
        return AccountKind::Unknown;
    }
    input.resize(size);
    return kind;
}
