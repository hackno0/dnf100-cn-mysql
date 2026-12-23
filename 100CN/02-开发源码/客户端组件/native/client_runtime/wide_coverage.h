#pragma once
// 38.9.12.0 ordinary map pass. Measure only already-loaded render metadata.
// Do not insert missing tile IDs or try to synthesize pixels from dummy tiles.
namespace WideView {
struct Coverage {
    int bottom = 0;      // Lowest common painted edge, exclusive. Zero = unknown.
    int walkEnd = 0;
    int cameraEnd = 0;
    int columns = 0;
    int rows = 0;
    bool operator==(const Coverage& o) const {
        return bottom == o.bottom && walkEnd == o.walkEnd && cameraEnd == o.cameraEnd &&
            columns == o.columns && rows == o.rows;
    }
};

struct Size {
    int w, h;
    bool operator==(Size o) const { return w == o.w && h == o.h; }
    bool operator!=(Size o) const { return !(*this == o); }
};

inline Size Fit(const Coverage& art, int room, int basis, int outW, int outH) {
    // UI and input keep their own canvas. The scene matrix uses Wout / Wscene
    // for both axes and aligns the bottom of the scene to the output.
    const int natural = room < 800 ? 850 : (std::min)(room,basis);
    Size view{natural,600};
    if (!art.columns || art.bottom < 540 || art.bottom >= 600 ||
        art.walkEnd > art.bottom || room < 800 || outW <= 0 || outH <= 0) return view;
    // A smaller width alone would still show the bare bottom strip. Reduce
    // the bottom edge too, leaving enough source height for the output.
    const int fitted = (std::min)(natural, int(int64_t(art.bottom) * outW / outH));
    if (fitted < 800) return view;
    return {fitted,art.bottom};
}

// MSVC tree of numeric keys. Both native lookup helpers can insert nodes.
// Stay read-only and bound even a transient or cyclic tree.
template<class T> inline T At(uintptr_t object, uintptr_t offset = 0) {
    return *reinterpret_cast<const volatile T*>(object + offset);
}
inline uintptr_t Existing(uintptr_t head, int id) {
    if (!head) return 0;
    auto node = At<uintptr_t>(head,8);
    for (int depth=0; node && node!=head && depth<32; ++depth) {
        if (At<uint8_t>(node,0x19)) break;
        const int key=At<int>(node,0x20);
        if (key==id) return At<uintptr_t>(node,0x28);
        node=At<uintptr_t>(node,id<key ? 0 : 0x10);
    }
    return 0;
}

namespace Tiles {
constexpr int stride = 224;
inline int Count(uintptr_t first, uintptr_t end, int bytes, unsigned limit) {
    if (first==end) return 0;
    if (!first || end<first || (end-first)%bytes || (end-first)/bytes>limit) return -1;
    return int((end-first)/bytes);
}
// 033DF590 searches the optional render override list. Do not call its
// timer/activation logic. If an entry could replace the tile pass, leave
// the height alone, even when the override is between animation frames.
inline bool HasOverride(uintptr_t image) {
    const auto effects=At<uintptr_t>(image,0x08D7CB60);
    if (!effects) return false;
    const auto first=At<uintptr_t>(effects,0xB0);
    const int entries=Count(first,At<uintptr_t>(effects,0xB8),0xA0,128);
    if (entries<0) return true;
    for (int i=0;i<entries;++i) {
        const auto layer=At<uintptr_t>(first,i*0xA0);
        if (!layer) return true;
        const int id=At<int>(layer,4);
        if (id==8 || id==3) return true;
    }
    return false;
}
struct Column {
    int edge[stride]{};
    bool Paint(uintptr_t model, int origin, int& budget) {
        if (!model) return false;
        auto entries = At<uintptr_t>(model,8);
        const int count = Count(entries,At<uintptr_t>(model,0x10),24,128);
        if (count<0 || count>budget) return false;
        budget-=count;
        for (int n=0;n<count;++n) {
            const auto img=At<uintptr_t>(entries,n*24);
            if (!img) continue;
            const auto w=At<uint16_t>(img,0x4C), h=At<uint16_t>(img,0x4E);
            const int x=At<int16_t>(img,0x50), y=At<int16_t>(img,0x52);
            if (w>8192 || h>8192) return false;
            if (!w || !h) continue;
            const int bottom=origin+y+h;
            const int finish=(std::min)(stride,x+w);
            for (int p=(std::max)(0,x);p<finish;++p) edge[p]=(std::max)(edge[p],bottom);
        }
        return true;
    }
};

template<class Engine>
Coverage Measure(uintptr_t image, uintptr_t camera, uintptr_t room, int roomW) {
    // Animated replacements, repeating backgrounds, alternate camera zones
    // and split passes have their own coverage. Preserve their native rules.
    if (roomW<800 || roomW>stride*256 || At<uint8_t>(room,0x2909) ||
        At<uint8_t>(room,0x3F30) || At<uintptr_t>(room,0x2DD0) ||
        At<uintptr_t>(room,0x4088) || HasOverride(image)) return {};
    const auto layout=At<uintptr_t>(room,0x1DC0);
    if (layout && At<uint8_t>(layout)) return {};
    const auto data=At<uintptr_t>(room,0x2B88);
    const auto painter=At<uintptr_t>(room,0x2910);
    if (!data || At<uint8_t>(data,0x4D8) || !painter ||
        At<uintptr_t>(painter,0xF0)!=room) return {};
    const auto columns=At<uintptr_t>(room,0x2898), cells=At<uintptr_t>(room,0x28D0);
    const int total=Count(columns,At<uintptr_t>(room,0x28A0),8,1024);
    const int count=Count(cells,At<uintptr_t>(room,0x28D8),4,16384);
    const int used=(roomW+stride-1)/stride;
    if (total<used || count<0 || count%total || count/total>64) return {};
    const int rows=count/total;
    const auto tree=At<uintptr_t>(room,0x28B8);
    if (rows && !tree) return {};
    const int passes=At<int>(room,0x1A04), scroll=At<int>(room,0x1A94);
    // Parallax layers have different bounds from the walkable floor.
    if (passes<0 || passes>1024 || scroll!=100) return {};
    // 03A3026A: exclude the temporary shake from both axes.
    const int64_t x=int64_t(At<int>(painter,0x1C4))-At<int>(painter,0x290);
    const int64_t y=int64_t(At<int>(painter,0x1C8))-At<int>(painter,0x294);
    if (x!=0 || y < -8192 || y>32768) return {};
    const int end=Engine::VerticalLimit(image,camera,room);
    if (end < -8192 || end > 32768) return {};
    const int origin=int(y)-end*scroll/100;
    const int passHeight=passes*12;
    int bottom=INT_MAX, budget=4096;
    for (int c=0;c<used;++c) {
        const auto tile=At<uintptr_t>(columns,c*8);
        if (!tile) return {};
        const int offset=At<int>(tile,0x24);
        if (offset < -8192 || offset > 8192) return {};
        Column layer;
        if (!layer.Paint(tile,origin-offset,budget)) return {};
        for (int r=0;r<rows;++r) {
            const int id=At<int>(cells,(r*total+c)*4);
            const auto extra=Existing(tree,id);
            if (!layer.Paint(extra,origin+passHeight+120*(r+1),budget)) return {};
        }
        // Ignore columns excluded by the room definition and unused pixels
        // of its last tile. A blank column can be a separate backdrop layer.
        const int span=(std::min)(stride,roomW-c*stride);
        const int low=*std::min_element(layer.edge,layer.edge+span);
        if (low<=0) return {};
        bottom=(std::min)(bottom,low);
    }
    return {bottom,int(y)+passHeight+120*rows-end,end,used,rows};
}
} // namespace Tiles
} // namespace WideView
