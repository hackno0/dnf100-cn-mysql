// client_runtime.cpp -- 100CN client in-process runtime (framework layer)
//
// Layers implemented here (mirrors the 90US design, not its features):
//   L0 component   : loaded by the client's own entry stub
//   L1 module table: one initialize runs modules in order, shutdown runs them reversed
//   L2 api table   : 9 entry points shared by every module
//   L3 timing      : frame call site -> queue -> callback on the game thread
//   L4 controls    : one control list drives rect / hit-test / click / paint
//   L5 settings    : draft + confirmed + pending + reply/timeout state machine
//   L6 transport   : FreshRoot GM named pipe (convenience-get / convenience-set)
//
// Hard rules learned the hard way:
//   * never touch the PE header, the entry stub restores it
//   * never call file/Win32 IO from the frame callback thread

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <stdint.h>
#include <stdarg.h>
#include <stdlib.h>
#include "us100_client_api.h"
#if defined(CN100_SHORTCUTS)
#include "shortcut_host.h"
#endif

// ---------------------------------------------------------------- constants

static const uintptr_t RVA_CALL_SITE      = 0x049A4A9E;  // per-frame "call pump"
static const uintptr_t RVA_CALL_SITE_BOOT = 0x049A4A49;  // runs once at startup
static const uintptr_t RVA_PUMP           = 0x04A95DA0;

static const uint32_t VT_PLAYER_RVA  = 0x07023EE8;       // from 100CN DamageProbe log
static const uint32_t VT_MONSTER_RVA = 0x0702CC20;

static const DWORD CLIENT_STAMP     = US100_CLIENT_STAMP;
static const DWORD CLIENT_IMAGESIZE = US100_CLIENT_IMAGESIZE;

#define LOG_PATH_REL   L"100Plugins\\us100_client.log"
#define SETTING_KEY    "demoFlag"   // framework self-test key, not a game feature

// ---------------------------------------------------------------- state

static HMODULE       g_base       = nullptr;
static void*         g_trampoline = nullptr;
static BYTE*         g_relay      = nullptr;
static bool          g_hooked     = false;
static volatile LONG g_frames     = 0;
static volatile LONG g_taskCount  = 0;
static uintptr_t     g_frameThis  = 0;
static uintptr_t     g_pumpAddr   = 0;
static volatile LONG g_initState  = 0;
static volatile LONG g_shutdown   = 0;

// character snapshot (module: character)
static uintptr_t g_charObj = 0;
static uint32_t  g_charId  = 0;
static DWORD     g_lastScan = 0;

// framework self-test state machine (module: convenience) -- proves draft/confirmed/pending/reply
static int   g_draft     = 0;   // what the player is editing
static int   g_confirmed = 0;   // what the server last confirmed
static int   g_phase     = US100_SET_IDLE;
static DWORD g_pendingAt = 0;
static char  g_message[96] = "";

// ---------------------------------------------------------------- log

static void LogRaw(const char* text)
{
    WCHAR path[MAX_PATH];
    DWORD n = GetModuleFileNameW(g_base, path, MAX_PATH);
    if (n == 0) return;
    WCHAR* slash = wcsrchr(path, L'\\');
    if (!slash) return;
    slash[1] = 0;
    wcscat_s(path, MAX_PATH, LOG_PATH_REL);

    HANDLE h = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ, nullptr,
                           OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return;
    SYSTEMTIME st;
    GetLocalTime(&st);
    char line[1024];
    int len = _snprintf_s(line, sizeof(line), _TRUNCATE,
                          "%02d:%02d:%02d.%03d  %s\r\n",
                          st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, text);
    if (len > 0)
    {
        SetFilePointer(h, 0, nullptr, FILE_END);
        DWORD written = 0;
        WriteFile(h, line, (DWORD)len, &written, nullptr);
    }
    CloseHandle(h);
}

static void LogFmt(const char* fmt, ...)
{
    char buf[768];
    va_list ap;
    va_start(ap, fmt);
    _vsnprintf_s(buf, sizeof(buf), _TRUNCATE, fmt, ap);
    va_end(ap);
    LogRaw(buf);
}

#include "multi_instance.h"

// ---------------------------------------------------------------- frame queue

struct FrameTask { Us100TaskFn fn; void* ctx; FrameTask* next; };
static FrameTask* volatile g_taskList = nullptr;

static int32_t EnqueueTask(Us100TaskFn fn, void* ctx)
{
    if (!fn) return US100_E_ARG;
    FrameTask* t = (FrameTask*)HeapAlloc(GetProcessHeap(), 0, sizeof(FrameTask));
    if (!t) return US100_E_ARG;
    t->fn = fn; t->ctx = ctx;
    for (;;)
    {
        FrameTask* head = (FrameTask*)g_taskList;
        t->next = head;
        if (InterlockedCompareExchangePointer((PVOID volatile*)&g_taskList, t, head) == head) break;
    }
    InterlockedIncrement(&g_taskCount);
    return US100_OK;
}

static void DrainTasks(void)
{
    FrameTask* list = (FrameTask*)InterlockedExchangePointer((PVOID volatile*)&g_taskList, nullptr);
    while (list)
    {
        FrameTask* next = list->next;
        InterlockedDecrement(&g_taskCount);
        __try { list->fn(nullptr, list->ctx); }
        __except (EXCEPTION_EXECUTE_HANDLER) { }
        HeapFree(GetProcessHeap(), 0, list);
        list = next;
    }
}

// ---------------------------------------------------------------- frame callback
// Runs on the GAME thread. Counting only. No IO, no allocation.

extern "C" void __cdecl Us100OnFrame(void* frameThis)
{
    g_frameThis = (uintptr_t)frameThis;
    InterlockedIncrement(&g_frames);
    if (g_taskCount > 0) DrainTasks();
}

// ---------------------------------------------------------------- hook

static void* BuildTrampoline(void* where, uintptr_t pump)
{
    BYTE* p = (BYTE*)where;
    BYTE code[] = {
        0x51, 0x52, 0x41, 0x50, 0x41, 0x51, 0x41, 0x52, 0x41, 0x53,
        0x48, 0x83, 0xEC, 0x28,
        0x48, 0xB8, 0,0,0,0,0,0,0,0,
        0xFF, 0xD0,
        0x48, 0x83, 0xC4, 0x28,
        0x41, 0x5B, 0x41, 0x5A, 0x41, 0x59, 0x41, 0x58, 0x5A, 0x59,
        0x48, 0xB8, 0,0,0,0,0,0,0,0,
        0xFF, 0xE0
    };
    memcpy(p, code, sizeof(code));
    uintptr_t cb = (uintptr_t)&Us100OnFrame;
    memcpy(p + 16, &cb, 8);
    memcpy(p + 42, &pump, 8);          // imm64 of the second mov rax starts at +42
    FlushInstructionCache(GetCurrentProcess(), p, sizeof(code));
    return p;
}

static bool InstallFrameHook(void)
{
    uintptr_t site = (uintptr_t)g_base + RVA_CALL_SITE;
    uintptr_t pump = (uintptr_t)g_base + RVA_PUMP;
    g_pumpAddr = pump;

    if (*(BYTE*)site != 0xE8) { LogFmt("[hook] site 0x%p is not E8", (void*)site); return false; }
    int32_t rel = *(int32_t*)(site + 1);
    if ((uintptr_t)(site + 5 + (intptr_t)rel) != pump) { LogFmt("[hook] target mismatch"); return false; }

    SYSTEM_INFO si;
    GetSystemInfo(&si);
    uintptr_t page = site & ~(uintptr_t)(si.dwAllocationGranularity - 1);
    g_relay = nullptr;
    for (uintptr_t delta = 0x01000000; delta < 0x60000000ull; delta += 0x01000000)
    {
        void* m = VirtualAlloc((void*)(page + delta), 0x1000, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
        if (m) { g_relay = (BYTE*)m; break; }
        if (delta > 0x20000000ull) break;
    }
    if (!g_relay) { LogRaw("[hook] no relay page within 2GB"); return false; }

    g_trampoline = BuildTrampoline(g_relay, pump);

    DWORD old = 0;
    if (!VirtualProtect((void*)site, 8, PAGE_EXECUTE_READWRITE, &old)) { LogRaw("[hook] VirtualProtect failed"); return false; }
    int64_t nr = (int64_t)((uintptr_t)g_trampoline - (site + 5));
    if (nr > INT32_MAX || nr < INT32_MIN) { VirtualProtect((void*)site, 8, old, &old); LogRaw("[hook] relay too far"); return false; }
    int32_t r32 = (int32_t)nr;
    memcpy((void*)(site + 1), &r32, 4);
    FlushInstructionCache(GetCurrentProcess(), (void*)site, 5);
    VirtualProtect((void*)site, 8, old, &old);

    g_hooked = true;
    LogFmt("[hook] installed site=0x%p relay=0x%p pump=0x%p", (void*)site, g_trampoline, (void*)pump);
    return true;
}

static void RemoveFrameHook(void)
{
    if (!g_hooked) return;
    uintptr_t site = (uintptr_t)g_base + RVA_CALL_SITE;
    uintptr_t pump = (uintptr_t)g_base + RVA_PUMP;
    DWORD old = 0;
    if (VirtualProtect((void*)site, 8, PAGE_EXECUTE_READWRITE, &old))
    {
        int32_t r32 = (int32_t)((int64_t)(pump - (site + 5)));
        memcpy((void*)(site + 1), &r32, 4);
        FlushInstructionCache(GetCurrentProcess(), (void*)site, 5);
        VirtualProtect((void*)site, 8, old, &old);
    }
    if (g_relay) { VirtualFree(g_relay, 0, MEM_RELEASE); g_relay = nullptr; }
    g_trampoline = nullptr;
    g_hooked = false;
    LogRaw("[hook] removed");
}

// ---------------------------------------------------------------- L6 transport: GM pipe

// Resolve the GM pipe. Enumerating \\.\pipe\ from inside DNF is unreliable
// (the client hooks the file APIs), so the deploy step drops the exact pipe
// name into 100Plugins\us100_pipe.txt and we prefer that.
static bool ReadPipeNameFile(WCHAR* out, int cch)
{
    WCHAR path[MAX_PATH];
    DWORD n = GetModuleFileNameW(g_base, path, MAX_PATH);
    if (n == 0) return false;
    WCHAR* slash = wcsrchr(path, L'\\');
    if (!slash) return false;
    slash[1] = 0;
    wcscat_s(path, MAX_PATH, L"100Plugins\\us100_pipe.txt");

    HANDLE h = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                           OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    char buf[256] = {0};
    DWORD got = 0;
    ReadFile(h, buf, sizeof(buf) - 1, &got, nullptr);
    CloseHandle(h);
    if (got == 0) return false;
    while (got > 0 && (buf[got-1] == '\r' || buf[got-1] == '\n' || buf[got-1] == ' ')) buf[--got] = 0;
    if (got == 0) return false;
    if (got != 34 || memcmp(buf, "DNF100-GM-", 10) ||
        strspn(buf + 10, "0123456789ABCDEF") != 24) return false;
    return MultiByteToWideChar(CP_UTF8, 0, buf, -1, out, cch) > 0;
}

static DWORD lastGmError = 0;
static bool GmCall(const char* json, char* reply, DWORD replySize)
{
    WCHAR full[600];
    WCHAR pipeName[256] = {};
    if (ReadPipeNameFile(pipeName, 256))
    {
        _snwprintf_s(full, 600, _TRUNCATE, L"\\\\.\\pipe\\%s", pipeName);
    }
    else
    {
#if defined(CN100_SHORTCUTS)
        lastGmError = ERROR_INVALID_NAME;
        return false; // Only the local channel configured by this workspace's launcher.
#else
        WIN32_FIND_DATAW fd;
        HANDLE ff = FindFirstFileW(L"\\\\.\\pipe\\DNF100-GM-*", &fd);
        if (ff == INVALID_HANDLE_VALUE) { lastGmError = 1001; return false; }
        _snwprintf_s(full, 600, _TRUNCATE, L"\\\\.\\pipe\\%s", fd.cFileName);
        FindClose(ff);
#endif
    }

    HANDLE h = INVALID_HANDLE_VALUE;
    for (int attempt = 0; attempt < 12; attempt++)
    {
        h = CreateFileW(full, GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
        if (h != INVALID_HANDLE_VALUE) break;
        DWORD err = GetLastError();
#if defined(CN100_SHORTCUTS)
        if (attempt >= 4 || (err != ERROR_PIPE_BUSY && err != ERROR_FILE_NOT_FOUND)) break;
        if (err != ERROR_PIPE_BUSY || !WaitNamedPipeW(full, 35)) Sleep(12);
#else
        if (err == ERROR_PIPE_BUSY) WaitNamedPipeW(full, 800);
        else Sleep(400);
#endif
    }
    if (h == INVALID_HANDLE_VALUE) { lastGmError = GetLastError(); return false; }

    bool ok = false;
    int32_t len = (int32_t)strlen(json);
    DWORD io = 0;
    if (WriteFile(h, &len, 4, &io, nullptr) && io == 4 &&
        WriteFile(h, json, (DWORD)len, &io, nullptr) && io == (DWORD)len)
    {
        FlushFileBuffers(h);
        int32_t rlen = 0;
        if (ReadFile(h, &rlen, 4, &io, nullptr) && io == 4 && rlen > 0 && rlen < (int32_t)replySize)
        {
            DWORD total = 0;
            ok = true;
            while (total < (DWORD)rlen)
            {
                DWORD got = 0;
                if (!ReadFile(h, reply + total, (DWORD)rlen - total, &got, nullptr) || got == 0) { ok = false; break; }
                total += got;
            }
            if (ok) reply[rlen] = 0;
        }
    }
    CloseHandle(h);
    return ok;
}

// tiny field reader for the replies we produce ourselves
static bool JsonInt(const char* json, const char* key, int* out)
{
    char pat[96];
    _snprintf_s(pat, sizeof(pat), _TRUNCATE, "\"%s\":", key);
    const char* p = strstr(json, pat);
    if (!p) return false;
    p += strlen(pat);
    while (*p == ' ') p++;
    if (*p < '0' || *p > '9') return false;
    *out = atoi(p);
    return true;
}

// ---------------------------------------------------------------- L5 settings

static void SetMessage(const char* m)
{
    _snprintf_s(g_message, sizeof(g_message), _TRUNCATE, "%s", m);
}

// The object's +0x08 turned out to be a template/type id, not the character id.
// Ask the server which character is actually online instead.
static uint32_t QueryOnlineCharacter(void)
{
#if defined(CN100_SHORTCUTS)
    char rep[512];
    int id = 0;
    if (GmCall("{\"operation\":\"convenience-shortcut\",\"payload\":{\"action\":\"current\"}}",
               rep, sizeof(rep)) && JsonInt(rep, "cid", &id) && id > 0) return (uint32_t)id;
    return 0;
#else
    char rep[8192];
    if (!GmCall("{\"operation\":\"characters\",\"payload\":{}}", rep, sizeof(rep))) return 0;
    const char* p = rep;
    while ((p = strstr(p, "\"online\":true")) != nullptr)
    {
        const char* start = p - 512;
        if (start < rep) start = rep;
        for (const char* q = p; q >= start; q--)
        {
            if (q - start >= 14 && _strnicmp(q - 14, "\"characterId\":", 14) == 0)
            {
                int id = atoi(q);
                if (id > 0) return (uint32_t)id;
                break;
            }
        }
        p += 13;
    }
    return 0;
#endif
}

static void ConvenienceLoad(void)
{
    if (g_charId == 0) { SetMessage("no character"); return; }
    char req[256];
    _snprintf_s(req, sizeof(req), _TRUNCATE,
                "{\"operation\":\"convenience-get\",\"payload\":{\"characterId\":%u}}", g_charId);
    char rep[4096];
    g_phase = US100_SET_LOADING;
    if (!GmCall(req, rep, sizeof(rep)))
    {
        g_phase = US100_SET_FAILED;
        SetMessage("server unreachable");
        { char m[64]; _snprintf_s(m, sizeof(m), _TRUNCATE, "[conv] load failed: pipe err=%lu", lastGmError); LogRaw(m); }
        return;
    }
    if (strstr(rep, "\"found\":true"))
    {
        int v = 0;
        if (JsonInt(rep, SETTING_KEY, &v)) { g_draft = v ? 1 : 0; g_confirmed = g_draft; }
        else { g_draft = 0; g_confirmed = 0; }
        g_phase = US100_SET_READY;
        SetMessage("loaded");
    }
    else
    {
        g_draft = 0; g_confirmed = 0;
        g_phase = US100_SET_READY;
        SetMessage("no saved value");
    }
    LogFmt("[conv] load cid=%u found=%d draft=%d confirm=%d", g_charId,
           (g_phase == US100_SET_READY) ? 1 : 0, g_draft, g_confirmed);
}

static void ConvenienceSave(void)
{
    if (g_charId == 0) { SetMessage("no character"); return; }
    char req[256];
    _snprintf_s(req, sizeof(req), _TRUNCATE,
                "{\"operation\":\"convenience-set\",\"payload\":{\"characterId\":%u,\"settings\":{\"%s\":%d}}}",
                g_charId, SETTING_KEY, g_draft);
    char rep[4096];
    g_phase = US100_SET_PENDING;
    g_pendingAt = GetTickCount();
    SetMessage("saving...");
    if (!GmCall(req, rep, sizeof(rep)))
    {
        g_phase = US100_SET_FAILED;
        SetMessage("server unreachable");
        { char m[64]; _snprintf_s(m, sizeof(m), _TRUNCATE, "[conv] save failed: pipe err=%lu", lastGmError); LogRaw(m); }
        return;
    }
    if (strstr(rep, "\"saved\":true"))
    {
        g_confirmed = g_draft;
        g_phase = US100_SET_SAVED;
        SetMessage("saved");
        LogFmt("[conv] save ok cid=%u value=%d", g_charId, g_confirmed);
    }
    else
    {
        g_phase = US100_SET_FAILED;
        SetMessage("save rejected");
        LogFmt("[conv] save rejected: %.120s", rep);
    }
}

static void ConvenienceTick(void)
{
    // draft differs from confirmed -> pending indicator
    if (g_phase == US100_SET_READY && g_draft != g_confirmed) SetMessage("pending save");
    if (g_phase == US100_SET_SAVED && g_draft != g_confirmed) SetMessage("pending save");
    // request timeout
    if (g_phase == US100_SET_PENDING && (GetTickCount() - g_pendingAt) > 5000)
    {
        g_phase = US100_SET_FAILED;
        SetMessage("no reply (timeout)");
        LogRaw("[conv] save timeout");
    }
}

// ---------------------------------------------------------------- L4 controls

struct Control {
    const char* id;
    int x, y, w, h;
    int kind;                 // 0 = switch, 1 = button
    void (*click)();
};

static void OnToggleSelfTest(void)
{
    g_draft = g_draft ? 0 : 1;
    LogFmt("[ui] toggle -> draft=%d (confirmed=%d)", g_draft, g_confirmed);
    ConvenienceSave();
}

static void OnReload(void)
{
    LogRaw("[ui] reload clicked");
    ConvenienceLoad();
}

static Control g_controls[] = {
    { "selfTest", 40, 40, 160, 26, 0, OnToggleSelfTest },
    { "reload",   40, 74, 160, 26, 1, OnReload },   // re-pull settings from the server
};
static const int CONTROL_COUNT = (int)(sizeof(g_controls) / sizeof(g_controls[0]));

static HWND GameWindow(void)
{
    HWND h = GetForegroundWindow();
    if (!h) return nullptr;
    DWORD pid = 0;
    GetWindowThreadProcessId(h, &pid);
    return (pid == GetCurrentProcessId()) ? h : nullptr;
}

static bool HitTest(const Control& c, POINT ptClient)
{
    return ptClient.x >= c.x && ptClient.x < c.x + c.w &&
           ptClient.y >= c.y && ptClient.y < c.y + c.h;
}

static void UiTick(void)
{
    HWND hwnd = GameWindow();
    if (!hwnd) return;

    POINT pt;
    if (!GetCursorPos(&pt)) return;
    ScreenToClient(hwnd, &pt);

    bool down = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;
    static bool wasDown = false;

    if (down && !wasDown)
    {
        for (int i = 0; i < CONTROL_COUNT; i++)
        {
            if (HitTest(g_controls[i], pt))
            {
                LogFmt("[ui] click %s at (%ld,%ld)", g_controls[i].id, pt.x, pt.y);
                if (g_controls[i].click) g_controls[i].click();
                break;
            }
        }
    }
    wasDown = down;
}

// ---------------------------------------------------------------- network tap
#if !defined(CN100_SHORTCUTS)
// IAT hook on WS2_32 send (ordinal #19) and recv (ordinal #16).
// Every packet in and out passes through these two slots, so we see real traffic
// regardless of which internal layer builds the packet.

static const uintptr_t RVA_IAT_SEND = 0x05E53048;   // WS2_32 #19 send
static const uintptr_t RVA_IAT_RECV = 0x05E53140;   // WS2_32 #16 recv

#define NET_BUF_SIZE 512
struct NetSample {
    DWORD     tick;
    uint32_t  dir;        // 0 = recv, 1 = send
    uint32_t  len;
    uint8_t   head[256];
};
static NetSample g_netBuf[NET_BUF_SIZE];
static volatile LONG g_netCount = 0;
static LONG g_netWritten = 0;
static bool g_netHooked = false;
static uint32_t (__fastcall *g_crcFn)(const void*, int) = nullptr;
static uintptr_t g_socket = 0;
static volatile LONG g_seq = 0;
static const uintptr_t RVA_CRC = 0x04950370;   // checksum(buf, len) used by the packet builder

typedef int (WINAPI *SendFn)(uintptr_t, const char*, int, int);
typedef int (WINAPI *RecvFn)(uintptr_t, char*, int, int);
static SendFn g_origSend = nullptr;
static RecvFn g_origRecv = nullptr;

static void RecordPacket(uint32_t dir, const char* buf, int len)
{
    if (!buf || len <= 0) return;
    LONG n = InterlockedIncrement(&g_netCount) - 1;
    NetSample& s = g_netBuf[n % NET_BUF_SIZE];
    s.tick = GetTickCount();
    s.dir = dir;
    s.len = (uint32_t)len;
    SIZE_T copy = (SIZE_T)len < sizeof(s.head) ? (SIZE_T)len : sizeof(s.head);
    __try { memcpy(s.head, buf, copy); }
    __except (EXCEPTION_EXECUTE_HANDLER) { }
    if (copy < sizeof(s.head)) memset(s.head + copy, 0, sizeof(s.head) - copy);
}

static int WINAPI HookSend(uintptr_t s, const char* buf, int len, int flags)
{
    RecordPacket(1, buf, len);
    int r = g_origSend(s, buf, len, flags);
    // only remember a socket that actually carried a game packet successfully
    if (r > 0 && s && len >= 13 && buf[0] == 1)
    {
        g_socket = s;
        LONG seq = (BYTE)buf[11] | ((BYTE)buf[12] << 8);
        if (seq > g_seq) g_seq = seq;
    }
    return r;
}

// ---- TCP stream reassembly for recv ----
// recv() returns arbitrary chunks; a packet is [13B header][len field at +3].
// We buffer per socket and emit complete packets so the inventory rows (op13/op14)
// can be parsed instead of looking at torn fragments.
struct RecvStream { uintptr_t sock; DWORD len; BYTE buf[8192]; };
static RecvStream g_streams[4];

static void EmitPacket(const BYTE* pkt, int total)
{
    uint16_t op = (uint16_t)(pkt[1] | (pkt[2] << 8));
    BYTE cls = pkt[0];

    // dump the body alone for inventory packets so offsets are unambiguous
    if ((op == 13 || op == 14) && total > 16)
    {
        int bodyLen = total - 16;
        char bh[3 * 64 + 1];
        bh[0] = 0;
        int n = bodyLen < 64 ? bodyLen : 64;
        for (int k = 0; k < n; k++)
        {
            char b[4];
            _snprintf_s(b, sizeof(b), _TRUNCATE, "%02X", pkt[16 + k]);
            strcat_s(bh, sizeof(bh), b);
        }
        char line[320];
        _snprintf_s(line, sizeof(line), _TRUNCATE, "[inv] cls=%u op=%u total=%d bodyLen=%d body=%s",
                    (unsigned)cls, (unsigned)op, total, bodyLen, bh);
        LogRaw(line);
    }
    // record the full packet (opcode + body) so callers can parse rows
    LONG n = InterlockedIncrement(&g_netCount) - 1;
    NetSample& s2 = g_netBuf[n % NET_BUF_SIZE];
    s2.tick = GetTickCount();
    s2.dir = 0;
    s2.len = (uint32_t)total;
    WORD opw = op;
    memcpy(s2.head, &opw, 2);
    SIZE_T copy = (SIZE_T)total < sizeof(s2.head) - 2 ? (SIZE_T)total : sizeof(s2.head) - 2;
    __try { memcpy(s2.head + 2, pkt, copy); }
    __except (EXCEPTION_EXECUTE_HANDLER) { }
}

static void FeedStream(uintptr_t sock, const BYTE* data, int n)
{
    RecvStream* st = nullptr;
    for (int i = 0; i < 4; i++)
    {
        if (g_streams[i].sock == sock) { st = &g_streams[i]; break; }
    }
    if (!st)
    {
        for (int i = 0; i < 4; i++)
            if (g_streams[i].sock == 0) { st = &g_streams[i]; st->sock = sock; st->len = 0; break; }
    }
    if (!st) return;

    for (int i = 0; i < n; i++)
    {
        if (st->len >= sizeof(st->buf)) { st->len = 0; }
        st->buf[st->len++] = data[i];
    }

    // S2C frame (from Wire.EncodeServer): [0]=cls(0..3) [1..2]=opcode LE
    // [3..6]=total LE [7..10]=crc [11..12]=seq [13..15]=pad, body at +0x10.
    // recv() may start mid-frame, so scan forward for a plausible frame start.
    for (;;)
    {
        if (st->len < 16) break;

        int start = -1;
        for (int o = 0; o + 16 <= st->len; o++)
        {
            BYTE cls = st->buf[o];
            if (cls > 3) continue;
            uint32_t total = *(uint32_t*)(st->buf + o + 3);
            if (total < 16 || total > 4096) continue;
            if (total > (uint32_t)st->len - (uint32_t)o) continue;
            start = o;
            break;
        }
        if (start < 0)
        {
            // no sync point yet: keep the tail, drop the rest
            if (st->len > 32) { memmove(st->buf, st->buf + st->len - 16, 16); st->len = 16; }
            break;
        }
        if (start > 0)
        {
            memmove(st->buf, st->buf + start, st->len - start);
            st->len -= start;
        }
        uint32_t total2 = *(uint32_t*)(st->buf + 3);
        if ((DWORD)st->len < total2) break;
        EmitPacket(st->buf, (int)total2);
        memmove(st->buf, st->buf + total2, st->len - total2);
        st->len -= total2;
    }
}

static int WINAPI HookRecv(uintptr_t s, char* buf, int len, int flags)
{
    int n = g_origRecv(s, buf, len, flags);
    if (n > 0) FeedStream(s, (const BYTE*)buf, n);
    return n;
}

static bool InstallNetTap(void)
{
    uintptr_t slotSend = (uintptr_t)g_base + RVA_IAT_SEND;
    uintptr_t slotRecv = (uintptr_t)g_base + RVA_IAT_RECV;

    DWORD old = 0;
    if (!VirtualProtect((void*)slotSend, 8, PAGE_READWRITE, &old))
    {
        LogRaw("[net] VirtualProtect(send slot) failed");
        return false;
    }
    g_origSend = *(SendFn*)slotSend;
    *(void**)slotSend = (void*)&HookSend;

    g_origRecv = *(RecvFn*)slotRecv;
    *(void**)slotRecv = (void*)&HookRecv;

    VirtualProtect((void*)slotSend, 8, old, &old);

    if (!g_origSend || !g_origRecv)
    {
        LogRaw("[net] original send/recv not resolved");
        return false;
    }
    g_crcFn = (uint32_t(__fastcall*)(const void*, int))((uintptr_t)g_base + RVA_CRC);
    g_netHooked = true;
    LogFmt("[net] IAT tap installed send->0x%p recv->0x%p crc=0x%p", (void*)g_origSend, (void*)g_origRecv, (void*)g_crcFn);
    return true;
}

static void RemoveNetTap(void)
{
    if (!g_netHooked) return;
    uintptr_t slotSend = (uintptr_t)g_base + RVA_IAT_SEND;
    uintptr_t slotRecv = (uintptr_t)g_base + RVA_IAT_RECV;
    DWORD old = 0;
    if (VirtualProtect((void*)slotSend, 8, PAGE_READWRITE, &old))
    {
        *(void**)slotSend = (void*)g_origSend;
        *(void**)slotRecv = (void*)g_origRecv;
        VirtualProtect((void*)slotSend, 8, old, &old);
    }
    g_netHooked = false;
    LogRaw("[net] IAT tap removed");
}

// Build and send one packet using the game's own checksum routine.
// Layout: [0]dir=1 [1..2]opcode BE [3..6]total LE [7..10]crc [11..12]seq LE [13..]payload
static bool SendRawPacket(uint16_t opcode, const void* payload, uint32_t payloadLen)
{
    if (!g_socket || !g_origSend || !g_crcFn) return false;
    uint32_t total = 13 + payloadLen;
    if (total > 1400) return false;

    BYTE buf[1400];
    buf[0] = 1;
    buf[1] = (BYTE)(opcode & 0xFF);          // opcode is little-endian on the wire
    buf[2] = (BYTE)((opcode >> 8) & 0xFF);
    *(uint32_t*)(buf + 3) = total;
    LONG seq = InterlockedIncrement(&g_seq) & 0xFFFF;
    buf[11] = (BYTE)(seq & 0xFF);
    buf[12] = (BYTE)((seq >> 8) & 0xFF);
    if (payloadLen && payload) memcpy(buf + 13, payload, payloadLen);
    uint32_t crc = 0;
    __try { crc = g_crcFn(buf + 11, (int)(total - 11)); }
    __except (EXCEPTION_EXECUTE_HANDLER) { LogRaw("[tx] crc fault"); return false; }
    *(uint32_t*)(buf + 7) = crc;

    int r = g_origSend(g_socket, (const char*)buf, (int)total, 0);
    LogFmt("[tx] op=%04X total=%u seq=%u crc=0x%08X -> %d", opcode, total, (unsigned)seq, crc, r);
    return r == (int)total;
}

static void FlushNetSamples(void)
{
    LONG total = g_netCount;
    if (total == g_netWritten) return;
    LONG from = g_netWritten;
    if (total - from > NET_BUF_SIZE) from = total - NET_BUF_SIZE;
    for (LONG i = from; i < total; i++)
    {
        NetSample& s = g_netBuf[i % NET_BUF_SIZE];
        char hex[3 * 48 + 1];
        hex[0] = 0;
        int n = s.len < 48 ? (int)s.len : 48;
        for (int k = 0; k < n; k++)
        {
            char b[4];
            _snprintf_s(b, sizeof(b), _TRUNCATE, "%02X", s.head[k]);
            strcat_s(hex, sizeof(hex), b);
        }
        if (s.dir == 0)
        {
            uint16_t op = *(uint16_t*)s.head;
            int bodyLen = (int)s.len - 16;
            LogFmt("[rx] op=%u(%04X) total=%u body=%d %s", op, op, s.len, bodyLen, hex);
        }
        else
            LogFmt("[net] S> len=%u %s", s.len, hex);

        // verify the game CRC against the on-wire checksum (first few send packets only)
        static int checked = 0;
        if (checked < 6 && s.dir == 1 && g_crcFn && s.len >= 13)
        {
            __try
            {
                uint32_t expect = *(uint32_t*)(s.head + 7);
                uint32_t calc = g_crcFn(s.head + 11, (int)s.len - 11);
                LogFmt("[crc] len=%u op=%04X expect=0x%08X calc=0x%08X %s",
                       s.len, (unsigned)(s.head[1] | (s.head[2] << 8)), expect, calc,
                       (calc == expect) ? "MATCH" : "DIFF");
                checked++;
            }
            __except (EXCEPTION_EXECUTE_HANDLER) { LogRaw("[crc] probe faulted"); checked = 99; }
        }
    }
    g_netWritten = total;
}
#else
static void RemoveNetTap(void) {}
#endif
// ---------------------------------------------------------------- L1 modules

struct Module {
    const char* name;
    bool (*init)();
    void (*frame)(uint64_t frameIndex);
    void (*tick)();
    void (*shutdown)();
};

// --- module: frame watch
static bool ModFrameInit(void) { LogRaw("[mod] frame-watch init"); return true; }
static void ModFrameTick(void) { }
static void ModFrameShutdown(void) { LogRaw("[mod] frame-watch shutdown"); }

// --- module: character watch (scans for the player object once the game is live)
static bool RegionLooksLikeOurLog(BYTE* p, SIZE_T n)
{
    bool self = false;
    __try
    {
        SIZE_T limit = n > 0x100000 ? 0x100000 : n;
        for (SIZE_T k = 0; k + 7 < limit; k++)
            if (p[k] == '[' && p[k+1] == 'u' && p[k+2] == 's' && p[k+3] == '1' &&
                p[k+4] == '0' && p[k+5] == '0' && p[k+6] == ']') { self = true; break; }
    }
    __except (EXCEPTION_EXECUTE_HANDLER) { self = true; }
    return self;
}

static uintptr_t ScanPlayerObject(void)
{
    if (!g_base) return 0;
    uintptr_t target = (uintptr_t)g_base + VT_PLAYER_RVA;
    MEMORY_BASIC_INFORMATION mbi;
    BYTE* addr = (BYTE*)0x10000;
    BYTE* limit = (BYTE*)0x00007FFFFFFEFFFFULL;
    uintptr_t found = 0;

    while (addr < limit && found == 0)
    {
        if (VirtualQuery(addr, &mbi, sizeof(mbi)) != sizeof(mbi)) break;
        bool ok = (mbi.State == MEM_COMMIT) && mbi.Type == MEM_PRIVATE &&
                  (mbi.Protect & (PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY)) &&
                  !(mbi.Protect & PAGE_GUARD);
        if (ok && mbi.RegionSize >= 0x40)
        {
            BYTE* p = (BYTE*)mbi.BaseAddress;
            SIZE_T n = mbi.RegionSize;
            if (!RegionLooksLikeOurLog(p, n))
            {
                __try
                {
                    for (SIZE_T i = 0; i + 8 <= n; i += 8)
                    {
                        if (*(uintptr_t*)(p + i) == target) { found = (uintptr_t)(p + i); break; }
                    }
                }
                __except (EXCEPTION_EXECUTE_HANDLER) { }
            }
        }
        addr = (BYTE*)mbi.BaseAddress + mbi.RegionSize;
    }
    return found;
}

static bool ModCharInit(void) { LogRaw("[mod] character-watch init"); return true; }

static void ModCharTick(void)
{
    // Ask the server which character is online; the in-memory scan was unreliable
    // (DNF hooks file/memory APIs) and the character id is server-side truth anyway.
    if (g_hooked && g_frames < 120) return;
    DWORD now = GetTickCount();
    if (g_lastScan != 0 && (now - g_lastScan) < 3000) return;
    g_lastScan = now;

    uint32_t id = QueryOnlineCharacter();
    if (id == 0) { g_charId = 0; return; }
    if (id != g_charId)
    {
        g_charId = id;
        LogFmt("[mod] online character id=%u", id);
#if !defined(CN100_SHORTCUTS)
        ConvenienceLoad();
#endif
    }
}
static void ModCharShutdown(void) { LogRaw("[mod] character-watch shutdown"); }

// --- module: convenience (setting state machine + control list; self-test only)
static bool ModConvInit(void) { LogRaw("[mod] convenience init"); return true; }
static void ModConvTick(void) { ConvenienceTick(); UiTick(); }
static void ModConvShutdown(void) { LogRaw("[mod] convenience shutdown"); }

#if defined(CN100_SHORTCUTS)
static ShortcutTickFn g_shortcuts = nullptr;
static bool ModShortcutsInit()
{
    WCHAR path[MAX_PATH] = {};
    DWORD len = GetModuleFileNameW(g_base, path, MAX_PATH);
    if (!len || len >= MAX_PATH) return true;
    WCHAR* slash = wcsrchr(path, L'\\');
    if (!slash || slash - path + 40 >= MAX_PATH) return true;
    slash[1] = 0;
    wcscat_s(path, L"100Plugins\\us100_shortcuts.dll");
    HMODULE plugin = LoadLibraryExW(path, nullptr,
        LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (plugin) g_shortcuts = reinterpret_cast<ShortcutTickFn>(GetProcAddress(plugin, "US100ShortcutsTick"));
    LogRaw(g_shortcuts ? "[shortcuts] v1 loaded" : "[shortcuts] optional DLL missing or incompatible");
    return true;
}

static void ModShortcutsTick()
{
    if (!g_shortcuts || (g_hooked && g_frames < 120)) return;
    const ShortcutHostV1 host{ sizeof(ShortcutHostV1), g_charId, GameWindow(), GmCall, LogRaw };
    g_shortcuts(&host);
}
#endif

static const Module g_modules[] = {
    { "frame-watch",    ModFrameInit, nullptr,     ModFrameTick,     ModFrameShutdown },
    { "character",      ModCharInit,  nullptr,     ModCharTick,      ModCharShutdown },
#if defined(CN100_SHORTCUTS)
    { "shortcuts",      ModShortcutsInit, nullptr, ModShortcutsTick, nullptr },
#else
    { "convenience",    ModConvInit,  nullptr,     ModConvTick,      ModConvShutdown },
#endif
};
static const int MODULE_COUNT = (int)(sizeof(g_modules) / sizeof(g_modules[0]));

static bool ModulesStart(void)
{
    LogFmt("[mod] starting %d modules", MODULE_COUNT);
    for (int i = 0; i < MODULE_COUNT; i++)
    {
        bool ok = true;
        __try { ok = g_modules[i].init ? g_modules[i].init() : true; }
        __except (EXCEPTION_EXECUTE_HANDLER) { ok = false; }
        LogFmt("[mod] %s init=%s", g_modules[i].name, ok ? "ok" : "failed");
        if (!ok) return false;
    }
    return true;
}

static void ModulesStop(void)
{
    for (int i = MODULE_COUNT - 1; i >= 0; i--)
    {
        __try { if (g_modules[i].shutdown) g_modules[i].shutdown(); }
        __except (EXCEPTION_EXECUTE_HANDLER) { }
    }
}

static void ModulesTick(void)
{
    for (int i = 0; i < MODULE_COUNT; i++)
    {
        __try { if (g_modules[i].tick) g_modules[i].tick(); }
        __except (EXCEPTION_EXECUTE_HANDLER) { }
    }
}

// ---------------------------------------------------------------- heartbeat thread

static LONG g_lastBeat = 0;

static DWORD WINAPI HeartbeatThread(LPVOID)
{
    for (;;)
    {
#if defined(CN100_SHORTCUTS)
        Sleep(12);
#else
        Sleep(100);
#endif
        if (g_shutdown) break;

        ModulesTick();
#if !defined(CN100_SHORTCUTS)
        FlushNetSamples();

        // one-shot self test: after we have seen real traffic, send a heartbeat
        {
            static bool selfTest = false;
            if (!selfTest && g_netCount > 6 && g_socket)
            {
                selfTest = true;
                LogRaw("[tx] self-test: sending 0xF604 heartbeat");
                SendRawPacket(0x04F6, nullptr, 0);   // 1270 = heartbeat the server knows
            }
        }

#endif
        // 5s heartbeat
        LONG f = g_frames;
        static DWORD lastLog = 0;
        DWORD now = GetTickCount();
        if (lastLog == 0 || (now - lastLog) >= 5000)
        {
            lastLog = now;
            LogFmt("[beat] frames=%ld (+%ld) cid=%u phase=%d draft=%d confirm=%d msg=%s tasks=%ld",
                   f, f - g_lastBeat, g_charId, g_phase, g_draft, g_confirmed, g_message, g_taskCount);
            g_lastBeat = f;
        }
    }
#if defined(CN100_SHORTCUTS)
    if (g_shortcuts) g_shortcuts(nullptr);
#endif
    return 0;
}

// ---------------------------------------------------------------- init

static DWORD WINAPI InitThread(LPVOID)
{
    if (InterlockedCompareExchange(&g_initState, 1, 0) != 0) return 0;

    g_base = GetModuleHandleW(nullptr);
    LogFmt("[init] attached base=0x%p pid=%lu", (void*)g_base, GetCurrentProcessId());

    IMAGE_DOS_HEADER* dos = (IMAGE_DOS_HEADER*)g_base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) { LogRaw("[init] bad MZ"); InterlockedExchange(&g_initState, -1); return 0; }
    IMAGE_NT_HEADERS64* nth = (IMAGE_NT_HEADERS64*)((BYTE*)g_base + dos->e_lfanew);
    DWORD stamp = nth->FileHeader.TimeDateStamp;
    DWORD size = nth->OptionalHeader.SizeOfImage;
    LogFmt("[init] stamp=0x%08lX size=0x%08lX", stamp, size);
    const DWORD okay[] = { 0x0B945000u, 0x0B943000u };
    if (stamp != CLIENT_STAMP || (size != okay[0] && size != okay[1]))
    {
        LogRaw("[init] VERSION MISMATCH, hooks disabled");
        InterlockedExchange(&g_initState, -1);
        return 0;
    }

    MultiInstance::Install(g_base);
    // 典藏单机版只使用本区模块，不再启动旧版可选功能包。

    if (!InstallFrameHook())
    {
        LogRaw("[init] hook failed, modules still started (framework-only mode)");
    }
#if !defined(CN100_SHORTCUTS)
    InstallNetTap();
#endif

    if (!ModulesStart())
    {
        LogRaw("[init] module start failed");
        InterlockedExchange(&g_initState, -1);
        return 0;
    }

    InterlockedExchange(&g_initState, 2);
    LogRaw("[init] ready");
    HANDLE hb = CreateThread(nullptr, 0, HeartbeatThread, nullptr, 0, nullptr);
    if (hb) CloseHandle(hb);
    return 0;
}

// ---------------------------------------------------------------- api

static int32_t __cdecl Api_Initialize(void)
{
    if (InterlockedCompareExchange(&g_initState, 1, 0) == 0) InitThread(nullptr);
    for (int i = 0; i < 200 && g_initState == 1; i++) Sleep(10);
    if (g_initState == 2) return US100_OK;
    return (g_initState == -1) ? US100_E_HOOK : US100_E_NOTREADY;
}
static uint32_t __cdecl Api_Version(void) { return 10100; }
static int32_t __cdecl Api_Objects(Us100ClientObjects* out)
{
    if (!out || out->size < sizeof(Us100ClientObjects)) return US100_E_ARG;
    out->frameIndex = (uint64_t)g_frames;
    out->frameThis = g_frameThis;
    out->pumpFunc = g_pumpAddr;
    out->framesPerSec = 0;
    out->reserved0 = 0;
    out->charId = g_charId;
    out->charObj = g_charObj;
    out->settingDraft = (uint32_t)g_draft;
    out->settingConfirmed = (uint32_t)g_confirmed;
    out->settingPhase = (uint32_t)g_phase;
    out->moduleCount = (uint32_t)MODULE_COUNT;
    return US100_OK;
}
static int32_t __cdecl Api_Enqueue(Us100TaskFn fn, void* ctx) { return EnqueueTask(fn, ctx); }
static uint32_t __cdecl Api_QueueDepth(void) { return (uint32_t)g_taskCount; }
static void* __cdecl Api_ModuleBase(void) { return g_base; }
static int32_t __cdecl Api_HookCount(void) { return g_hooked ? 1 : 0; }
static int32_t __cdecl Api_Shutdown(void) { InterlockedExchange(&g_shutdown, 1); ModulesStop(); RemoveNetTap(); RemoveFrameHook(); return US100_OK; }
static int32_t __cdecl Api_Reserved(void) { return 0; }

static const Us100ClientApi g_api = {
    sizeof(Us100ClientApi),
    Api_Initialize, Api_Version, Api_Objects, Api_Enqueue,
    Api_QueueDepth, Api_ModuleBase, Api_HookCount, Api_Shutdown, Api_Reserved
};

extern "C" __declspec(dllexport) const Us100ClientApi* __cdecl US100GetClientApi(uint32_t abiVersion)
{
    (void)abiVersion;
    return &g_api;
}

// ---------------------------------------------------------------- dllmain

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID)
{
    switch (reason)
    {
    case DLL_PROCESS_ATTACH:
    {
        DisableThreadLibraryCalls(hModule);
        HANDLE t = CreateThread(nullptr, 0, InitThread, nullptr, 0, nullptr);
        if (t) CloseHandle(t);
        break;
    }
    case DLL_PROCESS_DETACH:
        InterlockedExchange(&g_shutdown, 1);
        RemoveNetTap();
        RemoveFrameHook();
        break;
    }
    return TRUE;
}
