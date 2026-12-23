#pragma once
// 典藏内辅 · 布局约束
// 先看键位或品质，再看作用范围与保护说明。保留 90US 的暗色表格、红色选中态
// 和带文字的开关。保存是唯一主按钮，重置只改本页草稿。控件绘制和命中共用坐标。
namespace Settings {
constexpr wchar_t windowClass[] = L"CN100ShortcutSettingsV2";
constexpr int width = 480, height = 488;
constexpr COLORREF bg = RGB(16,15,19), header = RGB(39,35,43), surface = RGB(27,25,32),
    well = RGB(20,18,22), edge = RGB(61,52,65), divider = RGB(48,40,49),
    hover = RGB(52,42,54), selected = RGB(57,36,49), red = RGB(168,39,68),
    redHot = RGB(186,46,77), redDown = RGB(134,29,53), ink = RGB(250,245,247),
    muted = RGB(223,210,219), subtle = RGB(175,161,172), accent = RGB(255,141,163),
    good = RGB(140,219,173), amber = RGB(244,199,141);
struct Quality { int rarity; const wchar_t* name; COLORREF color; };
constexpr Quality grades[] = {
    {0,L"普通",RGB(237,235,239)}, {1,L"高级",RGB(127,186,255)},
    {2,L"稀有",RGB(207,158,255)}, {5,L"勇者",RGB(230,172,134)},
    {3,L"神器",RGB(255,140,206)}, {6,L"传说",RGB(255,165,92)},
    {4,L"史诗",RGB(255,219,102)}, {7,L"神话",RGB(255,136,98)}
};
enum Control { None, KeyTab, SaleTab, DisjointTab, Close, Reset, Save, All, Clear, Retry, KeyCell=10, Switch=20, Grade=30 };
HWND panel = nullptr, owner = nullptr;
ShortcutHostV1 current{};
KeySet draft{};
uint32_t role = 0;
struct Selection {
    int saved = -1, draft = -1;
    bool first = false;
    bool Changed() const { return saved != draft; }
};
Selection sale, disassembly;
int page = KeyTab, editing = -1;
Selection& Options(int tab) { return tab == DisjointTab ? disassembly : sale; }
bool keyboard = false, inDialog = false;
int hot = None, pressed = None, focus = KeyTab, dpi = 96;
std::wstring status;
COLORREF statusColor = muted;
HFONT normalFont = nullptr, smallFont = nullptr, strongFont = nullptr, titleFont = nullptr;

int Unit(int n) { return MulDiv(n, dpi, 96); }
RECT Area(int x, int y, int w, int h) { return {Unit(x),Unit(y),Unit(x+w),Unit(y+h)}; }
RECT Box(int id) {
    switch (id) {
        case Close: return Area(430,7,34,30);
        case KeyTab: return Area(18,53,145,34);
        case SaleTab: return Area(167,53,146,34);
        case DisjointTab: return Area(317,53,145,34);
        case Reset: return Area(16,437,128,36);
        case Save: return Area(328,437,136,36);
        case All: return Area(312,108,60,28);
        case Clear: return Area(378,108,70,28);
        case Retry: return Area(174,255,132,34);
    }
    if (id >= Grade) {
        int i = id - Grade;
        return Area(28 + (i%2)*216, 147 + (i/2)*46, 208, 39);
    }
    if (id >= Switch) return Area(366,134 + (id-Switch)*29,82,26);
    return Area(146,134 + (id-KeyCell)*29,198,26);
}
bool KeyDirty() { return keys != draft; }
bool Dirty() { return KeyDirty() || sale.Changed() || disassembly.Changed(); }
bool SaveDisjoint() { return disassembly.Changed() || (page == DisjointTab && disassembly.first); }
bool CanSave() { return Dirty() || keyFileError || SaveDisjoint(); }
bool Enabled(int id) {
    if (id == Save) return CanSave();
    if (id == Reset) return page == KeyTab || Options(page).saved >= 0;
    return true;
}
std::vector<int> Controls() {
    std::vector<int> list{KeyTab,SaleTab,DisjointTab};
    if (page == KeyTab) {
        for (int i=0; i<keyCount; ++i) {
            list.push_back(KeyCell+i);
            if (i != OpenPanel) list.push_back(Switch+i);
        }
    } else if (Options(page).saved < 0) list.push_back(Retry);
    else {
        for (int i=0; i<8; ++i) list.push_back(Grade+i);
        list.push_back(All);
        list.push_back(Clear);
    }
    if (Enabled(Reset)) list.push_back(Reset);
    if (Enabled(Save)) list.push_back(Save);
    list.push_back(Close);
    return list;
}
int Hit(POINT point) {
    for (int id : Controls()) {
        RECT r = Box(id);
        if (PtInRect(&r, point)) return id;
    }
    return None;
}
void Redraw() { if (panel) InvalidateRect(panel, nullptr, FALSE); }
void Say(const std::wstring& text = {}, COLORREF color = muted) {
    status = text;
    statusColor = color;
    Redraw();
}
void DiscardEdit() { editing = -1; Say(); }
bool Confirm(const std::wstring& text) {
    inDialog = true;
    int choice = MessageBoxW(panel, text.c_str(), L"典藏内辅", MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2);
    inDialog = false;
    return choice == IDYES;
}

// Only the active character may read/write its own selections. Keep both drafts
// independent while switching tabs, including the saved empty selection (mask 0).
bool RequestMask(int tab, bool saving) {
    if (!role || current.character != role) {
        Say(L"进入角色后，稍等片刻再读取装备品质。",amber);
        return false;
    }
    bool disjoint = tab == DisjointTab;
    auto& options = Options(tab);
    char update[80]{}, request[320]{}, reply[1024]{}, result[32]{};
    if (saving) sprintf_s(update, ",\"previous\":%d,\"mask\":%d", options.first ? -1 : options.saved, options.draft);
    sprintf_s(request, "{\"operation\":\"convenience-shortcut\",\"payload\":"
        "{\"action\":\"%s\",\"v\":%d,\"pressed\":%llu,\"cid\":%u%s}}",
        disjoint ? "disjointsettings" : "settings", disjoint ? 3 : 2, NowMs(), role, update);
    bool received = current.request(request, reply, sizeof(reply)) && strstr(reply,"\"success\":true")
        && Field(reply, "\"status\":\"", result, sizeof(result));
    auto value = Number(reply, "\"mask\":");
    bool first = disjoint && !saving && !strcmp(result,"defaults");
    if (!received || (!first && strcmp(result, saving ? "saved" : "settings")) || !strstr(reply,"\"mask\":") ||
        value > 255 || Number(reply,"\"cid\":") != role || (saving && int(value) != options.draft)) {
        if (!strcmp(result,"character")) Say(L"角色已变化，请重新打开内辅。",amber);
        else if (!strcmp(result,"stale")) Say(L"品质设置已变化，重新打开内辅后再编辑。",amber);
        else if (!strcmp(result,"preferences")) Say(L"无法读写角色的品质设置，操作已取消。",amber);
        else if (!strcmp(result,"busy")) Say(L"服务端忙，请稍后重试。",amber);
        else if (!strcmp(result,"invalid") || !strcmp(result,"version")) Say(L"请使用内辅 0.3 配套服务端。",amber);
        else Say(saving ? L"未确认品质已保存，请重新打开内辅核对。" : L"无法读取装备品质，请检查角色和服务端。",amber);
        return false;
    }
    options.saved = options.draft = int(value);
    options.first = first;
    Say();
    return true;
}

std::wstring AddedQualityNames(const Selection& options) {
    int added = options.draft & ~(options.first ? 0 : options.saved) & ~3;
    std::wstring names;
    for (auto& q : grades) if (added & (1 << q.rarity)) {
        if (!names.empty()) names += L"、";
        names += q.name;
    }
    return names;
}

bool SaveDraft() {
    std::wstring notice;
    if (sale.Changed()) {
        auto names = AddedQualityNames(sale);
        if (!names.empty()) notice += L"\n一键出售　" + names;
    }
    if (SaveDisjoint()) {
        auto names = AddedQualityNames(disassembly);
        if (!names.empty()) notice += L"\n一键分解　" + names;
    }
    if (!notice.empty() && !Confirm(L"以下品质将加入对应的处理范围。\n" + notice +
        L"\n\n按下对应快捷键就会直接处理符合条件的装备，含未开封的封装。"
        L"分解后无法还原，请先把要保留的装备放进仓库。\n\n确定保存吗？")) {
        Say(L"已取消保存，修改仍保留在内辅中。",amber);
        return false;
    }
    bool wrote = false;
    if (KeyDirty() || keyFileError) {
        if (!SaveKeys(draft)) {
            Say(L"无法保存，请检查 100Plugins 目录是否可写。",amber);
            return false;
        }
        keys = draft;
        keyFileError = false;
        wrote = true;
    }
    for (int tab : {SaleTab, DisjointTab}) {
        if (!(tab == SaleTab ? sale.Changed() : SaveDisjoint())) continue;
        if (!RequestMask(tab, true)) {
            page = focus = tab;
            if (wrote) Say(tab == SaleTab ? L"键位已保存，出售品质未确认，请重新打开核对。" :
                L"前面的设置已保存，分解品质未确认，请重新打开核对。",amber);
            return false;
        }
        wrote = true;
    }
    focus = page;
    Say(L"设置已保存，关闭内辅后生效。",good);
    return true;
}

void ClosePanel() {
    if (inDialog || !panel) return;
    if (Dirty() && !Confirm(L"还有未保存的修改。\n\n要放弃修改并关闭内辅吗？")) return;
    HWND game = owner;
    DestroyWindow(panel);
    previous = nullptr;
    if (game && IsWindow(game) && !IsIconic(game)) SetForegroundWindow(game);
}

void Change(int index, Binding b) {
    if (!Allowed(b)) { Say(L"该按键不支持或已被保留，请换一个。",amber); return; }
    int duplicate = Conflict(draft,index,b);
    if (duplicate >= 0) {
        Say(std::wstring(L"与「") + labels[duplicate] + L"」冲突，请换一个键位。",amber);
        return;
    }
    draft[index] = b;
    editing = -1;
    if (!b.enabled) Say(L"此功能已关闭，打开开关并保存后才会触发。");
    else Say();
}

void Click(int id) {
    if (!Enabled(id) || inDialog) return;
    int wasEditing = editing;
    DiscardEdit();
    focus = id;
    if (id == Close) { ClosePanel(); return; }
    if (id == KeyTab || id == SaleTab || id == DisjointTab) {
        page = id;
        if (page != KeyTab && Options(page).saved < 0) RequestMask(page, false);
    } else if (id == Retry) {
        focus = page;
        RequestMask(page, false);
    } else if (id == Save) SaveDraft();
    else if (id == Reset) {
        if (page != KeyTab) Options(page).draft = page == DisjointTab ? 15 : 3;
        else draft = defaults;
        Say(Dirty() ? L"已恢复本页默认值，保存后生效。" : L"本页已是默认设置。");
    } else if (id == All) Options(page).draft = 255;
    else if (id == Clear) Options(page).draft = 0;
    else if (id >= Grade && id < Grade+8) Options(page).draft ^= 1 << grades[id-Grade].rarity;
    else if (id > Switch && id < Switch+keyCount) {
        int i = id-Switch;
        Binding b = draft[i];
        b.enabled = !b.enabled;
        Change(i,b);
    } else if (id >= KeyCell && id < KeyCell+keyCount && wasEditing != id-KeyCell) {
        editing = id-KeyCell;
        Say(L"按下新快捷键，按 Esc 取消录入。",accent);
    }
    Redraw();
}

bool HeldNow(int key) { return (GetKeyState(key) & 0x8000) != 0; }
void KeyDown(int key, LPARAM lp) {
    if (inDialog || (lp & (1LL<<30))) return;
    if (key == VK_CONTROL || key == VK_MENU || key == VK_SHIFT ||
        key == VK_LWIN || key == VK_RWIN || HeldNow(VK_LWIN) || HeldNow(VK_RWIN)) return;
    int mods = (HeldNow(VK_CONTROL) ? CtrlKey : 0) | (HeldNow(VK_MENU) || (lp & (1LL<<29)) ? AltKey : 0)
        | (HeldNow(VK_SHIFT) ? ShiftKey : 0);
    keyboard = true;
    if (editing >= 0) {
        if (key == VK_ESCAPE) DiscardEdit();
        else Change(editing, {key,mods,draft[editing].enabled});
        return;
    }
    if (key == VK_ESCAPE || (key == VK_F4 && (mods & AltKey)) ||
        (key == recovery.key && mods == recovery.mods)) { ClosePanel(); return; }
    if (key == VK_TAB || key == VK_LEFT || key == VK_RIGHT || key == VK_UP || key == VK_DOWN) {
        auto list = Controls();
        auto p = std::find(list.begin(), list.end(), focus);
        int i = p == list.end() ? 0 : int(p - list.begin());
        int n = int(list.size());
        int delta = (key == VK_LEFT || key == VK_UP || (key == VK_TAB && (mods & ShiftKey))) ? -1 : 1;
        if (page != KeyTab && focus >= Grade && (key == VK_UP || key == VK_DOWN)) delta *= 2;
        focus = list[(i+n+delta)%n];
        Redraw();
    } else if (key == VK_RETURN || key == VK_SPACE) Click(focus);
    else if (key == 'S' && mods == CtrlKey && CanSave()) Click(Save);
    else if (key == keys[OpenPanel].key && mods == keys[OpenPanel].mods) ClosePanel();
}

HFONT MakeFont(int size, int weight) {
    return CreateFontW(-Unit(size),0,0,0,weight,FALSE,FALSE,FALSE,DEFAULT_CHARSET,OUT_DEFAULT_PRECIS,
        CLIP_DEFAULT_PRECIS,CLEARTYPE_QUALITY,DEFAULT_PITCH | FF_DONTCARE,L"Microsoft YaHei UI");
}
void FreeFonts() {
    for (HFONT font : {normalFont,smallFont,strongFont,titleFont}) if (font) DeleteObject(font);
    normalFont = smallFont = strongFont = titleFont = nullptr;
}
void MakeFonts() {
    FreeFonts();
    smallFont = MakeFont(13,FW_NORMAL);
    normalFont = MakeFont(14,FW_NORMAL);
    strongFont = MakeFont(15,FW_SEMIBOLD);
    titleFont = MakeFont(18,FW_BOLD);
}
void Fill(HDC dc, RECT r, COLORREF color) {
    SetDCBrushColor(dc,color);
    FillRect(dc,&r,(HBRUSH)GetStockObject(DC_BRUSH));
}
void Round(HDC dc, RECT r, int radius, COLORREF fill, COLORREF outline) {
    SetDCBrushColor(dc,fill);
    SetDCPenColor(dc,outline);
    RoundRect(dc,r.left,r.top,r.right,r.bottom,Unit(2*radius),Unit(2*radius));
}
void Line(HDC dc, int x, int y, int u, int v, COLORREF color, int thickness = 2) {
    HPEN pen = CreatePen(PS_SOLID, std::max(1,Unit(thickness)),color);
    auto old = SelectObject(dc,pen);
    MoveToEx(dc,Unit(x),Unit(y),nullptr);
    LineTo(dc,Unit(u),Unit(v));
    SelectObject(dc,old);
    DeleteObject(pen);
}
void Label(HDC dc, RECT r, const std::wstring& text, COLORREF color = ink, HFONT font = nullptr, UINT align = DT_LEFT) {
    SelectObject(dc,font ? font : normalFont);
    SetTextColor(dc,color);
    DrawTextW(dc,text.c_str(),int(text.size()),&r,align | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
}
void Center(HDC dc, RECT r, const std::wstring& text, COLORREF color = ink, HFONT font = nullptr) {
    Label(dc,r,text,color,font,DT_CENTER);
}
bool Highlight(int id) { return hot == id || (keyboard && focus == id); }
COLORREF Border(int id, COLORREF neutral = edge) {
    if (keyboard && id == focus) return accent;
    return id == hot ? subtle : neutral;
}
void Button(HDC dc, int id, const wchar_t* text, bool primary = false) {
    bool on = Enabled(id);
    bool active = pressed == id && hot == id;
    auto fill = !on ? header : primary ? (active ? redDown : Highlight(id) ? redHot : red)
        : (active ? selected : Highlight(id) ? hover : well);
    Round(dc,Box(id),6,fill,Border(id,primary && on ? fill : edge));
    Center(dc,Box(id),text,on ? ink : subtle,primary ? strongFont : normalFont);
}
void DrawKeys(HDC dc) {
    Label(dc,Area(32,103,106,27),L"功能",muted,smallFont);
    Center(dc,Area(146,103,198,27),L"快捷键",muted,smallFont);
    Center(dc,Area(366,103,82,27),L"开关",muted,smallFont);
    for (int i=0; i<keyCount; ++i) {
        int y = 134+i*29;
        int cell = KeyCell+i, toggle = Switch+i;
        bool recording = editing == i, on = draft[i].enabled;
        if (i%2 == 0) Fill(dc,Area(20,y-1,440,28),well);
        Label(dc,Area(32,y,105,26),labels[i],on ? ink : subtle);
        auto fill = recording ? selected : Highlight(cell) ? hover : header;
        Round(dc,Box(cell),5,fill,recording ? accent : Border(cell));
        auto key = recording ? std::wstring(L"请按新键…") : Combo(draft[i]);
        Center(dc,Box(cell),key,recording ? accent : on ? ink : subtle,
            key.size() > 19 ? smallFont : normalFont);
        if (i == OpenPanel) {
            Center(dc,Box(toggle),L"常开",subtle,smallFont);
            continue;
        }
        if (Highlight(toggle)) Round(dc,Box(toggle),5,hover,Border(toggle));
        Label(dc,Area(372,y,35,26),on ? L"开启" : L"关闭",on ? ink : subtle,smallFont);
        Round(dc,Area(407,y+4,35,18),9,on ? red : edge,on ? red : edge);
        Round(dc,Area(410+(on?17:0),y+7,12,12),6,on ? ink : muted,on ? ink : muted);
    }
    Fill(dc,Area(28,367,424,1),divider);
    Label(dc,Area(32,371,418,25),L"点击键位后按下新键，支持 Ctrl、Alt、Shift 组合。",muted,smallFont);
}
void DrawQualities(HDC dc) {
    const auto& options = Options(page);
    bool disjoint = page == DisjointTab;
    int draftMask = options.draft;
    if (options.saved < 0) {
        Center(dc,Area(24,169,432,32),role ? L"未读取到角色设置" : L"等待角色进入游戏",ink,strongFont);
        Center(dc,Area(24,202,432,28),L"品质设置按角色保存。进入角色后即可读取。",muted);
        Button(dc,Retry,L"重新读取");
        return;
    }
    int count = 0;
    for (auto& q : grades) if (draftMask & (1 << q.rarity)) ++count;
    Label(dc,Area(30,107,155,30),disjoint ? L"一键分解品质" : L"一键出售品质",ink,strongFont);
    Label(dc,Area(156,108,135,28),L"已选 " + std::to_wstring(count) + L" / 8",muted,smallFont);
    Button(dc,All,L"全选");
    Button(dc,Clear,L"全不选");
    for (int i=0; i<8; ++i) {
        int id = Grade+i;
        int x = 28+(i%2)*216, y=147+(i/2)*46;
        const auto& q = grades[i];
        bool checked = (draftMask & (1<<q.rarity)) != 0;
        auto fill = checked ? (Highlight(id) ? RGB(73,43,58) : selected) : Highlight(id) ? hover : well;
        Round(dc,Box(id),7,fill,Border(id,checked ? RGB(137,66,87) : edge));
        Round(dc,Area(x+14,y+15,9,9),2,q.color,q.color);
        Label(dc,Area(x+34,y,104,39),q.name,q.color,strongFont);
        Round(dc,Area(x+174,y+10,19,19),4,checked ? red : well,checked ? red : subtle);
        if (checked) {
            Line(dc,x+178,y+19,x+182,y+23,ink);
            Line(dc,x+182,y+23,x+189,y+15,ink);
        }
    }
    Fill(dc,Area(28,335,424,1),divider);
    const wchar_t* hint = disjoint ? L"在城镇按分解键会直接分解，含符合条件的封装。" :
        L"在城镇按出售键会直接卖出，含符合条件的封装。";
    if (!count) hint = disjoint ? L"未选任何品质，保存后不会分解装备。" : L"未选任何品质，保存后不会出售装备。";
    Label(dc,Area(30,341,421,24),hint,amber,smallFont);
    Label(dc,Area(30,366,421,24),L"跳过已穿戴、有打造或开封记录的装备。贵重物品请先存仓。",muted,smallFont);
}
void Paint(HDC dc) {
    int saved = SaveDC(dc);
    SelectObject(dc,GetStockObject(DC_BRUSH));
    SelectObject(dc,GetStockObject(DC_PEN));
    SetBkMode(dc,TRANSPARENT);
    Fill(dc,Area(0,0,width,height),edge);
    Fill(dc,Area(1,1,width-2,height-2),bg);
    Fill(dc,Area(1,1,width-2,43),header);
    Fill(dc,Area(17,14,4,16),redHot);
    Label(dc,Area(31,0,195,44),L"典藏内辅",ink,titleFont);
    Label(dc,Area(240,0,172,44),page == KeyTab ? L"本机设置" : L"本角色设置",muted,smallFont,DT_RIGHT);
    if (Highlight(Close)) Round(dc,Box(Close),5,hover,Border(Close));
    Line(dc,441,16,453,28,muted);
    Line(dc,453,16,441,28,muted);
    Round(dc,Area(14,49,452,42),8,well,divider);
    for (int tab : {KeyTab, SaleTab, DisjointTab}) {
        bool selectedTab = page == tab;
        auto fill = selectedTab ? red : Highlight(tab) ? hover : well;
        Round(dc,Box(tab),6,fill,Border(tab,fill));
        Center(dc,Box(tab),tab == KeyTab ? L"快捷键" : tab == SaleTab ? L"出售品质" : L"分解品质",
            selectedTab ? ink : muted,selectedTab ? strongFont : normalFont);
    }
    Round(dc,Area(14,98,452,302),8,surface,surface);
    if (page == KeyTab) DrawKeys(dc); else DrawQualities(dc);
    if (!status.empty()) Center(dc,Area(12,400,456,33),status,statusColor,smallFont);
    else if (keyFileError) Center(dc,Area(12,400,456,33),L"无法读取键位，出售和分解已关闭。请重新设置并保存。",amber,smallFont);
    else if (page == DisjointTab && disassembly.first) Center(dc,Area(12,400,456,33),L"首次使用请确认品质并保存。本次不会分解装备。",amber,smallFont);
    else if (Dirty()) Center(dc,Area(12,400,456,33),L"有未保存的修改，点击「保存设置」后生效。",amber,smallFont);
    else Center(dc,Area(12,400,456,33),page != KeyTab ? L"分解和出售分别保存，切换角色后自动读取。" :
        L"忘记键位时，按 Ctrl + Shift + Home 打开内辅。",subtle,smallFont);
    Fill(dc,Area(16,433,448,1),divider);
    Button(dc,Reset,L"恢复本页默认");
    Button(dc,Save,L"保存设置",true);
    Center(dc,Area(149,437,174,36),L"Esc 关闭",subtle,smallFont);
    RestoreDC(dc,saved);
}

POINT Mouse(LPARAM lp) { return { (short)LOWORD(lp),(short)HIWORD(lp) }; }
LRESULT CALLBACK Proc(HWND window, UINT msg, WPARAM wp, LPARAM lp) {
    switch (msg) {
    case WM_ERASEBKGND: return 1;
    case WM_PAINT: {
        PAINTSTRUCT ps{};
        HDC screen = BeginPaint(window,&ps);
        HDC dc = CreateCompatibleDC(screen);
        HBITMAP pixels = CreateCompatibleBitmap(screen,Unit(width),Unit(height));
        if (dc && pixels) {
            auto old = SelectObject(dc,pixels);
            Paint(dc);
            BitBlt(screen,0,0,Unit(width),Unit(height),dc,0,0,SRCCOPY);
            SelectObject(dc,old);
        } else Paint(screen);
        if (pixels) DeleteObject(pixels);
        if (dc) DeleteDC(dc);
        EndPaint(window,&ps);
        return 0;
    }
    case WM_NCHITTEST: {
        POINT p = Mouse(lp);
        ScreenToClient(window,&p);
        return p.y < Unit(44) && p.x < Unit(425) ? HTCAPTION : HTCLIENT;
    }
    case WM_SETCURSOR:
        if (LOWORD(lp) == HTCLIENT) {
            POINT p{};
            GetCursorPos(&p);
            ScreenToClient(window,&p);
            SetCursor(LoadCursorW(nullptr,Hit(p) ? IDC_HAND : IDC_ARROW));
            return TRUE;
        }
        break;
    case WM_MOUSEMOVE: {
        TRACKMOUSEEVENT track{sizeof(track), TME_LEAVE, window, 0};
        TrackMouseEvent(&track);
        int id = Hit(Mouse(lp));
        if (hot != id || keyboard) { hot = id; keyboard = false; Redraw(); }
        return 0;
    }
    case WM_MOUSELEAVE: hot = None; Redraw(); return 0;
    case WM_LBUTTONDOWN:
        pressed = hot = Hit(Mouse(lp));
        keyboard = false;
        if (pressed) SetCapture(window);
        else DiscardEdit();
        Redraw();
        return 0;
    case WM_LBUTTONUP: {
        int id = pressed;
        pressed = None;
        if (GetCapture() == window) ReleaseCapture();
        if (id != None && id == Hit(Mouse(lp))) Click(id);
        Redraw();
        return 0;
    }
    case WM_CAPTURECHANGED: pressed = None; Redraw(); return 0;
    case WM_KILLFOCUS:
        if (editing >= 0) DiscardEdit();
        return 0;
    case WM_KEYDOWN:
    case WM_SYSKEYDOWN:
        KeyDown(int(wp),lp);
        return 0;
    case WM_SYSKEYUP:
    case WM_KEYUP:
    case WM_CHAR:
    case WM_SYSCHAR: return 0;
    case WM_CLOSE: ClosePanel(); return 0;
    case WM_NCDESTROY:
        panel = owner = nullptr;
        FreeFonts();
        break;
    }
    return DefWindowProcW(window,msg,wp,lp);
}
void Show(const ShortcutHostV1& host, int initial = KeyTab) {
    RECT game{};
    POINT origin{};
    if (!GetClientRect(host.foreground,&game) || !ClientToScreen(host.foreground,&origin)) return;
    WNDCLASSW wc{};
    wc.hInstance = module;
    wc.lpszClassName = windowClass;
    wc.hCursor = LoadCursorW(nullptr,IDC_ARROW);
    wc.lpfnWndProc = Proc;
    if (!RegisterClassW(&wc) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS) {
        Notify(host.foreground,L"无法注册内辅窗口。");
        return;
    }
    int wanted = int(GetDpiForWindow(host.foreground));
    int fit = std::min((game.right-12)*96/width,(game.bottom-12)*96/height);
    dpi = std::clamp(wanted > 0 ? wanted : 96,64,std::max(64,fit));
    int x = origin.x + (game.right-Unit(width))/2, y = origin.y+(game.bottom-Unit(height))/2;
    MONITORINFO monitor{sizeof(monitor)};
    if (GetMonitorInfoW(MonitorFromWindow(host.foreground,MONITOR_DEFAULTTONEAREST),&monitor)) {
        RECT r = monitor.rcWork;
        x = std::max(int(r.left),std::min(x,int(r.right)-Unit(width)));
        y = std::max(int(r.top),std::min(y,int(r.bottom)-Unit(height)));
    }
    current = host;
    role = host.character;
    sale = disassembly = Selection{};
    editing = -1;
    draft = keys;
    keyboard = false;
    pressed = hot = None;
    focus = page = initial;
    status.clear();
    MakeFonts();
    owner = host.foreground;
    panel = CreateWindowExW(WS_EX_TOOLWINDOW,windowClass,L"典藏内辅",WS_POPUP,
        x,y,Unit(width),Unit(height),owner,nullptr,module,nullptr);
    if (!panel) {
        owner = nullptr;
        FreeFonts();
        Notify(host.foreground,L"无法打开内辅窗口。");
        return;
    }
    previous = nullptr;
    PumpTip(nullptr);
    ShowWindow(panel,SW_SHOW);
    SetForegroundWindow(panel);
    SetFocus(panel);
    if (page != KeyTab) RequestMask(page, false);
    UpdateWindow(panel);
}
bool Pump(const ShortcutHostV1& host) {
    if (!panel) return false;
    current = host;
    if (host.character != role) {
        bool hadEdits = sale.Changed() || disassembly.Changed();
        role = host.character;
        sale = disassembly = Selection{};
        hot = pressed = None;
        if (page != KeyTab) {
            focus = page;
            if (RequestMask(page, false) && hadEdits) Say(L"角色已切换，上一角色的品质修改已丢弃。",amber);
        } else if (hadEdits) Say(L"角色已切换，上一角色的品质修改已丢弃。",amber);
        Redraw();
    }
    MSG msg{};
    while (panel && PeekMessageW(&msg,panel,0,0,PM_REMOVE)) DispatchMessageW(&msg);
    // Clicking back into the game must not activate a shortcut under the panel.
    if (panel && host.foreground == owner && GameReady(owner)) {
        if (ReadShortcut(owner) == OpenPanel) {
            SetForegroundWindow(panel);
            SetFocus(panel);
        }
    } else previous = nullptr;
    return true;
}
void Shutdown() {
    if (panel) DestroyWindow(panel);
    UnregisterClassW(windowClass,module);
}
} // namespace Settings
