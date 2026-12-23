// us100_client_api.h -- 100CN client runtime interface
// Framework layer: module table + game-loop queue + setting state machine + control list.
#pragma once
#include <windows.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define US100_OK            0
#define US100_E_NOTREADY   -1
#define US100_E_VERSION    -2
#define US100_E_ARG        -3
#define US100_E_HOOK       -4

#define US100_CLIENT_STAMP     0x628B6D7A
#define US100_CLIENT_IMAGESIZE 0x0B943000

// setting phases (mirrors the draft / confirmed / pending idea from the 90US design)
#define US100_SET_IDLE      0
#define US100_SET_LOADING   1
#define US100_SET_READY     2
#define US100_SET_PENDING   3
#define US100_SET_SAVED     4
#define US100_SET_FAILED    5

    typedef struct Us100ClientObjects {
        uint32_t size;
        uint64_t frameIndex;
        uintptr_t frameThis;
        uintptr_t pumpFunc;
        uint32_t framesPerSec;
        uint32_t reserved0;
        // character / convenience snapshot
        uint32_t charId;
        uintptr_t charObj;
        uint32_t settingDraft;
        uint32_t settingConfirmed;
        uint32_t settingPhase;
        uint32_t moduleCount;
    } Us100ClientObjects;

    typedef void(__cdecl* Us100TaskFn)(const void* api, void* context);

    typedef struct Us100ClientApi {
        uint32_t size;
        int32_t(__cdecl* initialize)(void);
        uint32_t(__cdecl* version)(void);
        int32_t(__cdecl* objects)(Us100ClientObjects* out);
        int32_t(__cdecl* enqueue)(Us100TaskFn fn, void* context);
        uint32_t(__cdecl* queueDepth)(void);
        void* (__cdecl* moduleBase)(void);
        int32_t(__cdecl* hookCount)(void);
        int32_t(__cdecl* shutdown)(void);
        int32_t(__cdecl* reserved)(void);
    } Us100ClientApi;

    typedef const Us100ClientApi* (__cdecl* Us100GetClientApiFn)(uint32_t abiVersion);
#ifndef US100_CLIENT_API_CONSUMER
    __declspec(dllexport) const Us100ClientApi* __cdecl US100GetClientApi(uint32_t abiVersion);
#endif

#ifdef __cplusplus
}
#endif
