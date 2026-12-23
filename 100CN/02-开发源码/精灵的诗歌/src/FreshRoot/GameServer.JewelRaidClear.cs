#nullable enable
using System;
using System.Linq;
using System.Runtime.CompilerServices;

namespace FreshRoot;

public sealed partial class GameServer
{
    // The raid party list may contain several independent small-party leaders.
    // The admission's first player is the one who actually started the raid.
    // Do not use a player's current position in their small party as proof.
    private static int JewelRaidLeaderId(GameSession s,FestivalRules.Effect effect)
    {
        if (effect.Target!="raid" || effect.Kind!="raid_clear" || s.Selected is not {} row ||
            s.Account!=row.AccountId || s.DungeonId==0 ||
            ActiveAdmission(s) is not {Paid:>0} pass || pass.Members.Length==0 ||
            pass.Members[0]!=(row.Id,row.AccountId) || !pass.Allows(s.DungeonId) ||
            s.Anton is {} raid && raid.CharacterId!=row.Id) return 0;
        int id=s.SpecialRunKind switch
        {
            9 when s.Prey?.Path is PreyRun.Route.Raid or PreyRun.Route.Guide => 3,
            SiroccoDungeons.Kind when s.Sirocco!=null => 6,
            8 when s.Ozma!=null => 7,
            _ => 0
        };
        return id!=0 && effect.Raids.Contains(id) ? id : 0;
    }

    // One acknowledgement per real paid raid, never per room. This key is shared
    // by its members and retired with the run. The active account's saved
    // revision changes on a successful settlement, removal or replacement.
    private sealed record AppliedRaidJewel(int Leader,string Account,int Set,long Revision);
    private readonly ConditionalWeakTable<RaidAdmission,AppliedRaidJewel> _appliedRaidJewels=new();

    // Called under the same auction lock as the existing World Tree settlement.
    // No extra writes. Use actual raid finale markers, not the narrower set of
    // raid quests. A skipped effect, stale setup or replay must never spend a use.
    private int ClearedJewelRaidId(GameSession s,Ring ring)
    {
        if (!s.SettlementPublished || s.Selected is not {} row ||
            ActiveAdmission(s) is not {} pass || !_appliedRaidJewels.TryGetValue(pass,out var used) ||
            used.Leader!=row.Id || used.Account!=row.AccountId ||
            used.Set!=ring.Set || used.Revision!=ring.Revision ||
            CurrentElfRing(s) is not {} active || active.Set!=ring.Set ||
            active.Revision!=ring.Revision || !active.Gems.SequenceEqual(ring.Gems)) return 0;
        return JewelRaidLeaderId(s,ring.Effect) switch
        {
            3 when s.DungeonId is 5003 or 291100397 &&
                s.Prey is {Finished:true,Failed:false,RaidComplete:true} prey &&
                prey.Credited(s.DungeonId,(uint)row.Id) => 3,
            6 when s.Sirocco?.CompletedAt(s.DungeonId)==true => 6,
            7 when s.Ozma?.CompletedAt(s.DungeonId)==true => 7,
            _ => 0
        };
    }
}
