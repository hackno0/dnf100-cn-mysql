#pragma once
#include "wide_view.h"

// 38.9.12.0. Match the current loaded map, never a saved pointer. All changes
// are made between frames and affect only the ordinary camera, never map art,
// movement, NPC positions, collision, or the script's walkable rectangle.
namespace WideTown {
using namespace WideView;
enum Action : int { Lock=1, Scroll, FitTop, Center, Single };
struct Rule {
    int key; // negative: -1-town*1024-area, positive: list/map.lst
    uint16_t width;
    uint8_t rows, locked, corrected;
    int16_t correction, action, y;
    int Min() const {return (locked?40:0)+correction;}
    int Max() const {return (locked?40:120*rows)+correction;}
    int End() const {return action==Scroll?Max():y;}
    Place Where() const {
        if (action==Center) return Place::Seria;
        return key==-1-38*1024 ? Place::Elven : Place::Map;
    }
};
inline constexpr Rule rules[]={
#include "wide_maps.inc"
};
constexpr int ruleCount=int(sizeof(rules)/sizeof(Rule));
struct Bounds {
    uint8_t useX;
    int left, right, wide9, wide10;
    uint8_t useY=0, hasCorrection=0;
    int top=0, bottom=0;
    bool operator==(const Bounds& b) const {
        return useX==b.useX && left==b.left && right==b.right &&
            wide9==b.wide9 && wide10==b.wide10 && useY==b.useY &&
            hasCorrection==b.hasCorrection && top==b.top && bottom==b.bottom;
    }
    static Bounds Read(uintptr_t d) {
        return {At<uint8_t>(d,0x1BB0),At<int>(d,0x1BB4),At<int>(d,0x1BB8),
            At<int>(d,0x1BC8),At<int>(d,0x1BCC),At<uint8_t>(d,0x1BB1),At<uint8_t>(d,0x1BC4),
            At<int>(d,0x1BBC),At<int>(d,0x1BC0)};
    }
    void Write(uintptr_t d) const {
        const Bounds live=Read(d);
        if (live.wide9!=wide9) *reinterpret_cast<volatile int*>(d+0x1BC8)=wide9;
        if (live.wide10!=wide10) *reinterpret_cast<volatile int*>(d+0x1BCC)=wide10;
        auto pair=[d](int bit,int offset,uint8_t enabled,int a,int b) {
            auto flag=reinterpret_cast<volatile uint8_t*>(d+bit);
            if (!enabled) *flag=0;
            *reinterpret_cast<volatile int*>(d+offset)=a;
            *reinterpret_cast<volatile int*>(d+offset+4)=b;
            if (enabled) *flag=1;
        };
        if (live.useY!=useY || live.top!=top || live.bottom!=bottom)
            pair(0x1BB1,0x1BBC,useY,top,bottom);
        if (live.useX!=useX || live.left!=left || live.right!=right)
            pair(0x1BB0,0x1BB4,useX,left,right);
    }
};
struct Saved {
    uintptr_t identity=0;
    Bounds before{},after{};
    bool Owns(uintptr_t d, const Bounds& now) const { return identity==d && now==after; }
};
struct Change {
    Place area=Place::Other;
    int x=0, y=0;
    bool restored=false;
    int key=0;
};
struct Framing {
    // Fixed storage for retained layouts. Only compare identity, never dereference it.
    Saved saved[ruleCount]{};
    uintptr_t currentData=0, currentCamera=0;
    int currentRule=0, currentAspect=0;
    bool touched=false;
    void Observe(const View& v) {
        if (v.place==Place::Other || v.layout!=currentData || v.camera!=currentCamera ||
            v.rule!=currentRule || v.aspect!=currentAspect || !v.Supported() || v.Current()!=v.Desired()) {
            currentData=0;
            currentCamera=0;
            currentRule=-1;
        }
    }
    static int Key(uintptr_t image, const View& v) {
        if (!v.layout || !v.room || !v.camera) return 0;
        const auto game=At<uintptr_t>(image,0x08D91BB8);
        const auto active=At<uintptr_t>(image,0x08D91C50);
        if (!game || !active) return 0;
        if (At<uintptr_t>(active)==image+0x073AB668) {
            if (At<uintptr_t>(game,0x130)!=active) return 0;
            const int town=At<int>(active,0x360),area=At<int>(active,0x370);
            const auto info=At<uintptr_t>(active,0x368);
            if (town<=0 || town>4096 || area<0 || area>=1024 || !info || At<int>(info-8)!=area) return 0;
            return -1-town*1024-area;
        }
        const int id=At<int>(v.room,0x1A70);
        return id>0 && id==At<int>(v.layout,0xC0)?id:0;
    }
    static bool Original(const Bounds& b,const Rule& r) {
        return !b.useX && b.useY==r.locked && (!b.useY || (!b.top && !b.bottom)) &&
            b.hasCorrection==r.corrected && (!b.hasCorrection ||
            (b.wide9==r.correction && b.wide10==r.correction));
    }
    template<class Engine> Place Detect(uintptr_t image, View& v) const {
        v.rule=-1;v.topGap=0;
        const int key=Key(image,v);
        if (!key || At<int>(v.camera,0xD4) || At<uint8_t>(v.room,0x3F30) ||
            At<uintptr_t>(v.room,0x2DD0) || At<uintptr_t>(v.room,0x4088) ||
            At<uint8_t>(v.room,0x2909)) return Place::Other;
        int low=0,high=ruleCount;
        while (low<high) {
            int mid=low+(high-low)/2;
            if (rules[mid].key<key) low=mid+1; else high=mid;
        }
        for (int i=low;i<ruleCount && rules[i].key==key;++i) {
            const auto& r=rules[i];
            if (r.width!=v.roomW) continue;
            const auto now=Bounds::Read(v.layout);
            const bool owned=saved[i].Owns(v.layout,now);
            if (!owned && (!v.aspect || !Original(now,r))) continue;
            if (v.aspect && !owned) {
                // A nonstandard room can add a separate Y offset. Do not
                // apply this table on top of that offset or an override.
                if (Engine::VerticalLimit(image,v.camera,v.room)!=r.Max()) continue;
                if (r.key>0 && (At<uint8_t>(v.layout,0x4D8) || Tiles::HasOverride(image))) continue;
            }
            v.rule=i;
            if (r.action==FitTop) v.topGap=r.y-r.Min();
            return r.Where();
        }
        return Place::Other;
    }
    bool Stable(const View& v) const {
        return v.rule>=0 && v.rule==currentRule && v.aspect==currentAspect &&
            v.layout==currentData && v.camera==currentCamera &&
            saved[v.rule].Owns(v.layout,Bounds::Read(v.layout));
    }
    template<class Engine> Change Apply(uintptr_t image,const View& v) {
        if (v.rule<0 || v.place==Place::Other || !v.Supported() || v.Current()!=v.Desired() ||
            !v.camera || !v.room || Engine::FindRoom(image,v.camera)!=v.room ||
            At<uintptr_t>(v.room,0x2B88)!=v.layout) return {};
        auto fresh=v;
        if (Detect<Engine>(image,fresh)!=v.place || fresh.rule!=v.rule) return {};
        const auto& r=rules[v.rule];
        if (r.action==FitTop || Stable(v)) return {};
        const auto now=Bounds::Read(v.layout);
        auto& stamp=saved[v.rule];
        const auto original=stamp.Owns(v.layout,now)?stamp.before:now;
        auto adjusted=original;
        // A locked camera keeps its original raw limits. For a scrolling
        // camera preserve the lower end and correct only the exposed top.
        if (r.locked) {
            (v.aspect==1?adjusted.wide9:adjusted.wide10)=r.y-40;
        } else {
            adjusted.useY=1;
            adjusted.top=r.y-40-r.correction;
            adjusted.bottom=r.End()-40-r.correction;
        }
        const bool narrow=r.action==Center;
        if (narrow) {
            adjusted.left=adjusted.right=-(v.uiW-v.roomW)/2;
            adjusted.useX=1;
        }
        const int oldX=At<int>(v.camera),oldY=At<int>(v.camera,4);
        adjusted.Write(v.layout);
        if (!(Bounds::Read(v.layout)==adjusted) || Engine::VerticalLimit(image,v.camera,v.room)!=r.End()) {
            now.Write(v.layout);
            return {};
        }
        const int x=narrow?adjusted.left:oldX;
        const int y=std::clamp(oldY,int(r.y),r.End());
        if (x!=oldX || y!=oldY) Engine::Position(image,v.camera,x,y);
        if (At<int>(v.camera)!=x || At<int>(v.camera,4)!=y) {
            now.Write(v.layout);
            Engine::Position(image,v.camera,oldX,oldY);
            return {};
        }
        stamp={v.layout,original,adjusted};
        touched=true;
        currentData=v.layout;
        currentCamera=v.camera;
        currentRule=v.rule;
        currentAspect=v.aspect;
        return {v.place,x,y,false,r.key};
    }
    template<class Engine> Change Native(uintptr_t image,const View& v) {
        if (!v.layout || !v.camera || v.aspect!=0 || v.sceneW!=800 || v.sceneH!=600 ||
            v.rule<0 || Engine::FindRoom(image,v.camera)!=v.room ||
            At<uintptr_t>(v.room,0x2B88)!=v.layout || Key(image,v)!=rules[v.rule].key) return {};
        auto& stamp=saved[v.rule];
        if (!stamp.Owns(v.layout,Bounds::Read(v.layout))) return {};
        stamp.before.Write(v.layout);
        stamp={};
        int x=At<int>(v.camera),y=At<int>(v.camera,4);
        const int end=Engine::VerticalLimit(image,v.camera,v.room);
        if ((v.place==Place::Seria && x<0) || y>end) {
            if (v.place==Place::Seria && x<0) x=0;
            y=(std::min)(y,end);
            Engine::Position(image,v.camera,x,y);
        }
        return {v.place,x,y,true,rules[v.rule].key};
    }
};
} // namespace WideTown

