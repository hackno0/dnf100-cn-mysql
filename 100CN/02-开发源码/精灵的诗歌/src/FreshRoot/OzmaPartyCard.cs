using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace FreshRoot;

// FIX-0013. ozma.etc phase 2, party_card state 3. All three boosters
// contain the same 200 undying songs as state -1. Replace that part only.
internal static class OzmaPartyCard
{
    internal static (uint Item,uint Count)[] Apply(OzmaRun run,JsonObject character,(uint Item,uint Count)[] draw)
    {
        if (run.Admission?.Paid!=490021188 || !run.CompletedAt(100000612) ||
            run.ChaosLevel!=3 || !OzmaRun.Phase1Chaos.All(run.Cleared.Contains) ||
            draw.Length==0 || draw[0]!=(10308807u,200u)) return draw;
        uint box=RandomNumberGenerator.GetInt32(100000) switch
        {
            <93750 => 490021439u,
            <96875 => 490022011u,
            _ => 490022012u
        };
        return AddHonorReward(character,draw,box);
    }

    // onetimeraidreward.cos, area 7: each item falls back to 490021439
    // on repetition. Use a separate character receipt for each original box.
    // The base item is already in draw. Never award a second 200 or re-roll.
    private static (uint Item,uint Count)[] AddHonorReward(JsonObject character,
        (uint Item,uint Count)[] draw,uint box)
    {
        uint extra=box switch {490022011=>490023186u,490022012=>490021199u,_=>0u};
        if (extra==0) return draw;
        const string field="ozma_once_rewards";
        if (character[field] is not null and not JsonObject) return draw;
        var once=(character[field]??=new JsonObject()).AsObject();
        if (once.ContainsKey(box.ToString())) return draw;
        once[box.ToString()]=true;
        return [draw[0],(extra,1u),..draw[1..]];
    }
}
