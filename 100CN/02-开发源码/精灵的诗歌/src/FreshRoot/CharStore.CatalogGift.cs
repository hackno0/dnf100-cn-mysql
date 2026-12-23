#nullable enable
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // C160 uses the STK category selection already validated in GiftCatalog.
    // Keep the box debit and the team's material credit in a single file commit.
    private CharRow? DepositCatalogGift(CharRow expected,GiftCatalog.Plan plan,string state)
    {
        if(PostgresUp || plan.OpenCount is <1 or >100 || plan.Rewards.Count!=plan.OpenCount ||
            plan.Rewards.Any(r=>r.Kind!="stackable" || !EpicPieceCN.ValidGift(plan.Source,r.Item,r.Count)) ||
            LockedInBag(expected,plan.Slot))return null;
        var first=plan.Rewards[0].Item;
        if(plan.Rewards.Any(r=>r.Item!=first))return null;
        var inventory=GetInventory(expected);
        var box=inventory.FirstOrDefault(x=>x.Slot==plan.Slot);
        if(box.ItemId!=plan.Source || box.Count<plan.OpenCount)return null;
        var after=GetInventory(expected with {StateJson=state});
        if(!inventory.Where(x=>x.Slot!=box.Slot).OrderBy(x=>x.Slot)
            .SequenceEqual(after.Where(x=>x.Slot!=box.Slot).OrderBy(x=>x.Slot)))return null;
        var left=after.FirstOrDefault(x=>x.Slot==box.Slot);
        if(left.Count!=box.Count-plan.OpenCount || (left.Count>0 && left.ItemId!=plan.Source))return null;
        lock(_gate)
        {
            var data=AdventureData(expected.AccountId);
            var pieces=new Dictionary<uint,long>(data.EpicPieces ?? new());
            uint key=(uint)first;
            long qty=pieces.GetValueOrDefault(key),delta=plan.Rewards.Sum(r=>r.Count);
            if(qty<0 || qty>long.MaxValue-delta)return null;
            pieces[key]=qty+delta;
            return CommitTeamAndCharacter(expected,data with {EpicPieces=pieces},state,expected.Level);
        }
    }
}
