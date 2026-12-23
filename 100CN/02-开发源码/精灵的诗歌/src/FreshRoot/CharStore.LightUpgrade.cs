#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class RemodelCN
{
    // The first three of the four native bytes refer to separate option
    // tables. Only the second and third effects require modification +6/+7.
    internal static uint LightRoll()
    {
        static uint One() => RandomNumberGenerator.GetInt32(1000000) switch
        {
            <480000 => 1u, <880000 => 2u, _ => 3u
        };
        return One() | (One()<<8) | (One()<<16);
    }

    internal static bool ValidLight(uint value) => value>>24==0 &&
        (value&255) is >=1 and <=3 && ((value>>8)&255) is >=1 and <=3 &&
        ((value>>16)&255) is >=1 and <=3;

    internal static int LightFame(uint value,int grade)
    {
        if (!ValidLight(value)) return 0;
        ReadOnlySpan<int> scores=[0,54,71,91,0,9,12,15,0,6,8,10];
        return scores[(byte)value]+(grade>=6 ? scores[4+(byte)(value>>8)] : 0)+
            (grade>=7 ? scores[8+(byte)(value>>16)] : 0);
    }
}

public sealed partial class CharStore
{
    internal sealed record LightResult(CharRow Row,uint Item,uint Option);

    // The light upgrade converts the same bag item, not a new reward.
    // Keep the seal, wear binding, enchantment, durability, fusion and
    // registered equipment references tied to that item.
    internal LightResult? ChangeProductLight(CharRow row,byte list,ushort slot,uint input,
        uint output,int? level,out string reason)
    {
        bool upgrade=level!=null;
        reason=upgrade ? "请放入可进行光影升级的原装备。" : "请先完成光影升级。";
        if (PostgresUp || row.Level<100 || !RemodelCN.CanRemodel(input) ||
            PcRoomRental.IsRental(input) || PrivilegeRentals.Contains(input) ||
            (upgrade ? list!=0 || output==0 || RemodelCN.AfterLight(input)!=output :
                list is not (0 or 3) || input!=output) ||
            RemodelCN.DefaultLight(output)==0 || EquipmentMetadata.Level(input)!=100 ||
            EquipmentMetadata.Level(output)!=100 || EquipmentMetadata.Rarity(input)!=4 ||
            EquipmentMetadata.Rarity(output)!=4) return null;

        int part=EquipmentMetadata.WornSlot(input);
        if (part is <11 or 17 or >23 || EquipmentMetadata.WornSlot(output)!=part) return null;
        reason="请检查目标装备、锁定状态与当前改造等级。";
        int key=slot;
        var original=JsonNode.Parse(row.StateJson)!.AsObject();
        if (list==0)
        {
            var items=GetInventory(row);
            if (slot is <9 or >64 || !CraftBagRow(row,original,items,slot,input) ||
                !AllowedBagPosition(row,output,slot) || !items.Any(x=>x.Slot==slot && x.Count==1))
                return null;
        }
        else
        {
            key=65536+part;
            if (InternalSlotForActorSlot(slot)!=part || ActorSlotForEquipSlot(part)!=slot ||
                LockedForCraft(original,key)) return null;
            var worn=GetEquipment(row).Where(x=>x.EquipSlot==part).ToArray();
            if (worn.Length!=1 || worn[0].ItemId!=input) return null;
        }
        var gear=GetCraftState(row).GetValueOrDefault(key);
        if (gear!=null && (gear.Item!=input || gear.Type!=0 || gear.Value!=0 || gear.Forge!=0 ||
            gear.PrivilegeLease!=0 || gear.GrowthUntil!=0 || gear.PurifiedSoul ||
            (uint)gear.Upgrade>RemodelCN.Limit ||
            gear.Fusion is {} fusion && (!AmalgamationCN.Valid(fusion) ||
                !AmalgamationCN.Match(input,fusion.Item) || !AmalgamationCN.Match(output,fusion.Item)))) return null;
        if (level.HasValue && level.Value!=(gear?.Upgrade??0)) return null;
        var old=GetChangeAbility(row).GetValueOrDefault(key);
        if (upgrade ? old!=null : old==null || old.Item!=input || !RemodelCN.ValidLight(old.Packed)) return null;

        int need=upgrade ? 317 : 10;
        int cost=upgrade ? 1500000 : 20000;
        reason=$"本次需要毁灭的气息 {need} 个、金币 {cost:N0}。请检查余额和材料锁。";
        var lines=new List<(uint,int,long,long)>();
        int balance=GetGold(row);
        if (balance<cost || !PlanLandMaterial(row,10319636,need,lines) ||
            PrepareBagRemoval(row,lines,out var bag) is not {} root) return null;
        reason="装备或登记状态有变化，请重新打开光影升级窗口。";
        if (upgrade)
        {
            int at=bag.FindIndex(i=>i.Slot==slot && i.ItemId==input && i.Count==1);
            if (at<0) return null;
            bag[at]=(slot,output,1);
            if (gear!=null)
            {
                if (root["equipment_craft"]?[key.ToString()] is not JsonObject current) return null;
                current[nameof(CraftState.Item)]=output;
            }
        }
        string state=WithGold(WithInventory(root.ToJsonString(),bag),balance-cost);
        if (upgrade && SkillSwitchCN.Has(row))
        {
            var data=SkillSwitchCN.Read(row);
            if (data==null) return null;
            if (data.Parts.Any(x=>x.List==0 && x.Slot==slot))
            {
                if (data.Parts.Any(x=>x.List==0 && x.Slot==slot && x.Item!=input)) return null;
                var parts=data.Parts.Select(x=>x.List==0 && x.Slot==slot ? x with {Item=output} : x).ToArray();
                state=SkillSwitchCN.Write(state,data with {Parts=parts});
            }
        }
        uint option=RemodelCN.LightRoll();
        state=WithChangeAbility(state,key,output,option);
        var check=row with {StateJson=state};
        if (GetGold(check)!=balance-cost || GetChangeAbility(check).GetValueOrDefault(key)!=new ChangeAbilityState(output,option) ||
            gear!=null && GetCraftState(check).GetValueOrDefault(key)?.Item!=output ||
            !GetInventory(check).OrderBy(t=>t.Slot).SequenceEqual(bag.OrderBy(t=>t.Slot))) return null;
        var saved=CommitCharacterState(row,state);
        return saved==null ? null : new(saved,output,option);
    }
}

public sealed partial class GameServer
{
    private bool AtLightAltar(GameSession s) =>
        PurgatoryTown(s) && s.Town==85 && s.Area==1 && s.Selected?.Level>=100;

    private async Task HandleLightUpgradeAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        string reason="请在朱蒂·灵伍德处选择光影升级。";
        if (before==null || !AtLightAltar(s) || body.Length!=15 || body[6]!=0 ||
            body[8]!=0 || body[9]!=1 || body[14]>1 ||
            _store.ChangeProductLight(before,0,BitConverter.ToUInt16(body,0),
                BitConverter.ToUInt32(body,2),BitConverter.ToUInt32(body,10),body[7],out reason) is not {} result)
        {
            await SendPurgatoryError(stream,s,1856);
            if (before!=null) await ActivityFeedbackAsync(stream,s,reason+" 未扣除材料和金币。");
            return;
        }
        ApplyTicketRow(s,result.Row);
        s.PendingChangeAbility=null;
        // The client checks that the item already in this slot has the new ID
        // before it allows the player to continue into the option window.
        await PublishPurgatoryAsync(stream,s,before);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,BitConverter.ToUInt16(body,0));
        Wire.PutU32(ack,result.Item);
        await SendAsync(stream,s,1,1856,ack.ToArray(),"light-upgrade1856");
    }

    private async Task HandleLightRollAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        byte list=body[0];
        ushort slot=BitConverter.ToUInt16(body,1);
        uint item=BitConverter.ToUInt32(body,3);
        string reason="请在朱蒂·灵伍德处选择已升级的产物。";
        var guard=s.LastLightRoll;
        if (before==null || !AtLightAltar(s) ||
            guard.Until>Environment.TickCount64 && guard.Character==before.Id &&
                guard.List==list && guard.Slot==slot && guard.Item==item ||
            _store.ChangeProductLight(before,list,slot,item,item,null,out reason) is not {} result)
        {
            await SendPurgatoryError(stream,s,1854);
            if (before!=null) await ActivityFeedbackAsync(stream,s,reason+" 未扣除材料和金币。");
            return;
        }
        ApplyTicketRow(s,result.Row);
        s.PendingChangeAbility=null;
        await PublishPurgatoryAsync(stream,s,before);
        var seal=CharStore.GetUnsealed(result.Row);
        var wear=CharStore.GetDurability(result.Row);
        var data=list==3
            ? Packets.WornUpdate14(slot,CharStore.InternalSlotForActorSlot(slot),item,seal,wear)
            : Packets.UpdateItem14(slot,item,1,seal,wear);
        await SendAsync(stream,s,0,14,data,"light-option14");
        if (list==3) await SendAsync(stream,s,0,2,TownUserInfo549For(s),"light-worn2");
        var ack=new List<byte>{1};
        Wire.PutU32(ack,result.Option);
        Wire.PutU32(ack,2);
        await SendAsync(stream,s,1,1854,ack.ToArray(),"light-roll1854");
        // Commands are dispatched serially. Start the repeat guard after the
        // last write so a slow inventory refresh cannot admit a queued click.
        s.LastLightRoll=(before.Id,list,slot,item,Environment.TickCount64+600);
    }
}
