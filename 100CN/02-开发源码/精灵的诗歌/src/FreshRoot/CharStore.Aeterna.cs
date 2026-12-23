#nullable enable
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    private bool ExpeditionCurrent(CharRow row) =>
        !PostgresUp && AeternaStory.Open(row,0) &&
        _file.Characters.Any(c=>c.Id==row.Id && c.AccountId==row.AccountId &&
            c.Level==row.Level && c.StateJson==row.StateJson);

    internal AeternaProgress? ExpeditionProfile(CharRow row)
    {
        lock (_gate)
        {
            if(!ExpeditionCurrent(row)) return null;
            var p=AdventureData(row.AccountId).Expedition ?? new AeternaProgress();
            return p.Valid ? p : null;
        }
    }

    internal CharRow? ClaimExpeditionLevel(CharRow row,int level,out string reason)
    {
        lock(_gate)
        {
            reason="探险记录已变化，请重新打开";
            if(!ExpeditionCurrent(row)) return null;
            var team=AdventureData(row.AccountId);
            var progress=team.Expedition ?? new AeternaProgress();
            if(!progress.Valid) return null;
            var rewards=AeternaCN.Rewards(level);
            if(rewards.Length==0) { reason="这一等级没有奖励"; return null; }
            if(level>progress.Level) { reason=$"探险等级达到 {level} 级后才能领取"; return null; }
            if(progress.Taken(level)) { reason="本账号已经领取过这一档"; return null; }

            var inventory=GetInventory(row);
            foreach(var (item,count) in rewards)
                if(!PlaceInBag(row,inventory,item,count,out _))
                {
                    reason=$"无法放入{AeternaCN.Name(item)}，请检查消耗品和副职业栏的空位与叠放上限";
                    return null;
                }
            reason="保存失败，请重新领取";
            var state=WriteReceivedItems(row,row.StateJson,inventory);
            return state==null ? null : CommitTeamAndCharacter(row,
                team with { Expedition=progress.WithClaim(level) },state,row.Level);
        }
    }

    internal CharRow? ConsumeExpeditionCapsule(CharRow row,int slot,long item,out string reason)
    {
        lock(_gate)
        {
            reason="探险记录已变化，请重新打开";
            int gain=AeternaCN.Capsule(item);
            if(gain<=0 || !ExpeditionCurrent(row)) return null;
            var team=AdventureData(row.AccountId);
            var progress=team.Expedition ?? new AeternaProgress();
            if(!progress.Valid) return null;
            if(progress.Level==AeternaCN.MaxLevel) { reason="探险等级已满"; return null; }
            reason="请检查胶囊所在位置、数量和锁定状态";
            if(!AllowedBagPosition(row,item,slot)) return null;
            var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var inventory);
            if(root==null) return null;
            reason="保存失败，请稍后重试";
            var state=WriteReceivedItems(row,root.ToJsonString(),inventory);
            return state==null ? null : CommitTeamAndCharacter(row,
                team with { Expedition=progress.Gain(gain) },state,row.Level);
        }
    }
}
