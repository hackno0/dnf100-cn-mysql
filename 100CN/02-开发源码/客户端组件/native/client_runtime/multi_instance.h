#pragma once

// Optional single-instance names in the main client's import slot only.
// No system API or other process is modified.
namespace MultiInstance {
using CreateMutexFn = HANDLE (WINAPI*)(LPSECURITY_ATTRIBUTES, BOOL, LPCWSTR);
using FindWindowFn = HWND (WINAPI*)(LPCWSTR, LPCWSTR);
static CreateMutexFn original = nullptr;
static FindWindowFn findOriginal = nullptr;

static HWND WINAPI Find(LPCWSTR className, LPCWSTR title)
{
    HWND result = findOriginal(className, title);
    DWORD error = GetLastError(), pid = 0;
    if (result) GetWindowThreadProcessId(result, &pid);
    bool scoped=false;
    if(result&&pid!=GetCurrentProcessId()&&reinterpret_cast<ULONG_PTR>(className)>65535&&
       wcscmp(className,L"地下城与勇士")==0&&(!title||!*title)) {
        WCHAR current[MAX_PATH]={},other[MAX_PATH]={};DWORD length=_countof(other);
        HANDLE process=OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION,FALSE,pid);
        if(process) {
            scoped=GetModuleFileNameW(nullptr,current,_countof(current))>0&&
                QueryFullProcessImageNameW(process,0,other,&length)&&_wcsicmp(current,other)==0;
            CloseHandle(process);
        }
    }
    char classText[240]={},titleText[240]={};
    if(reinterpret_cast<ULONG_PTR>(className)>65535)WideCharToMultiByte(CP_UTF8,0,className,-1,classText,sizeof(classText),nullptr,nullptr);
    if(title)WideCharToMultiByte(CP_UTF8,0,title,-1,titleText,sizeof(titleText),nullptr,nullptr);
    LogFmt("[multi pid=%lu] FindWindowW class=%s title=%s result=%p owner=%lu scoped=%d",GetCurrentProcessId(),classText,titleText,result,pid,scoped);
    SetLastError(error);
    return scoped?nullptr:result;
}

static HANDLE WINAPI Create(LPSECURITY_ATTRIBUTES attributes, BOOL owner, LPCWSTR name)
{
    WCHAR instance[160] = {};
    LPCWSTR effective = name;
    // Observed in this exact CN100 build before its early exit. Other named
    // objects retain their original semantics, including unnamed mutexes.
    if (name && (wcscmp(name, L"dbefeuate_ccen_khxfor_lcar_blr") == 0 ||
                 wcscmp(name, L"NeopleDNFClient") == 0)) {
        _snwprintf_s(instance, _countof(instance), _TRUNCATE, L"%s-CN100-%lu", name, GetCurrentProcessId());
        effective = instance;
    }
    HANDLE result = original(attributes, owner, effective);
    DWORD error = GetLastError();
    LogFmt("[multi pid=%lu] CreateMutexW name=%ls scoped=%d error=%lu handle=%p", GetCurrentProcessId(), name ? name : L"(unnamed)", effective != name, error, result);
    SetLastError(error);
    return result;
}

static void Install(HMODULE module)
{
    WCHAR enabled[4] = {};
    if (GetEnvironmentVariableW(L"DNF_MULTI_CLIENT", enabled, 4) != 1 || enabled[0] != L'1') return;
    WCHAR config[MAX_PATH] = {};
    if (!GetModuleFileNameW(module, config, MAX_PATH)) return;
    WCHAR* slash = wcsrchr(config, L'\\');
    if (!slash) return;
    slash[1] = 0;
    if (wcscat_s(config, L"100Plugins\\MultiInstance\\MultiInstance.ini") != 0 ||
        GetPrivateProfileIntW(L"MultiInstance", L"Enabled", 0, config) != 1) return;
    auto base = reinterpret_cast<BYTE*>(module);
    auto dos = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
    auto nt = reinterpret_cast<IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
    DWORD size = nt->OptionalHeader.SizeOfImage;
    auto imports = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (imports.VirtualAddress == 0 || imports.VirtualAddress >= size || imports.Size > size - imports.VirtualAddress) return;
    auto target = reinterpret_cast<void*>(GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "CreateMutexW"));
    auto findTarget = reinterpret_cast<void*>(GetProcAddress(GetModuleHandleW(L"user32.dll"), "FindWindowW"));
    auto descriptors = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + imports.VirtualAddress);
    bool installed=false;
    for (DWORD i = 0; (i + 1) * sizeof(IMAGE_IMPORT_DESCRIPTOR) <= imports.Size && descriptors[i].Name != 0; ++i) {
        DWORD offset = descriptors[i].FirstThunk;
        if (!offset || offset >= size) continue;
        auto slots = reinterpret_cast<void**>(base + offset);
        for (DWORD j = 0; (j + 1) * sizeof(void*) <= size - offset && slots[j]; ++j) {
            bool mutex=slots[j]==target, find=slots[j]==findTarget;
            if (!mutex && !find) continue;
            DWORD protection = 0;
            if (!VirtualProtect(&slots[j], sizeof(void*), PAGE_READWRITE, &protection)) continue;
            void* replacement=mutex?reinterpret_cast<void*>(&Create):reinterpret_cast<void*>(&Find);
            if(mutex)original = reinterpret_cast<CreateMutexFn>(target);else findOriginal=reinterpret_cast<FindWindowFn>(findTarget);
            void* previous = InterlockedCompareExchangePointer(&slots[j],replacement,mutex?target:findTarget);
            DWORD ignored = 0;
            VirtualProtect(&slots[j], sizeof(void*), protection, &ignored);
            if (previous == target) LogFmt("[multi pid=%lu] process instance names ready", GetCurrentProcessId());
            installed=true;
        }
    }
    if(!installed)LogFmt("[multi pid=%lu] instance import was not found", GetCurrentProcessId());
}
}
