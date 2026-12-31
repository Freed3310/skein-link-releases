#include <windows.h>
#include <credentialprovider.h>
#include <wrl.h>
#include <shlwapi.h>
#include <wtsapi32.h>
#include <ntsecapi.h>
#include <wincred.h>
#include <sddl.h>
#include <cstdio>
#include <aclapi.h>
#include <memory>
#include "AccountHint.h"
#pragma comment(lib,"Shlwapi.lib")
#pragma comment(lib,"Ole32.lib")
#pragma comment(lib,"Wtsapi32.lib")
#pragma comment(lib,"Secur32.lib")
#pragma comment(lib,"Credui.lib")
#pragma comment(lib,"Advapi32.lib")
#pragma comment(lib,"User32.lib")
using namespace Microsoft::WRL;
constexpr GUID ProviderId={0xb290b375,0xa7fb,0x4821,{0xb7,0xa6,0x50,0x26,0x7e,0x23,0xa8,0x4e}};
static ULONG NegotiatePackage(){
    HANDLE lsa=nullptr;
    if(LsaConnectUntrusted(&lsa)!=0)return MAXDWORD;
    char name[]="Negotiate"; LSA_STRING package{9,10,name}; ULONG id=MAXDWORD;
    auto status=LsaLookupAuthenticationPackage(lsa,&package,&id);
    LsaDeregisterLogonProcess(lsa);
    return status==0?id:MAXDWORD;
}

constexpr wchar_t ChannelName[]=L"Local\\SkeinLink.Unlock.v1";
struct Session {
    DWORD id{};
    LONGLONG logon{};
    BYTE sid[SECURITY_MAX_SID_SIZE]{};
    bool Read(){
        if(!ProcessIdToSessionId(GetCurrentProcessId(),&id) || id!=WTSGetActiveConsoleSessionId())return false;
        LPWSTR raw=nullptr; DWORD bytes=0;
        if(!WTSQuerySessionInformationW(nullptr,id,WTSSessionInfoEx,&raw,&bytes))return false;
        const auto info=reinterpret_cast<WTSINFOEXW*>(raw);
        bool ok=false;
        if(info && bytes>=sizeof(*info) && info->Level==1){
            const auto& s=info->Data.WTSInfoExLevel1;
            logon=s.LogonTime.QuadPart;
            if(logon>0 && s.SessionId==id && s.SessionState==WTSActive &&
               s.SessionFlags==WTS_SESSIONSTATE_LOCK && *s.UserName && *s.DomainName){
                WCHAR name[256],domain[256]; DWORD length=ARRAYSIZE(domain),size=sizeof(sid);
                SID_NAME_USE kind;
                ok=swprintf_s(name,L"%s\\%s",s.DomainName,s.UserName)>0 &&
                   LookupAccountNameW(nullptr,name,sid,&size,domain,&length,&kind) && kind==SidTypeUser;
            }
        }
        WTSFreeMemory(raw);
        return ok;
    }
    bool StillLocked(){
        Session current;
        return current.Read() && current.id==id && current.logon==logon && EqualSid(current.sid,sid);
    }
};
static bool CurrentSid(BYTE* sid){
    HANDLE token;
    if(!OpenProcessToken(GetCurrentProcess(),TOKEN_QUERY,&token))return false;
    BYTE bytes[512]; DWORD size;
    BOOL ok=GetTokenInformation(token,TokenUser,bytes,sizeof(bytes),&size);
    CloseHandle(token);
    return ok && CopySid(SECURITY_MAX_SID_SIZE,sid,reinterpret_cast<TOKEN_USER*>(bytes)->User.Sid);
}
struct Ticket {
    GUID cycle;
    LONGLONG logon;
    LONG state; // 0 waiting, 1 writing, 2 offered, 3 consumed, 4 rejected, 5 accepted
    ULONGLONG expiry;
    DWORD size;
    BYTE data[32768];
};
struct Channel {
    HANDLE mapping=nullptr;
    Ticket* slot=nullptr;
    Session session;
    GUID cycle{};
    bool owner=false;
    Channel()=default;
    Channel(const Channel&)=delete;
    ~Channel(){
        if(slot){
            if(owner)SecureZeroMemory(slot,sizeof(Ticket));
            UnmapViewOfFile(slot);
        }
        if(mapping)CloseHandle(mapping);
    }
    bool Map(){
        if(!mapping)return false;
        slot=static_cast<Ticket*>(MapViewOfFile(mapping,FILE_MAP_WRITE,0,0,sizeof(Ticket)));
        return slot!=nullptr;
    }
    bool Create(){
        if(!session.Read() || FAILED(CoCreateGuid(&cycle)))return false;
        LPWSTR sid=nullptr;
        if(!ConvertSidToStringSidW(session.sid,&sid))return false;
        WCHAR acl[512];
        int length=swprintf_s(acl,L"O:SYD:P(A;;GA;;;SY)(A;;0x00020006;;;%s)",sid);
        LocalFree(sid);
        PSECURITY_DESCRIPTOR sd=nullptr;
        if(length<=0 || !ConvertStringSecurityDescriptorToSecurityDescriptorW(acl,SDDL_REVISION_1,&sd,nullptr))return false;
        SECURITY_ATTRIBUTES sa{sizeof(sa),sd,FALSE};
        mapping=CreateFileMappingW(INVALID_HANDLE_VALUE,&sa,PAGE_READWRITE,0,sizeof(Ticket),ChannelName);
        DWORD err=GetLastError();
        LocalFree(sd);
        if(err==ERROR_ALREADY_EXISTS || !Map())return false;
        owner=true;
        slot->logon=session.logon;
        slot->cycle=cycle;
        return true;
    }
    bool Open(){
        BYTE sid[SECURITY_MAX_SID_SIZE];
        if(!session.Read() || !CurrentSid(sid) || !EqualSid(session.sid,sid))return false;
        mapping=OpenFileMappingW(FILE_MAP_WRITE|READ_CONTROL,FALSE,ChannelName);
        if(!mapping)return false;
        PSID creator=nullptr; PSECURITY_DESCRIPTOR sd=nullptr;
        if(GetSecurityInfo(mapping,SE_KERNEL_OBJECT,OWNER_SECURITY_INFORMATION,&creator,nullptr,nullptr,nullptr,&sd)!=ERROR_SUCCESS)
            return false;
        bool trusted=creator && IsWellKnownSid(creator,WinLocalSystemSid);
        LocalFree(sd);
        if(!trusted || !Map() || slot->logon!=session.logon)return false;
        cycle=slot->cycle;
        return cycle!=GUID_NULL;
    }
    bool Ready(){
        return slot && InterlockedCompareExchange(&slot->state,2,2)==2 &&
            slot->cycle==cycle && GetTickCount64()<slot->expiry && session.StillLocked();
    }
    HRESULT Pack(CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* data){
        if(!Ready() || InterlockedCompareExchange(&slot->state,3,2)!=2)return E_ACCESSDENIED;
        const DWORD size=slot->size;
        const ULONG package=NegotiatePackage();
        if(!size || size>sizeof(slot->data) || package==MAXDWORD)return E_INVALIDARG;
        auto buffer=static_cast<BYTE*>(CoTaskMemAlloc(size));
        if(!buffer)return E_OUTOFMEMORY;
        memcpy(buffer,slot->data,size);
        SecureZeroMemory(slot->data,sizeof(slot->data));
        *data={package,ProviderId,size,buffer};
        return S_OK;
    }
};

extern "C" __declspec(dllexport) int WINAPI AccountType(){
    BYTE sid[SECURITY_MAX_SID_SIZE]; std::vector<BYTE> hint;
    if(!CurrentSid(sid))return 0;
    return static_cast<int>(PrepareAccount(sid,hint));
}

extern "C" __declspec(dllexport) DWORD WINAPI ConfigureSignIn(HWND parent,BOOL empty,BOOL russian,
    BYTE* output,DWORD capacity,DWORD* size){
    *size=0;
    BYTE sid[SECURITY_MAX_SID_SIZE]; std::vector<BYTE> hint;
    if(!CurrentSid(sid))return ERROR_NO_SUCH_USER;
    auto kind=PrepareAccount(sid,hint);
    if(kind==AccountKind::Unknown)return ERROR_NOT_SUPPORTED;
    if(empty){
        if(kind!=AccountKind::Local || hint.size()>capacity)return ERROR_NOT_SUPPORTED;
        memcpy(output,hint.data(),hint.size());
        *size=static_cast<DWORD>(hint.size());
        return ERROR_SUCCESS;
    }
    ULONG package=NegotiatePackage();
    if(package==MAXDWORD)return ERROR_NOT_SUPPORTED;
    CREDUI_INFOW ui{sizeof(ui),parent,
        russian ? L"Введите пароль входа. Для авторазблокировки данные будут защищены Windows на этом ПК. Не вводите ПИН-код."
                : L"Enter your sign-in password. Windows will protect the sign-in data on this PC. Do not enter a PIN.",
        L"Skein Link",nullptr};
    BOOL save=FALSE; void* opaque=nullptr; ULONG length=0;
    DWORD result=CredUIPromptForWindowsCredentialsW(&ui,0,&package,hint.data(),
        static_cast<ULONG>(hint.size()),&opaque,&length,&save,
        CREDUIWIN_SECURE_PROMPT|CREDUIWIN_ENUMERATE_CURRENT_USER|CREDUIWIN_IN_CRED_ONLY);
    SecureZeroMemory(hint.data(),hint.size());
    if(result==ERROR_SUCCESS){
        if(!opaque || !length || length>capacity || package!=NegotiatePackage())result=ERROR_NOT_SUPPORTED;
        else { memcpy(output,opaque,length); *size=length; }
    }
    if(opaque){SecureZeroMemory(opaque,length);CoTaskMemFree(opaque);}
    return result;
}

extern "C" __declspec(dllexport) BOOL WINAPI LockedCycle(GUID* cycle){
    Channel channel;
    if(!channel.Open())return FALSE;
    *cycle=channel.cycle;
    return TRUE;
}

extern "C" __declspec(dllexport) int WINAPI SubmitOnce(const GUID* expected,const BYTE* data,DWORD size){
    Channel channel;
    if(!channel.Open() || channel.cycle!=*expected || !size || size>sizeof(Ticket::data))return 0;
    auto t=channel.slot;
    if(InterlockedCompareExchange(&t->state,1,0)!=0)return 0;
    memcpy(t->data,data,size);
    t->size=size;
    t->expiry=GetTickCount64()+3000;
    InterlockedExchange(&t->state,2);
    for(int i=0;i<120;i++){
        LONG state=InterlockedCompareExchange(&t->state,2,2);
        if(state==4)return -1;
        if(state==5)return 1;
        if(!channel.session.StillLocked())return 2;
        Sleep(50);
    }
    if(InterlockedCompareExchange(&t->state,4,2)==2)SecureZeroMemory(t->data,sizeof(t->data));
    return -1;
}
class Tile final : public RuntimeClass<RuntimeClassFlags<ClassicCom>,
    ChainInterfaces<ICredentialProviderCredential2, ICredentialProviderCredential>>
{
public:
    std::shared_ptr<Channel> channel;
    bool pending = false;
    IFACEMETHODIMP GetUserSid(PWSTR* sid) override { *sid=nullptr;
        LPWSTR name=nullptr;
        if(!channel || !ConvertSidToStringSidW(channel->session.sid,&name))return E_FAIL;
        auto hr=SHStrDupW(name,sid); LocalFree(name); return hr; }
    IFACEMETHODIMP Advise(ICredentialProviderCredentialEvents*) override { return S_OK; }
    IFACEMETHODIMP UnAdvise() override { pending = false; return S_OK; }
    IFACEMETHODIMP SetSelected(BOOL* submit) override { *submit = pending && channel && channel->Ready(); return S_OK; }
    IFACEMETHODIMP SetDeselected() override { pending = false; return S_OK; }

    IFACEMETHODIMP GetSerialization(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* result,
        CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* data, PWSTR* text,
        CREDENTIAL_PROVIDER_STATUS_ICON* icon) override
    {
        bool selected = pending;
        pending = false;
        *data = {};
        *text = nullptr;
        *icon = CPSI_NONE;
        *result = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
        if(selected && channel && channel->Pack(data)==S_OK) *result=CPGSR_RETURN_CREDENTIAL_FINISHED;
        return S_OK;
    }

    IFACEMETHODIMP ReportResult(NTSTATUS status, NTSTATUS, PWSTR* text,
        CREDENTIAL_PROVIDER_STATUS_ICON* icon) override
    {

        if(channel && channel->slot)InterlockedExchange(&channel->slot->state,status==0?5:4);
        pending = false;
        *text = nullptr;
        *icon = CPSI_NONE;
        return S_OK;
    }

    IFACEMETHODIMP GetFieldState(DWORD id, CREDENTIAL_PROVIDER_FIELD_STATE* state,
        CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* interaction) override {
        if(id)return E_INVALIDARG;
        *state=CPFS_DISPLAY_IN_BOTH; *interaction=CPFIS_NONE; return S_OK;
    }
    IFACEMETHODIMP GetStringValue(DWORD id, PWSTR* text) override {
        return id?E_INVALIDARG:SHStrDupW(L"Skein Link",text);
    }
    IFACEMETHODIMP GetBitmapValue(DWORD, HBITMAP*) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetCheckboxValue(DWORD, BOOL*, PWSTR*) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetSubmitButtonValue(DWORD, DWORD*) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetComboBoxValueCount(DWORD, DWORD*, DWORD*) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetComboBoxValueAt(DWORD, DWORD, PWSTR*) override { return E_NOTIMPL; }
    IFACEMETHODIMP SetStringValue(DWORD, PCWSTR) override { return E_NOTIMPL; }
    IFACEMETHODIMP SetCheckboxValue(DWORD, BOOL) override { return E_NOTIMPL; }
    IFACEMETHODIMP SetComboBoxSelectedValue(DWORD, DWORD) override { return E_NOTIMPL; }
    IFACEMETHODIMP CommandLinkClicked(DWORD) override { return E_NOTIMPL; }
};

class Provider final : public RuntimeClass<RuntimeClassFlags<ClassicCom>, ICredentialProvider, ICredentialProviderSetUserArray>
{
    ComPtr<Tile> tile = Make<Tile>();
    bool supported = false;
    bool listed = false;
public:
    IFACEMETHODIMP SetUsageScenario(CREDENTIAL_PROVIDER_USAGE_SCENARIO scenario, DWORD) override
    {
        tile->pending = false;
        supported = scenario == CPUS_LOGON || scenario == CPUS_UNLOCK_WORKSTATION;
        return supported ? S_OK : E_NOTIMPL;
    }

    IFACEMETHODIMP SetUserArray(ICredentialProviderUserArray* users) override
    {
        listed=false; DWORD count=0;
        Session session;
        if(!session.Read())return S_OK;
        if(!users||FAILED(users->GetCount(&count)))return S_OK;
        for(DWORD i=0;i<count && !listed;i++){
            ComPtr<ICredentialProviderUser> user; PWSTR sid=nullptr;
            if(SUCCEEDED(users->GetAt(i,&user))&&user&&SUCCEEDED(user->GetSid(&sid))&&sid)
                {
                PSID candidate=nullptr;
                if(ConvertStringSidToSidW(sid,&candidate)){
                    listed=EqualSid(candidate,session.sid)!=FALSE;
                    LocalFree(candidate);
                }
            }
            CoTaskMemFree(sid);
        }

        return S_OK;
    }

    IFACEMETHODIMP GetCredentialCount(DWORD* count, DWORD* index, BOOL* submit) override
    {
        tile->pending = supported && listed && tile->channel && tile->channel->Ready();
        *count = tile->pending ? 1 : 0;
        *index = tile->pending ? 0 : CREDENTIAL_PROVIDER_NO_DEFAULT;
        *submit = tile->pending;
        return S_OK;
    }

    IFACEMETHODIMP GetCredentialAt(DWORD index, ICredentialProviderCredential** credential) override
    {
        *credential = nullptr;
        if (index || !tile->pending) return E_INVALIDARG;
        return tile.CopyTo(credential);
    }

    struct Notice {
        IStream* stream;
        UINT_PTR context;
        HANDLE cancel;
        std::shared_ptr<Channel> channel;
    };
    HANDLE stop = nullptr;
    void Cancel(){
        if(stop){ SetEvent(stop); CloseHandle(stop); stop=nullptr; }
        if(tile)tile->channel.reset();
    }
    static DWORD WINAPI Notify(void* arg){
        auto n=static_cast<Notice*>(arg);
        HRESULT hr=CoInitializeEx(nullptr,COINIT_MULTITHREADED);
        if(SUCCEEDED(hr)){
            ComPtr<ICredentialProviderEvents> events;
            hr=CoGetInterfaceAndReleaseStream(n->stream,IID_PPV_ARGS(&events));

            if(SUCCEEDED(hr)){
                for(;;){
                    if(WaitForSingleObject(n->cancel,250)!=WAIT_TIMEOUT)break;
                    if(n->channel->Ready()){
                        events->CredentialsChanged(n->context);

                        break;
                    }
                }
            }
            events.Reset();
            CoUninitialize();
        }else n->stream->Release();
        CloseHandle(n->cancel);delete n;
        return 0;
    }
    ~Provider(){Cancel();}
    IFACEMETHODIMP Advise(ICredentialProviderEvents* events, UINT_PTR context) override {
        Cancel();

        if(!supported)return S_OK;
        HANDLE enabled=OpenEventW(SYNCHRONIZE,FALSE,L"Local\\SkeinLink.Unlock.Enabled.v1");
        if(!enabled)return S_OK;
        CloseHandle(enabled);
        auto channel=std::make_shared<Channel>();
        if(!channel->Create())return S_OK;
        tile->channel=channel;
        stop=CreateEventW(nullptr,TRUE,FALSE,nullptr);
        if(!stop)return E_FAIL;
        auto n=new(std::nothrow) Notice{nullptr,context,nullptr,channel};
        if(!n)return E_OUTOFMEMORY;
        if(!DuplicateHandle(GetCurrentProcess(),stop,GetCurrentProcess(),&n->cancel,SYNCHRONIZE,FALSE,0)){
            delete n;return E_FAIL;
        }
        HRESULT hr=CoMarshalInterThreadInterfaceInStream(__uuidof(ICredentialProviderEvents),events,&n->stream);
        if(FAILED(hr)){CloseHandle(n->cancel);delete n;return hr;}
        HANDLE thread=CreateThread(nullptr,0,Notify,n,0,nullptr);
        if(!thread){CoReleaseMarshalData(n->stream);n->stream->Release();CloseHandle(n->cancel);delete n;return E_FAIL;}
        CloseHandle(thread);return S_OK;
    }
    IFACEMETHODIMP UnAdvise() override { Cancel(); tile->pending = false; return S_OK; }
    IFACEMETHODIMP SetSerialization(const CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION*) override
        { return E_NOTIMPL; }
    IFACEMETHODIMP GetFieldDescriptorCount(DWORD* count) override { *count = 1; return S_OK; }
    IFACEMETHODIMP GetFieldDescriptorAt(DWORD id, CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** result) override {
        *result=nullptr;
        if(id)return E_INVALIDARG;
        auto d=static_cast<CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR*>(CoTaskMemAlloc(sizeof(CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR)));
        if(!d)return E_OUTOFMEMORY;
        *d={0,CPFT_LARGE_TEXT,nullptr,GUID_NULL};
        if(FAILED(SHStrDupW(L"Skein Link",&d->pszLabel))){CoTaskMemFree(d);return E_OUTOFMEMORY;}
        *result=d;return S_OK;
    }
};

class Factory final : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IClassFactory>{
public:
 IFACEMETHODIMP CreateInstance(IUnknown* outer,REFIID iid,void** result) override {
    *result=nullptr;
    if(outer)return CLASS_E_NOAGGREGATION;
    auto p=Make<Provider>();
    return p?p.CopyTo(iid,result):E_OUTOFMEMORY;
 }
 IFACEMETHODIMP LockServer(BOOL) override {return S_OK;}
};
STDAPI DllGetClassObject(REFCLSID id,REFIID iid,void** result){
 *result=nullptr;
 if(id!=ProviderId)return CLASS_E_CLASSNOTAVAILABLE;
 auto f=Make<Factory>();
 return f?f.CopyTo(iid,result):E_OUTOFMEMORY;
}
STDAPI DllCanUnloadNow(){return S_FALSE;}
