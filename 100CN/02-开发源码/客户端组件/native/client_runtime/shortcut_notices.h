#pragma once
// Current CN100 client only. Invoked by the existing runtime's game-loop queue.
// The worker owns requests, diagnostics and fallback windows. Only the frame
// callback may call the game's normal, local system-line renderer.
namespace GameNotice {
constexpr uint32_t hostVersion = 10100;
constexpr ULONG_PTR uiRootRva = 0x08D92028;
constexpr ULONG_PTR messageViewRva = 0x02F4CA40;
constexpr ULONG_PTR systemLineRva = 0x03B325E0;
using GetMessageView = void* (__fastcall*)(void*);
using AppendSystemLine = void (__fastcall*)(void*, const wchar_t*);
const Us100ClientApi* runtime = nullptr;
volatile LONG stopping = 0;

// These UI bindings only belong to the exact executable used by this workspace.
// Resolve nothing for another build, even if the launcher reports the same name.
bool SupportedImage() {
    constexpr BYTE expected[32] = {
        0xDA,0x5E,0x10,0x7A,0x3F,0xF2,0xB8,0xF5,0xD7,0x71,0x72,0xBA,0x19,0xB0,0xB0,0x71,
        0x93,0x98,0x74,0xC0,0x52,0x69,0x38,0x00,0x0C,0xA2,0xD2,0x48,0x39,0xDD,0x61,0xC6
    };
    wchar_t path[MAX_PATH]{};
    DWORD n = GetModuleFileNameW(nullptr, path, MAX_PATH);
    if (!n || n >= MAX_PATH) return false;
    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_DELETE, nullptr,
        OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;
    BCRYPT_ALG_HANDLE alg = nullptr;
    BCRYPT_HASH_HANDLE hash = nullptr;
    bool ok = BCryptOpenAlgorithmProvider(&alg, BCRYPT_SHA256_ALGORITHM, nullptr, 0) >= 0 &&
        BCryptCreateHash(alg, &hash, nullptr, 0, nullptr, 0, 0) >= 0;
    BYTE buffer[32768], digest[32];
    while (ok) {
        DWORD read = 0;
        if (!ReadFile(file, buffer, sizeof(buffer), &read, nullptr)) { ok = false; break; }
        if (!read) break;
        ok = BCryptHashData(hash, buffer, read, 0) >= 0;
    }
    ok = ok && BCryptFinishHash(hash, digest, sizeof(digest), 0) >= 0 &&
        memcmp(expected, digest, sizeof(digest)) == 0;
    if (hash) BCryptDestroyHash(hash);
    if (alg) BCryptCloseAlgorithmProvider(alg, 0);
    CloseHandle(file);
    return ok;
}

void Initialize(const ShortcutHostV1& host) {
    auto lib = GetModuleHandleW(L"us100_client.dll");
    auto load = lib ? reinterpret_cast<Us100GetClientApiFn>(GetProcAddress(lib,"US100GetClientApi")) : nullptr;
    auto api = load ? load(hostVersion) : nullptr;
    if (!api || api->size != sizeof(Us100ClientApi) || !api->version || api->version() != hostVersion ||
        !api->moduleBase || api->moduleBase() != GetModuleHandleW(nullptr) ||
        !api->objects || !api->enqueue || !api->hookCount || api->hookCount() <= 0) {
        host.log("[shortcuts] game message queue unavailable, using window notices");
        return;
    }
    if (!SupportedImage()) {
        host.log("[shortcuts] unsupported client for game messages, using window notices");
        return;
    }
    runtime = api;
    host.log("[shortcuts] 0.3.2 native pickup and gear messages enabled");
}

enum Stage : LONG { Idle, Pending, Rendering, Delivered, Unavailable, Discarded, TimedOut };
struct Notice {
    volatile LONG stage = Idle;
    uint32_t character = 0;
    ULONGLONG deadline = 0;
    HWND window = nullptr;
    bool warning = false;
    wchar_t text[160]{};
};
Notice line;

LONG Render(Notice& item) {
    if (InterlockedCompareExchange(&stopping,0,0)) return Discarded;
    Us100ClientObjects objects{};
    objects.size = sizeof(objects);
    if (runtime->objects(&objects) != US100_OK || objects.charId != item.character) return Discarded;
    if (GetTickCount64() > item.deadline) return Unavailable;
    auto base = reinterpret_cast<ULONG_PTR>(runtime->moduleBase());
    if (!base || base != reinterpret_cast<ULONG_PTR>(GetModuleHandleW(nullptr))) return Unavailable;
    // Same local UI path used for a preformatted system line. No chat commands,
    // packet construction, global broadcasts or inventory operations here.
    void* root = *reinterpret_cast<void* const*>(base + uiRootRva);
    if (!root) return Unavailable;
    auto view = reinterpret_cast<GetMessageView>(base + messageViewRva)(root);
    if (!view) return Unavailable;
    reinterpret_cast<AppendSystemLine>(base + systemLineRva)(view,item.text);
    return Delivered;
}

void __cdecl OnFrame(const void*, void* context) {
    auto& item = *static_cast<Notice*>(context);
    if (InterlockedCompareExchange(&item.stage,Rendering,Pending) != Pending) {
        // A timed-out task still owns its slot until the queue drains.
        InterlockedCompareExchange(&item.stage,Idle,TimedOut);
        return;
    }
    LONG result = Unavailable;
    __try { result = Render(item); }
    __except (EXCEPTION_EXECUTE_HANDLER) { result = Unavailable; }
    InterlockedExchange(&item.stage,result);
}

void Fallback(HWND window, const wchar_t* message, bool warning) {
    Notify(window,message,warning);
    if (tipOwner == window) hideAt = GetTickCount64() + 4500;
}

void Poll(const ShortcutHostV1& host) {
    LONG state = InterlockedCompareExchange(&line.stage,Idle,Idle);
    if (state == Pending && GetTickCount64() > line.deadline &&
        InterlockedCompareExchange(&line.stage,TimedOut,Pending) == Pending) {
        if (host.character == line.character) Fallback(line.window,line.text,line.warning);
        host.log("[shortcuts] game message queue timeout, window fallback");
        return;
    }
    if (state != Delivered && state != Unavailable && state != Discarded) return;
    if (state == Delivered) host.log("[shortcuts] submitted to native system messages");
    if (state == Unavailable && host.character == line.character) {
        Fallback(line.window,line.text,line.warning);
        host.log("[shortcuts] game message view unavailable, window fallback");
    }
    InterlockedExchange(&line.stage,Idle);
}

void Post(const ShortcutHostV1& host, const wchar_t* message, bool warning) {
    Poll(host);
    if (!runtime || !host.character || InterlockedCompareExchange(&line.stage,Idle,Idle) != Idle) {
        Fallback(host.foreground,message,warning);
        return;
    }
    line.character = host.character;
    line.window = host.foreground;
    line.deadline = GetTickCount64() + 2500;
    line.warning = warning;
    wcsncpy_s(line.text, message, _TRUNCATE);
    InterlockedExchange(&line.stage,Pending);
    if (runtime->enqueue(OnFrame,&line) != US100_OK) {
        InterlockedExchange(&line.stage,Idle);
        Fallback(host.foreground,message,warning);
        host.log("[shortcuts] could not enqueue game message, window fallback");
    }
}
} // namespace GameNotice
