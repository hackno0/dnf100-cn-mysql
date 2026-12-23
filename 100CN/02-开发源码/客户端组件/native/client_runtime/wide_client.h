#pragma once
// Private to shortcuts.cpp. Use only the existing, SHA-256 checked V1 host.
// No executable changes, auxiliary threads or file I/O on the frame thread.
#include "wide_town.h"
namespace WideClient {
using namespace WideView;
WideTown::Framing framing;

Option ReadOption(HMODULE owner) {
    wchar_t path[MAX_PATH]{};
    const DWORD length = GetModuleFileNameW(owner, path, MAX_PATH);
    if (!length || length >= MAX_PATH) return Option::Invalid;
    auto slash = wcsrchr(path, L'\\');
    constexpr wchar_t name[] = L"us100_widescreen.ini";
    if (!slash || slash + 1 - path + _countof(name) > MAX_PATH) return Option::Invalid;
    memcpy(slash + 1, name, sizeof(name));
    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_DELETE, nullptr,
        OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE)
        return GetLastError() == ERROR_FILE_NOT_FOUND ? Option::Wide : Option::Invalid;
    char data[16]{};
    DWORD count = 0;
    const BOOL ok = ReadFile(file, data, sizeof(data), &count, nullptr);
    CloseHandle(file);
    return ok ? Parse({data, count}) : Option::Invalid;
}

// 38.9.12.0 owns three separate sizes. The native resize path rebuilds MAIN
// and its effects, using the existing output dimensions for UI and UI_FULL.
struct Engine38 {
    static uintptr_t FindRoom(uintptr_t image, uintptr_t camera) {
        using CurrentRoom = uintptr_t (__fastcall*)(uintptr_t);
        return reinterpret_cast<CurrentRoom>(image + 0x01781F40)(camera);
    }
    static int Width(uintptr_t image, uintptr_t room) {
        using RoomWidth = int (__fastcall*)(uintptr_t);
        return reinterpret_cast<RoomWidth>(image + 0x02A86860)(room);
    }
    static int VerticalLimit(uintptr_t image, uintptr_t camera, uintptr_t room) {
        using Limit = int (__fastcall*)(uintptr_t,uintptr_t);
        return reinterpret_cast<Limit>(image + 0x017820A0)(camera,room);
    }
    static void Position(uintptr_t image,uintptr_t camera,int x,int y) {
        using MoveCamera = void (__fastcall*)(uintptr_t,int,int);
        reinterpret_cast<MoveCamera>(image+0x00904C20)(camera,x,y);
    }
    static bool SurfaceMatches(uintptr_t target, Size expected) {
        auto surface = At<IDirect3DSurface9*>(target);
        D3DSURFACE_DESC desc{};
        return surface && SUCCEEDED(surface->GetDesc(&desc)) &&
            desc.Width == UINT(expected.w) && desc.Height == UINT(expected.h);
    }
    static bool TextureMatches(uintptr_t texture, Size expected) {
        D3DSURFACE_DESC desc{};
        return texture && SUCCEEDED(reinterpret_cast<IDirect3DTexture9*>(texture)->GetLevelDesc(0,&desc)) &&
            desc.Width == UINT(expected.w) && desc.Height == UINT(expected.h);
    }
    static bool Cooperative(IDirect3DDevice9* device, HWND window) {
        D3DDEVICE_CREATION_PARAMETERS info{};
        return device && SUCCEEDED(device->GetCreationParameters(&info)) &&
            info.hFocusWindow == window && device->TestCooperativeLevel() == D3D_OK;
    }
    static bool Rebuild(uintptr_t image, uintptr_t g, UINT w, UINT h) {
        using Refresh = HRESULT (__fastcall*)(uintptr_t, UINT, UINT, bool);
        // Native completion at 04A0F962 returns 1. Negative HRESULTs fail.
        return reinterpret_cast<Refresh>(image + 0x04A0F7E0)(g,w,h,true) == 1;
    }
    static void Notify(uintptr_t image, uintptr_t root, Size s) {
        using ResizeRoot = void (__fastcall*)(uintptr_t, int, int);
        reinterpret_cast<ResizeRoot>(image + 0x04A29FD0)(root,s.w,s.h);
    }
};

template<class Engine> struct Graphics {
    uintptr_t image;
    HWND window;
    mutable const char* waiting = nullptr;
    static constexpr uintptr_t graphics = 0x091885B0;
    static constexpr uintptr_t scene = 0x08AAAEC0;
    static constexpr uintptr_t presentation = 0x0915C170;
    static constexpr uintptr_t cameraManager = 0x08D60998;

    template<typename T> static T Read(uintptr_t address) {
        return *reinterpret_cast<const volatile T*>(address);
    }
    View Display() const {
        return {Read<int>(image + 0x09C438B8), Read<int>(image + scene - 8),
            Read<int>(image + scene - 4), Read<int>(image + scene),
            Read<int>(image + scene + 4), Read<int>(image + scene + 8),
            Read<int>(image + scene + 12), 0, 0};
    }
    Coverage MapArt(uintptr_t camera,const View& v) const {
        __try { return Tiles::Measure<Engine>(image,camera,v.room,v.roomW); }
        __except (EXCEPTION_EXECUTE_HANDLER) { return {}; }
    }
    bool Room(View& v) const {
        const auto manager = Read<uintptr_t>(image + cameraManager);
        if (!manager || Read<int>(manager + 0x34) != v.aspect) return false;
        const auto index = Read<unsigned>(manager + 0x44);
        const auto first = Read<uintptr_t>(manager + 0x50);
        const auto end = Read<uintptr_t>(manager + 0x58);
        if (!first || end <= first || (end - first) % 8 ||
            index >= (end - first) / 8 || index >= 64) return false;
        const auto camera = Read<uintptr_t>(first + index * 8);
        if (!camera) return false;
        // Leave scripted zoom transitions to the game.
        if (!Read<BYTE>(manager + 0x30) && Read<float>(camera + 0x120) != 1.0f) return false;
        v.room = Engine::FindRoom(image,camera);
        if (!v.room) return false;
        v.roomW = Engine::Width(image,v.room);
        v.camera = camera;
        v.layout = At<uintptr_t>(v.room,0x2B88);
        v.place = framing.Detect<Engine>(image,v);
        if (v.aspect) v.art = MapArt(camera,v);
        // These locked towns have independent lower strips. The tile pass
        // alone can end 40 rows early even when the full scene is covered.
        v.coveredLock=v.rule>=0 && WideTown::rules[v.rule].action==WideTown::Lock;
        return v.roomW > 0;
    }
    WideTown::Change Align(const View& sample, const Controller& controller,Result result) const {
        framing.Observe(sample);
        if (sample.place==Place::Other) return {};
        if (sample.aspect==0) return framing.Native<Engine>(image,sample);
        if (controller.disabled) return {};
        if (result!=Result::None && result!=Result::Changed) return {};
        const Size size=sample.Desired();
        if (controller.owned.Current()!=size || !sample.SameOutput(controller.owned) ||
            (result==Result::None && sample.Current()!=size)) return {};
        auto live=sample;
        if (result==Result::Changed) {
            // A device rebuild can also dispatch a map or resolution change.
            live=Display();
            if (!live.SameOutput(sample) || live.Current()!=size || !Room(live) ||
                live.room!=sample.room || live.camera!=sample.camera ||
                live.layout!=sample.layout || live.place!=sample.place || live.rule!=sample.rule) return {};
        }
        if (live.rule<0 || WideTown::rules[live.rule].action==WideTown::FitTop || framing.Stable(live)) return {};
        if (!Ready(live)) return {};
        return framing.Apply<Engine>(image,live);
    }
    bool EffectsMatch(Size s) const {
        const auto fx = Read<uintptr_t>(image + graphics + 0x98);
        return fx && Read<int>(fx) == s.w && Read<int>(fx + 4) == s.h;
    }
    // Resolve the three live targets without requesting a new surface. The
    // magnifier is optional, and is checked only when the compositor uses it.
    bool TargetsMatch(const View& v, Size s) const {
        const auto renderer = Read<uintptr_t>(image + 0x0915C7B8);
        if (!renderer) return false;
        const auto head = At<uintptr_t>(renderer,0x140);
        const Size expected[]{s,{v.outputW,v.outputH},{v.uiW,v.uiH}};
        for (int id=1;id<=3;++id) {
            const auto target=Existing(head,id);
            if (!target || !Engine::SurfaceMatches(target,expected[id-1])) return false;
        }
        const auto magnifier=Read<uintptr_t>(image + graphics + 0x88);
        if (magnifier && At<BYTE>(magnifier) && At<BYTE>(magnifier,1) && At<uintptr_t>(magnifier,0x70)) {
            const int scale=At<int>(magnifier,8);
            if (scale < 1 || scale > 8 ||
                !Engine::TextureMatches(At<uintptr_t>(magnifier,0x68),{s.w*scale,s.h*scale})) return false;
        }
        return true;
    }
    // Mirror the active-scene getter. Look up key 1 without operator[],
    // which would insert a missing node and change the client's tree.
    uintptr_t SceneRoot() const {
        auto active = Read<uintptr_t>(image + 0x08D91C50);
        const auto game = Read<uintptr_t>(image + 0x08D91BB8);
        if (game) {
            const auto transition = Read<uintptr_t>(game + 0x138);
            if (transition) {
                const int index = Read<int>(transition + 0x85C);
                if (index < -1 || index > 36) return 0;
                if (index >= 0) active = Read<uintptr_t>(game + 0x128 + index * 8);
            }
        }
        if (!active) return 0;
        const auto vt = Read<uintptr_t>(active);
        if (!vt) return 0;
        const auto getter = Read<uintptr_t>(vt + 0xD8);
        if (getter != image + 0x02C6F7D0 && getter != image + 0x03B14180) return 0;
        const auto m = Read<uintptr_t>(active + (getter == image + 0x02C6F7D0 ? 0xB8 : 0x4D8));
        if (!m || Read<uintptr_t>(m) != image + 0x06CAC5C8) return 0;
        const auto head = Read<uintptr_t>(m + 0xD0);
        if (!head) return 0;
        const auto root = Existing(head,1);
        if (!root || Read<uintptr_t>(root) != image + 0x073F0530 ||
            Read<uintptr_t>(root + 0x180) != m) return 0;
        const auto w=Read<int>(root+0xA4), h=Read<int>(root+0xA8);
        return w>=800 && w<=1067 && h>=540 && h<=600 ? root : 0;
    }
    bool SyncRoot(Size s) const {
        const auto root = SceneRoot();
        if (!root) return false;
        if (Read<int>(root + 0xA4)==s.w && Read<int>(root+0xA8)==s.h) return true;
        // The bulk UI refresh also writes a player setting. Notify only MAIN.
        Engine::Notify(image,root,s);
        return Read<int>(root + 0xA4)==s.w && Read<int>(root+0xA8)==s.h;
    }
    bool Ready(const View& v) const {
        waiting = "graphics or effects not ready";
        const auto g = image + graphics;
        if (Read<uintptr_t>(g) != image + 0x073EBB10 || !Read<uintptr_t>(image + 0x0915C7B8) ||
            !Read<uintptr_t>(g + 0x88) || !Read<uintptr_t>(g + 0xA0) ||
            !EffectsMatch(v.Current())) return false;
        const auto w = Read<int>(g + 0x28), h = Read<int>(g + 0x2C);
        if (w > 0 && h > 0 && (w != v.outputW || h != v.outputH)) return false;
        const auto pw = Read<int>(image + presentation), ph = Read<int>(image + presentation + 4);
        if (pw < v.outputW || ph < v.outputH || pw > 16384 || ph > 16384) return false;
        waiting = "scene control not ready";
        const auto root = SceneRoot();
        if (!root) return false;
        auto device = Read<IDirect3DDevice9*>(image + 0x0915C168);
        waiting = "render window or device not ready";
        if (!Engine::Cooperative(device,window)) return false;
        waiting = "scene or UI surfaces not ready";
        if (!TargetsMatch(v,v.Current())) return false;
        waiting = nullptr;
        return StillOurs(v, v.Current());
    }
    bool StillOurs(const View& v, Size s) const {
        const auto current = Display();
        return current.SameOutput(v) && current.Current()==s;
    }
    bool Resize(const View& v, Size s) const {
        const auto pw = Read<UINT>(image + presentation), ph = Read<UINT>(image + presentation + 4);
        auto slot = reinterpret_cast<volatile int*>(image + scene);
        bool applied = false;
        __try {
            slot[0]=s.w;
            slot[1]=s.h;
            // Keep the current presentation size. Request a normal resize,
            // not device-loss recovery.
            applied = Engine::Rebuild(image,image + graphics,pw,ph) &&
                StillOurs(v,s) && EffectsMatch(s) && TargetsMatch(v,s) && SyncRoot(s);
        } __finally {
            if (AbnormalTermination() && StillOurs(v,s)) {
                slot[0]=v.sceneW;
                slot[1]=v.sceneH;
            }
        }
        return applied;
    }
};
using Graphics38 = Graphics<Engine38>;

Controller state;
struct Job {
    HWND window;
    DWORD owner;
    uint32_t character;
    Result result;
    Size from, to;
    int roomWidth;
    Coverage art;
    const char* waiting;
    WideTown::Change camera{};
};
Job job{};
enum : LONG { Idle, Queued, Executing, Done };
volatile LONG phase = Idle;
bool enabled = false;
ULONGLONG nextCheck = 0;
ULONGLONG nextReport = 0;

void Initialize(const ShortcutHostV1& host) {
    auto choice = ReadOption(module);
    enabled = choice == Option::Wide && GameNotice::runtime != nullptr;
    host.log(choice == Option::Invalid ? "[wide] unreadable option, original view" :
        choice == Option::Original ? "[wide] off, original view" :
        enabled ? "[wide] 1.3 map framing" : "[wide] unsupported client or frame API");
}

void Update() {
    auto api = GameNotice::runtime;
    job.waiting = "waiting for character and render thread";
    Us100ClientObjects objects{};
    objects.size = sizeof(objects);
    if (InterlockedCompareExchange(&GameNotice::stopping,0,0) || !api ||
        GetCurrentThreadId() != job.owner || api->objects(&objects) != US100_OK ||
        !objects.charId || objects.charId != job.character) { state.Wait(); return; }
    Graphics38 graphics{reinterpret_cast<uintptr_t>(api->moduleBase()), job.window};
    if (!graphics.image || graphics.image != reinterpret_cast<uintptr_t>(GetModuleHandleW(nullptr))) return;
    auto v = graphics.Display();
    job.from = v.Current();
    job.waiting = v.aspect == 0 ? nullptr : "waiting for 16:9 or 16:10";
    if (!v.Supported()) {
        state.Wait();
        if (v.aspect==0 && framing.touched &&
            v.Current()==Size{800,600} && graphics.Room(v))
            job.camera=graphics.Align(v,state,Result::None);
        return;
    }
    job.waiting = "waiting for room and standard camera";
    if (!graphics.Room(v)) { state.Wait(); return; }
    job.to = v.Desired();
    job.roomWidth = v.roomW;
    job.art = v.art;
    job.result = state.Advance(graphics, v, objects.frameIndex, GetTickCount64());
    job.camera = graphics.Align(v,state,job.result);
    job.waiting = graphics.waiting;
    // A new scene may have created its own root before the width changed.
    if (job.result == Result::None && v.Current()==v.Desired() &&
        v.SameOutput(state.owned) && v.Current()==state.owned.Current())
        graphics.SyncRoot(v.Current());
}

void __cdecl OnFrame(const void*, void*) {
    if (InterlockedCompareExchange(&phase,Executing,Queued) != Queued) return;
    __try { Update(); }
    __except (EXCEPTION_EXECUTE_HANDLER) {
        state.disabled = true;
        job.result = Result::Failed;
    }
    InterlockedExchange(&phase,Done);
}

void Poll(const ShortcutHostV1& host) {
    if (!enabled) return;
    const LONG current = InterlockedCompareExchange(&phase,Idle,Done);
    if (current == Done) {
        if(job.camera.area!=Place::Other) {
            char report[144]{};
            const int key=job.camera.key;
            char label[48]{};
            if (key<0) sprintf_s(label,"town=%d area=%d",(-1-key)/1024,(-1-key)%1024);
            else sprintf_s(label,"map=%d",key);
            sprintf_s(report,"[wide] %s %s camera=(%d,%d) scene=%dx%d",
                label,job.camera.restored?"native":"aligned",
                job.camera.x,job.camera.y,job.camera.restored?800:job.to.w,job.camera.restored?600:job.to.h);
            host.log(report);
        }
        if (job.result != Result::None) {
            const char* status = job.result == Result::Changed ? "applied" :
                job.result == Result::Restored ? "restored previous size, stopped" :
                job.result == Result::Superseded ? "display changed, stopped" : "resize failed, stopped";
            char message[224]{};
            sprintf_s(message, "[wide] %s, requested=%dx%d->%dx%d room=%d columns=%d rows=%d bottom=%d cameraEnd=%d",
                status,job.from.w,job.from.h,job.to.w,job.to.h,job.roomWidth,job.art.columns,
                job.art.rows,job.art.bottom,job.art.cameraEnd);
            host.log(message);
            if (job.result != Result::Changed) { enabled = false; return; }
        } else if (job.waiting && GetTickCount64() >= nextReport) {
            char message[144]{};
            sprintf_s(message, "[wide] %s, scene=%dx%d room=%d",job.waiting,job.from.w,job.from.h,job.roomWidth);
            host.log(message);
            nextReport = GetTickCount64() + 60000;
        }
    } else if (current != Idle) return;
    auto now = GetTickCount64();
    if (now < nextCheck || !host.character || !host.foreground) return;
    nextCheck = now + 100;
    DWORD pid = 0;
    const auto owner = GetWindowThreadProcessId(host.foreground, &pid);
    if (!owner || pid != GetCurrentProcessId() || IsIconic(host.foreground)) return;
    job = {host.foreground,owner,host.character,Result::None,{},{},0,{},nullptr};
    InterlockedExchange(&phase,Queued);
    if (GameNotice::runtime->enqueue(OnFrame,nullptr) != US100_OK) InterlockedExchange(&phase,Idle);
}
} // namespace WideClient
