using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // FIX-0009，成长子奖励 .stk [upgradable legacy] 的 [int data]。
    // 每项权重 100、数量 1，固定强化 0，开罐费用 0。
    internal static bool IsGrowthJar(long id) => ElfRewards.SetJar(id) || PassItems.OutfitJar(id) || id is >=490025864 and <=490025868 or >=490025871 and <=490025875;

    internal (CharRow Row,int Slot,long Item) OpenGrowthJar(CharRow row,ushort slot,long source)
    {
        if(row==null || row.Level<1 || LockedInBag(row,slot) ||
            (ElfRewards.SetJar(source) || PassItems.OutfitJar(source)) && !AllowedBagPosition(row,source,slot))return default;
        long[] options=source switch
        {
            490025864 => [100100843,100322826,100345352],
            490025865 => [100110791,100322827,100345353],
            490025866 => [100120733,100322828,100345354],
            490025867 => [100140559,100322830,100345356],
            490025868 => [100130747,100322829,100345355],
            490025871 => [400150172,400250178,400200172,400300505,400350507],
            490025872 => [400160185,400260192,400210186,400300508,400350510],
            490025873 => [400170163,400270167,400220163,400300504,400350506],
            490025874 => [400180178,400280183,400230176,400300506,400350508],
            490025875 => [400190156,400290162,400240156,400300507,400350509],
            _ => ElfRewards.SetOptions(source)
        };
        bool outfit=PassItems.OutfitJar(source);
        if(!outfit && options.Length==0)return default;
        var root=PrepareBagRemoval(row,[(0u,slot,source,1L)],out var inv);
        if(root==null)return default;
        long reward=outfit ? PassItems.DrawOutfitBox(source,RandomNumberGenerator.GetInt32(10000)) :
            options[RandomNumberGenerator.GetInt32(options.Length)];
        if(outfit && !GiftCatalog.Contains(reward))return default;
        if(!PlaceInBag(row,inv,reward,1,out var added,gear:!outfit))return default;
        string state=WriteReceivedItems(row,root.ToJsonString(),inv);
        if(state==null)return default;
        if(ElfRewards.SetJar(source))
        {
            // 490025664 sets the disassembly restriction on the selected set.
            var craft=GetCraftState(row with {StateJson=state});
            craft[added.Slot]=new CraftState(reward,NoDisassembly:true);
            state=WithCraftState(state,craft);
        }
        var saved=CommitCharacterState(row,state);
        return saved==null ? default : (saved,added.Slot,reward);
    }
}

public sealed partial class GameServer
{
    private static bool GrowthSupply(long id) => id is 490025819 or PassItems.Expansion ||
        PassItems.CargoStage(id)>0 || FatiguePotions.Handles(id) || id is 490007908 or 490007910;

    private static bool SupplyAllowed(GameSession s,long item) =>
        (item is <490007908 or >490007911 || s.Perks.HasRoom) &&
        (s.Phase=="Town" || (s.Phase=="Dungeon" && item is 490007908 or 490007910));

    private async Task<bool> HandleGrowthItemActionAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=19 || s.Selected==null)return false;
        ushort slot=BitConverter.ToUInt16(body,0);
        long source=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==slot).ItemId;
        if(!GrowthSupply(source))return false;
        uint action=BitConverter.ToUInt32(body,7);
        bool valid=CurrentPlayer(s) && SupplyAllowed(s,source) && (!GiftCatalog.GrowthItem(source) || BladeSongOpen()) &&
            (source!=PassItems.Expansion || s.SpecialRunKind==0 && s.SpecialRunPartyId==0) && body[2]==0 && BitConverter.ToUInt32(body,3)==0 &&
            BitConverter.ToUInt32(body,11)==0 && BitConverter.ToUInt32(body,15)==0;
        var saved=valid ? _store.ConsumeGrowthSupply(s.Selected,slot,source) : null;
        if(saved==null)
        {
            await SendTicket507FailAsync(stream,s,slot,action);
            await ExplainCargoToolFailureAsync(stream,s,source);
            return true;
        }
        ApplyTicketRow(s,saved);
        var ack=new byte[8];
        ack[0]=1;
        BitConverter.GetBytes(slot).CopyTo(ack,1);
        BitConverter.GetBytes(action).CopyTo(ack,4);
        await SendAsync(stream,s,1,507,ack,"growth-action507");
        await SendGrowthSupplyAsync(stream,s,slot,source);
        return true;
    }

    private async Task<bool> HandleGrowthItemUseAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length<15 || s.Selected==null || body[2]!=0)return false;
        ushort slot=BitConverter.ToUInt16(body,0);
        long source=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==slot).ItemId;
        if(GiftCatalog.GrowthItem(source) && !BladeSongOpen())
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"growth-disabled44");
            return true;
        }
        if(CharStore.IsGrowthJar(source))
        {
            await OpenGrowthJarAsync(stream,s,slot,source,body);
            return true;
        }
        if(!GrowthSupply(source))
        {
            // 普通恢复药剂仍由原有消耗流程处理。专用礼盒、材料及未接入场效果的
            // 普利昂药水不能作为普通消耗品直接扣除。
            if(!GiftCatalog.GrowthItem(source) || source==490025813)return false;
            await SendAsync(stream,s,1,44,Packets.Fail(20),"growth-nonconsumable44");
            return true;
        }
        var saved=CurrentPlayer(s) && SupplyAllowed(s,source) &&
            (source!=PassItems.Expansion || s.SpecialRunKind==0 && s.SpecialRunPartyId==0)
            ? _store.ConsumeGrowthSupply(s.Selected,slot,source) : null;
        if(saved==null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"growth-rejected44");
            await ExplainCargoToolFailureAsync(stream,s,source);
            return true;
        }
        ApplyTicketRow(s,saved);
        await SendGrowthUseAckAsync(stream,s,slot,source,body);
        await SendGrowthSupplyAsync(stream,s,slot,source);
        return true;
    }

    private async Task SendGrowthUseAckAsync(Stream stream,GameSession s,ushort slot,long source,byte[] body)
    {
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);
        ack.Add(0);
        Wire.PutU32(ack,BitConverter.ToUInt32(body,3));
        Wire.PutU32(ack,(uint)source);
        await SendAsync(stream,s,1,44,ack.ToArray(),"growth-use44");
    }

    private async Task SendGrowthSupplyAsync(Stream stream,GameSession s,ushort slot,long source)
    {
        var row=s.Selected;
        var next=CharStore.GetInventory(row).FirstOrDefault(i=>i.Slot==slot);
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,next.Count==0?uint.MaxValue:next.ItemId,next.Count),"growth-consumed14");
        if(source is 490025819 or PassItems.Expansion)
            await SendAsync(stream,s,0,66,Packets.InventoryExpanded66(CharStore.GetExpansionExtraSlots(row)),"growth-inventory66");
        else if(PassItems.CargoStage(source)>0)
        {
            await SendAsync(stream,s,0,66,Packets.CargoExpanded66(CharStore.GetCargoCapacity(row)),"growth-cargo66");
            await ActivityFeedbackAsync(stream,s,$"{row.Name} 的金库已扩展到 {CharStore.GetCargoCapacity(row)} 格。");
        }
        else if(FatiguePotions.Handles(source))
            await SendAsync(stream,s,0,36,FatiguePacketFor(s),"growth-fatigue36");
        else if(source is 490007908 or 490007910)
        {
            RestFor(s,row).Reset(0,false);
            await SendAsync(stream,s,0,4,new byte[]{100},"pcroom-stamina4");
        }
    }

    private async Task OpenGrowthJarAsync(Stream stream,GameSession s,ushort slot,long source,byte[] useBody)
    {
        var result=CurrentPlayer(s) && s.Phase=="Town" && (!GiftCatalog.GrowthItem(source) || BladeSongOpen()) &&
            (!PassItems.OutfitJar(source) || s.SpecialRunKind==0 && s.SpecialRunPartyId==0)
            ? _store.OpenGrowthJar(s.Selected,slot,source) : default;
        if(result.Row==null)
        {
            await SendAsync(stream,s,1,(ushort)(useBody==null?27:44),Packets.Fail(20),"growth-jar-failed");
            return;
        }
        ApplyTicketRow(s,result.Row);
        var count=CharStore.GetInventory(result.Row).Single(i=>i.Slot==result.Slot && i.ItemId==result.Item).Count;
        var delta=Packets.UpdateItem14(result.Slot,result.Item,count,CharStore.GetUnsealed(result.Row),CharStore.GetDurability(result.Row));
        if(useBody==null)
        {
            var ack=new List<byte>{1};
            Wire.PutU16(ack,slot);
            ack.AddRange(delta.AsSpan(3).ToArray());
            Wire.PutU32(ack,0);
            await SendAsync(stream,s,1,27,ack.ToArray(),"growth-jar27");
        }
        else await SendGrowthUseAckAsync(stream,s,slot,source,useBody);
        await SendGrowthSupplyAsync(stream,s,slot,source);
        await SendAsync(stream,s,0,14,delta,"growth-jar-reward14");
    }
}
