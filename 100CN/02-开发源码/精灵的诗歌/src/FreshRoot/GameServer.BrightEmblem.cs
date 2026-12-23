#nullable enable annotations
using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow? UpgradeBrightEmblem(CharRow row,int slot,int socket,int supply,long material,
        int book,out uint output,out string reason)
    {
        reason="请检查装备、孔位、升级券和材料的位置。";
        output=0;
        if (PostgresUp || slot==supply || slot==book || supply==book || socket is <0 or >1 ||
            !AllowedBagPosition(row,BrightEmblemCN.Ticket,book) ||
            !(supply is >=289 and <=344 || supply is >=3 and <=8 ||
              supply>=65 && supply<=96+GetExpansionExtraSlots(row))) return null;
        var bag=GetInventory(row);
        var gear=bag.FirstOrDefault(x=>x.Slot==slot);
        if (gear.Count!=1 || bag.Count(x=>x.Slot==slot)!=1 || !AllowedBagPosition(row,gear.ItemId,slot) ||
            !MedalDaphne.Data.Value.Sockets.TryGetValue(EquipmentAdjustments.Part(gear.ItemId),out var sockets) ||
            socket>=sockets.Length) return null;
        var state=GetCraftState(row).GetValueOrDefault(slot);
        reason="请选中背包装备上已镶嵌灿烂徽章的孔位。";
        if (state?.Emblems==null || state.Item!=gear.ItemId || state.Emblems.Length!=sockets.Length ||
            state.GrowthUntil!=0 || state.PrivilegeLease!=0 || LockedInBag(row,slot)) return null;

        output=BrightEmblemCN.Upgrade(state.Emblems[socket]);
        reason="选中的徽章不在升级表内。绿色和黄色的力量、智力、体力、精神徽章无法升级。";
        if (output==0 || !MedalDaphne.Data.Value.Emblems.TryGetValue(output,out var colors) ||
            !(colors.Contains(sockets[socket]) || colors.Contains("[M socket]")))return null;
        reason="请再放入一枚与孔内徽章颜色和属性相同的灿烂徽章。";
        if (BrightEmblemCN.Upgrade(material)!=output)return null;

        // Re-read both exact bag slots in the same before-image. Neither
        // a second socket nor a different stack can satisfy this command.
        reason="升级券或材料数量不足、位置已变化或被锁定。";
        var root=PrepareBagRemoval(row,[(0u,book,BrightEmblemCN.Ticket,1L),(0u,supply,material,1L)],out var after);
        if (root==null)return null;
        var stones=root["equipment_craft"]?[slot.ToString()]?[nameof(CraftState.Emblems)]?.AsArray();
        if(stones==null || socket>=stones.Count)return null;
        stones[socket]=output;
        reason="装备记录已变化，请重新放入装备。";
        return CommitCharacterState(row,WithInventory(root.ToJsonString(),after));
    }
}

public sealed partial class GameServer
{
    private async Task HandleBrightEmblemAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        string reason="请在普通城镇检查所选装备、灿烂徽章和升级券。";
        CharRow? saved=null;
        int gear=-1, socket=-1;
        uint output=0;
        if (body.Length==29 && StandardEquipmentTown(s))
        {
            // C1788 embeds four 32-bit indices after its 13-byte prefix.
            gear=BitConverter.ToInt32(body,13);
            socket=BitConverter.ToInt32(body,17);
            int supply=BitConverter.ToInt32(body,21), book=BitConverter.ToInt32(body,25);
            var material=CharStore.GetInventory(before).FirstOrDefault(i=>i.Slot==supply);
            if (gear is >=3 and <=ushort.MaxValue && book is >=3 and <=ushort.MaxValue &&
                material.Count>0 && PortableEquipmentReady(s,BrightEmblemCN.Ticket,book) &&
                SupplyAvailable(s,material.ItemId) && CurrentPlayer(s) && before==s.Selected)
                saved=_store.UpgradeBrightEmblem(before,gear,socket,supply,material.ItemId,book,out output,out reason);
        }
        if (saved==null)
        {
            await SendAsync(stream,s,1,1788,Packets.Fail(1),"bright-emblem-rejected1788");
            if (before!=null)await ActivityFeedbackAsync(stream,s,reason+" 未扣升级券和徽章。");
            return;
        }

        ApplyTicketRow(s,saved);
        // The result popup looks up the equipment in the updated inventory.
        await SendCraftChangesAsync(stream,s,before);
        var ack=new List<byte>{1};
        Wire.PutU32(ack,0);
        Wire.PutU32(ack,(uint)gear);
        await SendAsync(stream,s,1,1788,ack.ToArray(),"bright-emblem-complete1788");
        await ActivityFeedbackAsync(stream,s,
            $"装备第{socket+1}孔已升级为{BrightEmblemCN.Name(output)}，消耗同属性灿烂徽章和升级券各1个。");
    }
}
