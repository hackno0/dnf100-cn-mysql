#pragma once
// Logical scene selection for 38.9.12.0. No graphics calls in this file.
// Included both by the V1 client module and by the isolated renderer tests.
#include <cstdint>
#include <climits>
#include <algorithm>
#include <string_view>
#include "wide_coverage.h"

namespace WideView {
enum class Option { Invalid, Original, Wide };

inline Option Parse(std::string_view bytes) {
    if (!bytes.empty() && bytes.back() == '\n') {
        bytes.remove_suffix(1);
        if (!bytes.empty() && bytes.back() == '\r') bytes.remove_suffix(1);
    }
    if (bytes == "WideMode=1") return Option::Wide;
    if (bytes == "WideMode=0") return Option::Original;
    return Option::Invalid;
}

constexpr int original = 850;
enum class Place { Other, Elven, Seria, Map };
struct View {
    int aspect, outputW, outputH, sceneW, sceneH, uiW, uiH;
    int roomW;
    uintptr_t room;
    Coverage art{};
    Place place = Place::Other;
    uintptr_t camera = 0, layout = 0;
    int rule = -1, topGap = 0;
    bool coveredLock = false;
    Size Current() const { return {sceneW,sceneH}; }
    bool SameOutput(const View& v) const {
        return aspect == v.aspect && outputW == v.outputW && outputH == v.outputH &&
            uiW == v.uiW && uiH == v.uiH;
    }
    bool SameFrame(const View& v) const {
        return SameOutput(v) && Current()==v.Current() && roomW == v.roomW &&
            room == v.room && camera == v.camera && layout == v.layout &&
            place == v.place && rule==v.rule && Desired()==v.Desired();
    }
    bool Supported() const {
        const int basis = aspect == 1 ? 1067 : aspect == 2 ? 960 : 0;
        if (!basis || uiW != basis || uiH != 600 || sceneH<540 || sceneH>600 ||
            outputW < 800 || outputH < 450 || outputW > 16384 || outputH > 16384)
            return false;
        // Rounded display modes include 1366x768, 1700x956 and 1700x1062.
        const int denominator = aspect == 1 ? 9 : 10;
        const int error = outputW * denominator - outputH * 16;
        return error >= -3 * denominator && error <= 3 * denominator;
    }
    Size Desired() const {
        // Shared room variants with matching side layers are centered.
        if ((place==Place::Seria && roomW==896) || (coveredLock && roomW>=uiW)) return {uiW,600};
        auto result=Fit(art,roomW,uiW,outputW,outputH);
        // Where the floor cannot move, the native bottom-aligned projection
        // can discard just the uncovered rows. Never shrink UI or alter Y.
        if (topGap>0 && outputH>0) {
            const int w=int(int64_t(result.h-topGap)*outputW/outputH);
            result.w=(std::min)(result.w,(std::max)(original,w));
        }
        return result;
    }
};

enum class Result { None, Changed, Restored, Failed, Superseded };
struct Controller {
    View pending{}, owned{};
    unsigned confirmations = 0;
    uint64_t lastFrame = 0, lastChange = 0, lastSample = 0;
    bool disabled = false;

    void Wait() { confirmations = 0; }

    // All reads and the whole transition take place between frames. Only
    // accept the native 850x600 or the last pair this instance actually set.
    template<class Renderer>
    Result Advance(Renderer& renderer, const View& v, uint64_t frame, uint64_t now) {
        if (disabled || frame == lastFrame) return Result::None;
        if (now - lastSample > 750) Wait();
        lastSample = now;
        lastFrame = frame;
        if (!v.Supported() || !v.room || v.roomW <= 0 || v.roomW > 1000000 ||
            (v.Current()!=Size{original,600} && (v.Current()!=owned.Current() || !v.SameOutput(owned))) ||
            v.Current()==v.Desired()) {
            Wait();
            return Result::None;
        }
        if (!confirmations || !v.SameFrame(pending)) {
            pending = v;
            confirmations = 1;
            return Result::None;
        }
        if (confirmations < 3) ++confirmations;
        const auto target = v.Desired();
        // Never hold a wider room's frame over an already-loaded narrow map
        // for the full expansion cooldown.
        const bool closing = v.roomW >= 800 && v.roomW < v.sceneW && target.w<=v.roomW;
        // A different validated rule plus a different room or layout identifies
        // a transition even if the engine reused the room object. Keep the
        // same-room cooldown on output changes or unrecognized scenes.
        const bool handoff = owned.rule >= 0 && v.rule >= 0 && owned.rule != v.rule &&
            v.place != Place::Other && owned.place != Place::Other && v.SameOutput(owned) &&
            (v.room != owned.room || v.layout != owned.layout);
        if (confirmations < (closing ? 2u : 3u) ||
            (lastChange && now-lastChange < (closing || handoff ? 150u : 1200u))) return Result::None;
        if (!renderer.Ready(v)) { Wait(); return Result::None; }
        Wait();
        lastChange = now;
        if (renderer.Resize(v, target)) {
            owned = v;
            owned.sceneW = target.w;
            owned.sceneH = target.h;
            return Result::Changed;
        }
        // Device recovery can dispatch a new resolution change. Never undo
        // that change or retry the same unsuccessful transition every frame.
        disabled = true;
        if (!renderer.StillOurs(v, target)) return Result::Superseded;
        return renderer.Resize(v, v.Current()) ? Result::Restored : Result::Failed;
    }
};
} // namespace WideView
