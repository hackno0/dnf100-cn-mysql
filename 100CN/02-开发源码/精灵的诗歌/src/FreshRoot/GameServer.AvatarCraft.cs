#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private CharStore.AvatarCraftChange? MakeAvatarCraft(GameSession s,int toolSlot,int[] slots,
        int part,long outputItem,int ability,long toolItem,long[] items,out string error)
    {
        error="请回到城镇或赛丽亚房间使用。";
        if (!CurrentPlayer(s) || s.Phase!="Town" || s.Selected is not { Level: >=1 } row ||
            AvatarCraftCatalog.Tool(toolItem) is not {} tool) return null;
        if (tool.Need!=2 && (s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 || IsAnyRaidChannel(s)))
        { error="攻坚战中无法使用这件道具。";return null; }
        if (toolItem==490025683 && !VisibleTogether(4182))
        { error="世界树活动已结束或未开启，无法使用这张活动券。";return null; }
        if (toolItem is 490026190 or 490026300 && !SupplyAvailable(s,toolItem))
        { error=toolItem==490026190 ? "流浪之旅未开启或当前无法使用。" : "美罐活动未开启或当前无法使用。";return null; }
        return _store.CraftAvatar(row,toolSlot,toolItem,slots,items,part,outputItem,ability,out error);
    }

    // CN100 two-piece window (C99). u16 tool slot, two (u16 bag slot,
    // u32 original id), u32 chosen style (1 = random), u16 ability,
    // u8 random flag, u8 tool family. Family never overrides the real item.
    private async Task HandleAvatarCraftAsync(Stream stream,GameSession s,byte[] body)
    {
        CharStore.AvatarCraftChange? change=null;
        string error="请重新选择合成器和两件同部位的装扮。";
        if (body.Length==22 && s.Selected is {} row && body[20]<=1)
        {
            int toolSlot=BitConverter.ToUInt16(body,0);
            long tool=CharStore.GetInventory(row).FirstOrDefault(i=>i.Slot==toolSlot).ItemId;
            long chosen=BitConverter.ToUInt32(body,14);
            int ability=BitConverter.ToUInt16(body,18);
            bool random=body[20]==1;
            if (AvatarCraftCatalog.Tool(tool) is { Need:2 } && (random ? chosen==1 : chosen>1))
                change=MakeAvatarCraft(s,toolSlot,
                    [BitConverter.ToUInt16(body,2),BitConverter.ToUInt16(body,8)],
                    -1,random ? 0 : chosen,ability==ushort.MaxValue ? -1 : ability,tool,
                    [BitConverter.ToUInt32(body,4),BitConverter.ToUInt32(body,10)],out error);
        }
        if (change==null)
        {
            await SendAsync(stream,s,1,99,Packets.Fail(17),"avatar-craft-rejected99");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"装扮合成未消耗。"+error);
            return;
        }
        await PublishAvatarCraftAsync(stream,s,change,99);
    }

    private async Task PublishAvatarCraftAsync(Stream stream,GameSession s,CharStore.AvatarCraftChange change,ushort form)
    {
        ApplyTicketRow(s,change.Row);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var product=change.Product;
        if (form==507)
        {
            var ack=new byte[8];
            ack[0]=1;
            BitConverter.GetBytes((ushort)change.ToolSlot).CopyTo(ack,1);
            BitConverter.GetBytes(65u).CopyTo(ack,4);
            await SendAsync(stream,s,1,507,ack,"avatar-clone507");
        }
        else if (form==1113)
        {
            await SendAsync(stream,s,1,1113,AbsoluteAvatarResult(change),"avatar-absolute1113");
        }
        else if (form==99)
        {
            // CN100 C99 reads exactly two result rows after the three
            // consumed stacks. Each real avatar includes its two optional
            // data lengths. The empty bonus row has no avatar data.
            var ack=new List<byte>{1,3,0};
            Wire.PutU16(ack,(ushort)change.ToolSlot);
            Wire.PutU32(ack,1);
            foreach(int slot in change.Slots)
            {
                ack.Add(1);
                Wire.PutU16(ack,(ushort)slot);
                Wire.PutU32(ack,1);
            }
            void AddResult((int Slot,long ItemId,int Period,long PurchasedAt,long Count,int Ability) result)
            {
                Wire.PutU16(ack,(ushort)result.Slot);
                Wire.PutU32(ack,(uint)result.ItemId);
                Wire.PutU32(ack,result.ItemId==0 ? 0u :
                    Packets.AvatarExpiry(result.Period,result.PurchasedAt,now).AvatarValue);
                Wire.PutU16(ack,(ushort)result.Ability);
                if (result.ItemId==0) return;
                Wire.PutU32(ack,0);
                Wire.PutU32(ack,0);
            }
            AddResult(product);
            AddResult(change.Bonus.GetValueOrDefault());
            await SendAsync(stream,s,1,99,ack.ToArray(),"avatar-craft99");
        }
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(change.ToolSlot,
            change.Left>0 ? change.Tool : uint.MaxValue,change.Left),"avatar-craft-tool14");
        foreach(int slot in change.Slots)
        {
            var changed=slot==product.Slot ? product : change.Bonus is {} bonus && bonus.Slot==slot ?
                bonus : default;
            bool present=changed.ItemId>0;
            byte[] data=Packets.UpdateAvatar14(slot,changed.ItemId,present ? changed.Period : 3,
                changed.PurchasedAt,changed.Ability,now);
            await SendAsync(stream,s,0,14,data,"avatar-craft-bag14");
            if (present && form==507)
                await SendAsync(stream,s,0,916,Packets.NewAvatar916(slot,changed.ItemId,changed.Period,
                    changed.PurchasedAt,changed.Ability,now),"avatar-craft-reward916");
        }
        if (change.Slots.Length>=2) await RefreshPassViewAsync(stream,s);
    }
}
