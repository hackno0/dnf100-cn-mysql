#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow? UpgradeExpeditionGear(CharRow row,int from,long essence,int to,out string reason)
    {
        lock(_gate)
        {
            reason="请先把精髓和要升级的装备放入普通背包";
            if(PostgresUp || !AeternaCN.Essence(essence) || from==to || to is <9 or >64 ||
                !AllowedBagPosition(row,essence,from)) return null;
            reason="请检查精髓的数量、格子和道具锁";
            var root=PrepareBagRemoval(row,[(0u,from,essence,1L)],out var bag);
            if(root==null) return null;
            var target=bag.FirstOrDefault(i=>i.Slot==to);
            reason="请检查目标装备的位置和道具锁";
            if(target.Count!=1 || !CraftBagRow(row,root,bag,to,target.ItemId)) return null;
            int output=AeternaCN.UpgradeTarget(essence,target.ItemId);
            reason="请按防具、首饰或特殊装备选择匹配的永恒系列辅助型传说装备";
            if(output==0 || !AllowedBagPosition(row,output,to) || EquipmentMetadata.Rarity(target.ItemId)!=6 ||
                EquipmentMetadata.Rarity(output)!=4 || EquipmentMetadata.WornSlot(output)<0 ||
                EquipmentMetadata.WornSlot(output)!=EquipmentMetadata.WornSlot(target.ItemId)) return null;

            reason="这件装备的打造或登记记录已变化，请重新打开背包";
            if(root["equipment_craft"] is not (null or JsonObject) ||
                root["change_ability"] is not (null or JsonObject)) return null;
            CraftState? craft;
            try { craft=GetCraftState(row).GetValueOrDefault(to); }
            catch(System.Text.Json.JsonException) { return null; }
            var ability=GetChangeAbility(row).GetValueOrDefault(to);
            if((craft!=null && (craft.Item!=target.ItemId || craft.GrowthUntil!=0 || craft.PrivilegeLease!=0)) ||
                (ability!=null && ability.Item!=target.ItemId) || PcRoomRental.IsRental(target.ItemId) ||
                PrivilegeRentals.Contains(target.ItemId)) return null;
            // Keep the old piece in its slot. WriteReceivedItems would clear that slot's attributes.
            string key=to.ToString();
            if(craft==null && root["equipment_craft"] is JsonObject entries && entries.ContainsKey(key)) return null;
            if(craft!=null)
            {
                if(root["equipment_craft"]?[key] is not JsonObject entry) return null;
                entry[nameof(CraftState.Item)]=output;
            }
            if(root["change_ability"]?[key]!=null && ability==null) return null;
            bag[bag.FindIndex(i=>i.Slot==to)]=(to,output,1L);
            string state=WithInventory(root.ToJsonString(),bag);
            if(ability!=null) state=WithChangeAbility(state,to,(uint)output,ability.Packed);
            if(SkillSwitchCN.Has(row))
            {
                if(SkillSwitchCN.Read(row) is not {} data) return null;
                if(data.Parts.Any(p=>p.List==0 && p.Slot==to))
                {
                    if(data.Parts.Any(p=>p.List==0 && p.Slot==to && p.Item!=target.ItemId)) return null;
                    var parts=data.Parts.Select(p=>p.List==0 && p.Slot==to ? p with {Item=output} : p).ToArray();
                    state=SkillSwitchCN.Write(state,data with {Parts=parts});
                }
            }
            reason="升级没有保存，请稍后重试";
            var next=row with {StateJson=state};
            if(!GetInventory(next).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot))) return null;
            // hc_Ilrustrea_EquipmentBoo_167 excludes equipment obtained by upgrading.
            return CommitCharacterState(row,state);
        }
    }
}

public sealed partial class GameServer
{
    private async Task SendNativeActionResultAsync(Stream stream,GameSession s,ushort slot,byte list,uint action,bool ok)
    {
        var ack=new List<byte>();
        if(ok) ack.Add(1);
        else { ack.Add(0); Wire.PutU16(ack,19); }
        Wire.PutU16(ack,slot);
        ack.Add(list);
        Wire.PutU32(ack,action);
        await SendAsync(stream,s,1,507,ack.ToArray(),"stackable-action507");
    }

    private async Task<bool> UseExpeditionEssenceAsync(Stream stream,GameSession s,byte[] body)
    {
        if(!CurrentPlayer(s) || s.Selected is not {} row) return false;
        ushort slot=BitConverter.ToUInt16(body,0);
        long item=CharStore.GetInventory(row).FirstOrDefault(i=>i.Slot==slot).ItemId;
        if(item>0 && !AeternaCN.Essence(item)) return false;
        int target=BitConverter.ToInt32(body,15);
        string reason="请在城镇或赛丽亚房间使用融合精髓";
        CharRow? saved=null;
        if(s.Phase=="Town" && s.SpecialRunKind==0)
        {
            reason="请把精髓和要升级的装备放入普通背包";
            if(body[2]==0 && BitConverter.ToUInt32(body,3)==0 && BitConverter.ToUInt32(body,11)==0)
                saved=_store.UpgradeExpeditionGear(row,slot,item,target,out reason);
        }
        if(saved!=null) ApplyTicketRow(s,saved);
        await SendNativeActionResultAsync(stream,s,slot,body[2],136,saved!=null);
        if(saved==null)
        {
            await ActivityFeedbackAsync(stream,s,reason+"，未扣精髓。");
            return true;
        }
        await SendCraftChangesAsync(stream,s,row);
        if(SkillSwitchCN.Has(row)) await SendSwitchInventoryAsync(stream,s,"ilrustrea-upgrade-switch1361");
        string name=AeternaCN.ItemName((int)item);
        await ActivityFeedbackAsync(stream,s,$"已消耗{name} ×1，原格装备已升级为史诗，保留打造属性。升级不增加图鉴进度。");
        return true;
    }
}
