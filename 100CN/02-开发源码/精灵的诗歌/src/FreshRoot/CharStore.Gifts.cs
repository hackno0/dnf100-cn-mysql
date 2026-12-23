using System;
using System.Linq;
using System.Data.Common;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal static CharRow PreviewGift(CharRow row,GiftCatalog.Plan plan)
    {
        var state=PetInventory.Write(WithAvatarInventory(WithInventory(row.StateJson,plan.Inventory),plan.Avatars),plan.Pets);
        return row with {StateJson=StampJarContents(row,plan,state) ??
            throw new System.IO.InvalidDataException("引导石的来源或期限已变更。")};
    }
    public CharRow CommitGift(CharRow expected,GiftCatalog.Plan plan)
    {
        string state=WithAvatarInventory(WithInventory(expected.StateJson,plan.Inventory),plan.Avatars);
        state=PetInventory.Write(state,plan.Pets);
        state=StampJarContents(expected,plan,state);
        if (state==null) return null;
        var previous=GetInventory(expected);
        var invClean=plan.Inventory;
        var compasses=plan.Rewards.Where(r=>JadeInventory.IsCompass(r.Item)).ToArray();
        var jades=plan.Rewards.Where(r=>JadeInventory.IsJade(r.Item)).ToArray();
        if(compasses.Length!=0 || jades.Length!=0)
        {
            if(!previous.Any(p=>p.Slot==plan.Slot && p.ItemId==plan.Source && p.Count>=plan.OpenCount) ||
               LockedInBag(expected,plan.Slot) || PalaceGifts.Incomplete(plan.Source))return null;
            // Every result is an independent 153-byte instance. Never
            // infer its count from a merged stack or an unrelated old slot.
            var list48=JadeInventory.ReadCompasses(expected);
            var list47=JadeInventory.Read(expected);
            if(list48.Any(p=>p.Slot is <0 or >=100) ||
               list48.Select(p=>p.Slot).Distinct().Count()!=list48.Count ||
               list47.Select(p=>p.Slot).Distinct().Count()!=list47.Count ||
               compasses.Sum(p=>p.Count)>100-list48.Count ||
               jades.Sum(p=>p.Count)>200-list47.Count(p=>p.Slot is >=0 and <200))return null;
            foreach(var reward in compasses)
                for(long n=0;n<reward.Count;n++)
                {
                    int slot=JadeInventory.FreeCompassSlot(list48);
                    if(slot<0)return null;
                    var raw=JadeInventory.CreateCompass(reward.Item);
                    BitConverter.GetBytes((ushort)slot).CopyTo(raw,0);
                    BitConverter.GetBytes(1u).CopyTo(raw,6);
                    list48.Add(new(slot,reward.Item,raw));
                }
            foreach(var reward in jades)
                for(long n=0;n<reward.Count;n++)
                {
                    int slot=JadeInventory.FreeSlot(list47);
                    if(slot<0)return null;
                    var raw=JadeInventory.Create(reward.Item,1);
                    BitConverter.GetBytes((ushort)slot).CopyTo(raw,0);
                    list47.Add(new(slot,reward.Item,raw));
                }
            if(compasses.Length>0)state=JadeInventory.WriteCompassState(state,list48);
            if(jades.Length>0)state=JadeInventory.WriteState(state,list47);
        }
        state=WriteReceivedItems(expected,state,invClean);
        if(state==null)return null;
        // Generated from native gift definitions. A new copy in another slot
        // gets its own roll even if the character already owns the same gear.
        if (GiftCatalog.AutoOpenSeal(plan.Source))
        {
            var received=invClean.Where(p=>!previous.Any(o=>o.Slot==p.Slot && o.ItemId==p.ItemId)).ToArray();
            if (received.Length==0 || received.Select(p=>p.Slot).Distinct().Count()!=received.Length ||
                !received.GroupBy(p=>p.ItemId).Select(g=>(g.Key,g.LongCount())).OrderBy(t=>t.Key)
                    .SequenceEqual(plan.Rewards.GroupBy(r=>r.Item).Select(g=>(g.Key,g.Sum(r=>r.Count))).OrderBy(t=>t.Key)))
                return null;
            foreach (var (slot,item,count) in received)
            {
                if (count!=1 || !SealCatalog.CanUnseal(item) || slot<9 || !AllowedBagPosition(expected,item,slot)) return null;
                var seal=SealCatalog.Roll(item,Random.Shared);
                state=WithUnsealed(state,slot,seal.Count,seal.Ids,seal.W1,seal.W2);
            }
            var seals=GetUnsealed(expected with {StateJson=state});
            if (received.Any(p=>!seals.ContainsKey(p.Slot))) return null;
        }
        if ((DailyShopItem(plan.Source) || MonthlyCashItem(plan.Source) || MondayCashItem(plan.Source) || SpecialWeekly(plan.Source) || VoucherDays(plan.Source)>0) && !previous.Any(p=>p.Slot==plan.Slot && p.ItemId==plan.Source && p.Count>=plan.OpenCount))
            return null;
        if (EpicPieceCN.SelectBox(plan.Source))return DepositCatalogGift(expected,plan,state);
        if (AssaultExchange.BoundGift(plan.Source) && (state=MarkAssaultGift(expected,plan,state))==null)return null;
        if(GiftCatalog.RestrictedChoiceBox(plan.Source))
        {
            state=ApplyPurifiedSoulGift(expected,plan,state);
            if(state==null)return null;
        }
        if(PassItems.CargoTool(plan.Source) is >0 and var tool)
        {
            var old=previous.SingleOrDefault(p=>p.Slot==plan.Slot);
            var left=invClean.SingleOrDefault(p=>p.Slot==plan.Slot);
            int stage=PassItems.CargoStage(tool);
            if(plan.OpenCount!=1 || plan.Rewards.Count!=1 || plan.Rewards[0] is not {Kind:"pass-cargo",Count:1} ||
                plan.Rewards[0].Item!=tool || GetCargoStage(expected)>=stage ||
                old.ItemId!=plan.Source || old.Count<1 || LockedInBag(expected,plan.Slot) ||
                old.Count-1!=left.Count || left.Count>0 && left.ItemId!=plan.Source)return null;
            state=WithCargoStage(state,stage);
            if(GetCargoStage(expected with {StateJson=state})!=stage)return null;
        }
        if(plan.Rewards.Any(r=>r.Kind=="growth-medal") || plan.Source==10302653 || RuneGifts.Box(plan.Source)!=null || plan.Source==490021625 || PassItems.MedalBox(plan.Source) || GiftCatalog.GrowthBoundGear(plan.Source) ||
           GiftCatalog.GrowthItem(plan.Source) || GrowingRelic.Box(plan.Source) || PcRoomRental.Box(plan.Source))
        {
            state=ApplyGrowthGift(expected,plan,state);
            if(state==null)return null;
        }
        if(DarkDimensionCN.RemodelGift(plan.Source))
        {
            state=ApplyDarkProduct(expected,plan,state);
            if (state==null) return null;
        }
        var candidate=expected with {StateJson=state};
        if(!GetInventory(candidate).OrderBy(i=>i.Slot).SequenceEqual(invClean.OrderBy(i=>i.Slot))
            || !GetAvatarInventory(candidate).OrderBy(i=>i.Slot).SequenceEqual(plan.Avatars.OrderBy(i=>i.Slot))
            || !PetInventory.Read(candidate).OrderBy(i=>i.Slot).SequenceEqual(plan.Pets.OrderBy(i=>i.Slot)))return null;
        bool premium=plan.Rewards.Any(r=>r.Kind=="premium");
        if(!premium && plan.Source is AeternaStory.EquipmentBox or 490019786)
            return CommitExpeditionGear(expected,state,plan.Rewards.Select(r=>checked((int)r.Item)));
        if (plan.Rewards.Any(r => AdventureRules.Currency(r.Item) != TeamCurrency.None))
            return CommitAdventureRewards(expected, state, plan.Rewards.Select(r => (r.Item,r.Count)),
                premium ? plan.Rewards : null);
        return premium ? CommitPremiumGift(expected,state,plan.Rewards) : CommitCharacterState(expected,state);
    }
    private CharRow CommitCharacterState(CharRow expected,string state) =>
        CommitCharacterState(expected, state, expected.Level);

    private CharRow CommitCharacterState(CharRow expected, string state, int level)
    {
        state=DropMissingSwitchItems(expected,state);
        var updated=expected with {StateJson=state, Level=level};
        if(PostgresUp)
        {
            try
            {
                using var connection=new NpgsqlConnection(_cfg.ConnectionString);
                ((DbConnection)(object)connection).Open();
                using var command=new NpgsqlCommand("UPDATE characters SET state_json=@next, revision=revision+1 WHERE id=@id AND account_id=@account AND state_json=@previous",connection);
                command.Parameters.AddWithValue("next",state);command.Parameters.AddWithValue("previous",expected.StateJson);
                command.Parameters.AddWithValue("id",expected.Id);command.Parameters.AddWithValue("account",expected.AccountId);
                return ((DbCommand)(object)command).ExecuteNonQuery()==1?updated:null;
            }
            catch(Exception ex)
            {
                _log.Write("DIAG gift persistence rejected (database was not switched): "+ex.Message);
                return null;
            }
        }
        lock(_gate)
        {
            int index=_file.Characters.FindIndex(c=>c.Id==expected.Id && c.AccountId==expected.AccountId && c.StateJson==expected.StateJson);
            if(index<0)return null;
            try
            {
                SaveRosterRow(index, updated);
                return updated;
            }
            catch (Exception)
            {
                // SaveFile has logged the error. No character write was published.
                return null;
            }
        }
    }
}


