#pragma once

#include <windows.h>
#include <stdint.h>

// Synchronous callbacks, valid only on the runtime's background thread.
// A null foreground means the player has switched away from the game.
struct ShortcutHostV1 {
    uint32_t size;
    uint32_t character;
    HWND foreground;
    bool (__cdecl *request)(const char* json, char* reply, DWORD bytes);
    void (__cdecl *log)(const char* message);
};
using ShortcutTickFn = void (__cdecl *)(const ShortcutHostV1*);
