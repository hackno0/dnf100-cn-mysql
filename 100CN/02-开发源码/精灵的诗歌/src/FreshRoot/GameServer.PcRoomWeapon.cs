#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class PcRoomRental
{
    // 同版 etc/pcbangrentalservice.etc 的 [group]，以客户端职业号排序。
    // 这里仅含独立武器租赁页，不能用史诗网吧的 490018656 礼盒代替。
    private static readonly int[][] Weapons =
    [
        [401000096,401010090,401020087,401030098,401040087], // swordman
        [402000085,402010086,402020086,402030083,402040079], // fighter
        [404000083,404010084,404020079,404030083,404040081], // gunner
        [406000078,406010076,406020087,406030087,406040085], // mage
        [408000083,408010081,408020077,408030081,408040082], // priest
        [404000083,404010084,404020079,404030083,404040081], // at gunner
        [409000080,409010081,409030055,409040098], // thief
        [402000085,402010086,402020086,402030083,402040079], // at fighter
        [406000078,406010076,406020087,406030087,406040085], // at mage
        [401000096,401010090,401020087,401030098,401040087], // demonic swordman
        [406000078,406010076,406020087,406030087,406040085], // creator mage
        [401000096,401010090,401020087,401030098,401040087], // at swordman
        [401000096,401010090,401020087,401030098], // knight
        [414000088,414010084,414020068,414030058], // demonic lancer
        [408000083,408010081,408020077,408030081,408040082], // at priest
        [416000051,416010049,416020049,416030049], // gun blader
    ];

    internal static int Weapon(int job,int option) =>
        (uint)job<(uint)Weapons.Length && (uint)option<(uint)Weapons[job].Length
            ? Weapons[job][option] : 0;
    private static readonly System.Collections.Generic.HashSet<long> StandaloneWeapons=
        Weapons.SelectMany(g=>g).Select(i=>(long)i).ToHashSet();
    internal static bool IsWeapon(long item)=>StandaloneWeapons.Contains(item);
    internal static bool IsRental(long item)=>Source(item)!=0 || IsWeapon(item);
}

public sealed partial class CharStore
{
    // 换租在一次角色存档提交中进行，任何失败都保留原件。只收回本入口带到期标记的武器。
    internal CharRow? RentPcWeapon(CharRow row,int index,DateTimeOffset now,out string reason)
    {
        reason="请在网吧武器租赁中选择本职业的一把武器";
        int item=PcRoomRental.Weapon(row.Job,index);
        if(item==0 || row.Level<1)return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var worn=GetEquipment(row).ToList();
        var bag=GetInventory(row);
        var old=GetCraftState(row).Where(p=>PcRoomRental.IsWeapon(p.Value.Item) &&
            p.Value.GrowthUntil>now.ToUnixTimeSeconds()).ToArray();
        reason="租赁记录已变化，请重新打开租赁窗口";
        if(old.Length>1 || bag.GroupBy(x=>x.Slot).Any(g=>g.Count()>1) ||
            worn.GroupBy(x=>x.EquipSlot).Any(g=>g.Count()>1))return null;
        foreach(var (key,entry) in old)
        {
            if(key<3 || key>=131072 || !entry.NoDisassembly || !entry.NoEpicExchange ||
               entry.PrivilegeLease!=0)return null;
            if(entry.Item==item){reason="当前已租赁这把武器，请在装备栏或穿戴栏查看";return null;}
            if(LockedForCraft(root,key)){reason="请先解锁原网吧租赁武器";return null;}
            int removed=key>=65536
                ? worn.RemoveAll(x=>x.EquipSlot==key-65536 && x.ItemId==entry.Item)
                : bag.RemoveAll(x=>x.Slot==key && x.ItemId==entry.Item && x.Count==1);
            if(removed!=1 || !ClearBagPosition(root,row,key,false))return null;
        }
        string state=WithInventory(WithEquipment(root.ToJsonString(),worn),bag);
        var cleared=row with {StateJson=state};
        if(!GetInventory(cleared).OrderBy(x=>x.Slot).SequenceEqual(bag.OrderBy(x=>x.Slot)) ||
            !GetEquipment(cleared).OrderBy(x=>x.EquipSlot).SequenceEqual(worn.OrderBy(x=>x.EquipSlot)))return null;
        reason="请在装备栏留出一格，原网吧武器已保留";
        if(!PlaceInBag(cleared,bag,item,1,out var receipt,gear:true) || !receipt.IsNew)return null;
        reason="租赁未保存，请重新选择武器";
        string? next=WriteReceivedItems(cleared,state,bag);
        if(next==null)return null;
        var craft=GetCraftState(row with {StateJson=next});
        // 本表 76 个职业选项均为 7、3、1，属性成长由原装备脚本控制。
        long end=PcRoomRental.Reset(now);
        var mark=new CraftState(item,Upgrade:7,Forge:3,NoDisassembly:true,NoEpicExchange:true,GrowthUntil:end);
        craft[receipt.Slot]=mark;
        var proposed=row with {StateJson=WithCraftState(next,craft)};
        var recorded=GetCraftState(proposed);
        if(end<=DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
            !recorded.TryGetValue(receipt.Slot,out var value) || value!=mark ||
            !GetInventory(proposed).OrderBy(x=>x.Slot).SequenceEqual(bag.OrderBy(x=>x.Slot)) ||
            !GetEquipment(proposed).OrderBy(x=>x.EquipSlot).SequenceEqual(worn.OrderBy(x=>x.EquipSlot)))return null;
        return CommitCharacterState(row,proposed.StateJson);
    }
}

public sealed partial class GameServer
{
    // C485 的第一字节区分租赁服务。网吧武器选择一件，组为 0，最后一字节从 0 计。
    private async Task RentPcWeaponAsync(Stream stream,GameSession s,byte[] body)
    {
        bool player=CurrentPlayer(s) && s.Selected!=null && s.Selected.AccountId==s.Account;
        string reason=!player || s.Phase!="Town" || s.SpecialRunKind!=0 ? "请在城镇中租赁武器" :
            !s.Perks.HasRewardGrade ? "需要传说或史诗网吧特权" : "";
        CharRow? saved=null;
        if(reason.Length==0)
        {
            if(body is [1,1,0,var choice])
                saved=_store.RentPcWeapon(s.Selected!,choice,DateTimeOffset.UtcNow,out reason);
            else reason="请选择一把网吧武器";
        }
        if(saved!=null)ApplyTicketRow(s,saved);
        // N13 全量刷新旧穿戴槽与背包。A485 成功时无额外删除项，勿将复用格再次清空。
        if(player && s.Phase=="Town" && s.Selected is {} current)
        {
            await SendAsync(stream,s,0,13,Packets.WornSnapshot13(current),"pc-weapon-worn13");
            await SendAsync(stream,s,0,13,Packets.ItemMain13Town((uint)Math.Max(0,CharStore.GetGold(current)),
                CharStore.GetInventory(current),CharStore.GetExpansionExtraSlots(current),CharStore.GetUnsealed(current),
                CharStore.GetDurability(current)),"pc-weapon-bag13");
        }
        await SendAsync(stream,s,1,485,saved==null?Packets.Fail(1):new byte[]{1,0},
            saved==null?"pc-weapon-refused485":"pc-weapon-rented485");
        if(player)await ActivityFeedbackAsync(stream,s,saved==null?"网吧武器 · "+reason:
            "网吧武器已放入装备栏，下次早 6 点回收。换租将收回原租赁武器。");
    }
}
