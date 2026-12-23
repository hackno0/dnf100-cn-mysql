#nullable enable annotations
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private bool StandardEquipmentTown(GameSession s) =>
        !_store.PostgresUp && CurrentPlayer(s) && s.Phase=="Town" && s.Selected.Level>=1 &&
        s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s);

    private bool PortableEquipmentReady(GameSession s,long item,int slot) =>
        StandardEquipmentTown(s) && SupplyAvailable(s,item) &&
        CharStore.AllowedBagPosition(s.Selected,item,slot) && !CharStore.LockedInBag(s.Selected,slot);

    // rothon.npc [equip inherit]. West coast and Alliance Camp variants.
    private bool AtNorton(GameSession s) =>
        StandardEquipmentTown(s) && s.Town==40 && s.Selected.Level>=17 &&
        QuestCatalog.EffectiveCompleted(s.Selected).Contains(3156u) &&
        (s.Area==3 && Math.Abs((long)s.X-599)<=180 && Math.Abs((long)s.Y-124)<=100 ||
         s.Area==1 && Math.Abs((long)s.X-1330)<=180 && Math.Abs((long)s.Y-163)<=100);

    private async Task HandleEquipmentInheritanceAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        CharRow? saved=null;
        string reason="请在诺顿处或使用一次性继承装置打开继承窗口。";
        long device=0;
        try
        {
            if (body.Length==16 && StandardEquipmentTown(s))
            {
                // The two original equipment selectors each write a bag
                // position and item. Only the portable UI sets the final ID.
                ushort from=BitConverter.ToUInt16(body,0), to=BitConverter.ToUInt16(body,6);
                uint material=BitConverter.ToUInt32(body,2), receiver=BitConverter.ToUInt32(body,8);
                int request=BitConverter.ToInt32(body,12);
                int payment=-1;
                bool ready=request==-1 && AtNorton(s);
                if (request>0)
                {
                    reason="继承装置不可用，请确认活动已开启、道具还在背包中且没有锁定。";
                    bool byItem=EquipmentInheritance.Device(request);
                    foreach (var item in CharStore.GetInventory(before).OrderBy(i=>i.Slot))
                    {
                        if ((byItem ? item.ItemId!=request : item.Slot!=request) ||
                            !EquipmentInheritance.Device(item.ItemId) || item.Count<=0 ||
                            !PortableEquipmentReady(s,item.ItemId,item.Slot)) continue;
                        device=item.ItemId;
                        payment=item.Slot;
                        ready=true;
                        break;
                    }
                }
                if (ready && s.Selected==before && CurrentPlayer(s))
                    saved=_store.InheritEquipment(before,from,material,to,receiver,payment,device,out reason);
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            reason="无法读取这两件装备的属性，请重新打开背包。";
        }
        if (saved==null)
        {
            await SendAsync(stream,s,1,1722,Packets.Fail(20),"inherit-failed1722");
            if (before!=null) await ActivityFeedbackAsync(stream,s,reason+" 未扣除材料。");
            return;
        }
        ApplyTicketRow(s,saved);
        await SendCraftChangesAsync(stream,s,before);
        await SendAsync(stream,s,1,1722,Packets.Ack(body[..12]),"inherit-complete1722");
        await ActivityFeedbackAsync(stream,s,device==0
            ? "装备继承完成，已消耗堇青石 ×50。两件装备仍在原背包位置。"
            : "装备继承完成，已消耗一次性继承装置 ×1。两件装备仍在原背包位置。");
    }
}
