#pragma once
// This file is private to shortcuts.cpp. The DLL's worker owns all key state.
struct Binding {
    int key, mods;
    bool enabled;
    bool operator==(const Binding& b) const {
        return key == b.key && mods == b.mods && enabled == b.enabled;
    }
};
enum { OpenPanel, Pickup, Sell, Disjoint, MoveLeft, MoveRight, MoveUp, MoveDown, keyCount };
enum { CtrlKey = 1, AltKey = 2, ShiftKey = 4 };
constexpr const char* actions[] = {"settings","pickup","sell","disjoint","left","right","up","down"};
constexpr const wchar_t* labels[] = {
    L"打开内辅", L"一键拾取", L"一键出售", L"一键分解", L"向左顺图", L"向右顺图", L"向上顺图", L"向下顺图"
};
using KeySet = std::array<Binding, keyCount>;
constexpr KeySet defaults{{
    { VK_HOME, 0, true }, { VK_F5, CtrlKey, true }, { VK_F7, CtrlKey, true },
    { VK_F8, CtrlKey, true },
    { VK_LEFT, AltKey, true }, { VK_RIGHT, AltKey, true },
    { VK_UP, AltKey, true }, { VK_DOWN, AltKey, true }
}};
constexpr Binding recovery{VK_HOME, CtrlKey | ShiftKey, true};
KeySet keys = defaults;
bool keyFileError = false;
bool held[keyCount + 1]{};

std::wstring KeyLabel(int key)
{
    if ((key >= 'A' && key <= 'Z') || (key >= '0' && key <= '9')) return std::wstring(1, wchar_t(key));
    if (key >= VK_F1 && key <= VK_F24) return L"F" + std::to_wstring(key - VK_F1 + 1);
    if (key >= VK_NUMPAD0 && key <= VK_NUMPAD9) return L"Num " + std::to_wstring(key - VK_NUMPAD0);
    static const struct { int code; const wchar_t* text; } names[] = {
        {VK_LEFT,L"←"}, {VK_RIGHT,L"→"}, {VK_UP,L"↑"}, {VK_DOWN,L"↓"},
        {VK_HOME,L"Home"}, {VK_END,L"End"}, {VK_INSERT,L"Insert"}, {VK_DELETE,L"Delete"},
        {VK_PRIOR,L"PgUp"}, {VK_NEXT,L"PgDn"}, {VK_TAB,L"Tab"}, {VK_BACK,L"退格"},
        {VK_SPACE,L"空格"}, {VK_RETURN,L"回车"}, {VK_MULTIPLY,L"Num *"}, {VK_DIVIDE,L"Num /"},
        {VK_ADD,L"Num +"}, {VK_SUBTRACT,L"Num -"}, {VK_DECIMAL,L"Num ."},
        {VK_OEM_1,L";"}, {VK_OEM_2,L"/"}, {VK_OEM_3,L"~"}, {VK_OEM_4,L"["},
        {VK_OEM_5,L"\\"}, {VK_OEM_6,L"]"}, {VK_OEM_7,L"'"}, {VK_OEM_PLUS,L"="},
        {VK_OEM_MINUS,L"-"}, {VK_OEM_COMMA,L","}, {VK_OEM_PERIOD,L"."}
    };
    for (auto& n : names) if (key == n.code) return n.text;
    return {};
}

std::wstring Combo(const Binding& key)
{
    std::wstring label;
    if (key.mods & CtrlKey) label += L"Ctrl + ";
    if (key.mods & AltKey) label += L"Alt + ";
    if (key.mods & ShiftKey) label += L"Shift + ";
    return label + KeyLabel(key.key);
}

bool Allowed(const Binding& b)
{
    if (b.mods < 0 || b.mods > 7 || KeyLabel(b.key).empty()) return false;
    if (b.mods == recovery.mods && b.key == recovery.key) return false;
    if ((b.mods & AltKey) && (b.key == VK_F4 || b.key == VK_TAB || b.key == VK_SPACE ||
        b.key == VK_RETURN || (b.key == VK_DELETE && (b.mods & CtrlKey)))) return false;
    return true;
}

int Conflict(const KeySet& set, int index, const Binding& binding)
{
    if (binding.enabled) for (int i = 0; i < keyCount; ++i)
        if (i != index && set[i] == binding) return i;
    return -1;
}

std::wstring KeyFile()
{
    wchar_t file[MAX_PATH]{};
    DWORD n = GetModuleFileNameW(module, file, MAX_PATH);
    if (!n || n >= MAX_PATH) return {};
    auto slash = wcsrchr(file, L'\\');
    if (!slash) return {};
    return std::wstring(file, slash + 1) + L"us100_hotkeys.ini";
}

// Parse one complete versioned file. Never apply only part of a damaged file.
bool LoadKeys()
{
    auto path = KeyFile();
    if (path.empty()) return false;
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr,
        OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return GetLastError() == ERROR_FILE_NOT_FOUND;
    char buf[1024]{};
    DWORD size = 0;
    bool ok = ReadFile(file, buf, sizeof(buf), &size, nullptr) != 0;
    CloseHandle(file);
    if (!ok || !size || size >= sizeof(buf)) return false;
    const char *p = buf, *end = buf + size;
    auto consume = [&](const char* literal) {
        size_t n = strlen(literal);
        if (size_t(end-p) < n || memcmp(p, literal, n)) return false;
        p += n;
        return true;
    };
    auto integer = [&](int& out) {
        auto result = std::from_chars(p, end, out);
        if (result.ec != std::errc()) return false;
        p = result.ptr;
        return true;
    };
    auto newline = [&]() { return consume("\r\n") || consume("\n"); };
    if (!consume("[Hotkeys]") || !newline()) return false;
    bool previousFormat = consume("version=2");
    if ((!previousFormat && !consume("version=3")) || !newline()) return false;
    KeySet loaded{};
    for (int i = 0; i < keyCount; ++i) {
        if (previousFormat && i == Disjoint) continue;
        auto& b = loaded[i];
        int enabled = 0;
        if (!consume(actions[i]) || !consume("=") || !integer(b.key) || !consume(",") ||
            !integer(b.mods) || !consume(",") || !integer(enabled) || !newline() ||
            enabled < 0 || enabled > 1 || !Allowed(b)) return false;
        b.enabled = enabled == 1;
        if ((i == OpenPanel && !b.enabled) || Conflict(loaded, i, b) >= 0) return false;
    }
    if (p != end) return false;
    if (previousFormat) {
        // Preserve the existing 0.2 assignment, even if it already uses Ctrl+F8.
        loaded[Disjoint] = defaults[Disjoint];
        if (Conflict(loaded, Disjoint, loaded[Disjoint]) >= 0) loaded[Disjoint].enabled = false;
    }
    keys = loaded;
    return true;
}

bool SaveKeys(const KeySet& next)
{
    auto path = KeyFile();
    if (path.empty()) return false;
    std::string text = "[Hotkeys]\r\nversion=3\r\n";
    for (int i = 0; i < keyCount; ++i) {
        const auto& b = next[i];
        if (!Allowed(b) || (i == OpenPanel && !b.enabled) || Conflict(next, i, b) >= 0) return false;
        text += std::string(actions[i]) + "=" + std::to_string(b.key) + "," + std::to_string(b.mods)
            + "," + (b.enabled ? "1" : "0") + "\r\n";
    }
    auto temp = path + L"." + std::to_wstring(GetCurrentProcessId()) + L".tmp";
    HANDLE file = CreateFileW(temp.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS,
        FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;
    DWORD written = 0;
    bool ok = WriteFile(file, text.data(), DWORD(text.size()), &written, nullptr) && written == text.size()
        && FlushFileBuffers(file);
    CloseHandle(file);
    if (ok && MoveFileExW(temp.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
        return true;
    DeleteFileW(temp.c_str());
    return false;
}

// Use main-key edges. Holding a key while changing modifier, panel or window
// must not execute an action. The recovery chord never dispatches gameplay.
int ReadShortcut(HWND window)
{
    const bool fresh = previous != window;
    previous = window;
    int mods = (Down(VK_CONTROL) ? CtrlKey : 0) | (Down(VK_MENU) ? AltKey : 0)
        | (Down(VK_SHIFT) ? ShiftKey : 0);
    int count = 0, action = -1;
    for (int i = 0; i <= keyCount; ++i) {
        const Binding& b = i == keyCount ? recovery : keys[i];
        bool down = Down(b.key);
        if (b.enabled && down && b.mods == mods) {
            ++count;
            if (!held[i]) action = i == keyCount ? OpenPanel : i;
        }
        held[i] = down;
    }
    if (fresh || count != 1 || Down(VK_LWIN) || Down(VK_RWIN)) return -1;
    return action;
}
