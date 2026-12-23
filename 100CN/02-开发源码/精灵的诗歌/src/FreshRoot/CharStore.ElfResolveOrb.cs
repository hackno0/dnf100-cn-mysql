#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

// FIX-0014: CN (r)cerashop.etc 106191 and chn_490710881.stk.
// The built-in offline edition keeps the original transaction and reward
// pool available without the 2022 cutoff. No other cash products are changed.
internal static class ElfResolveOrb
{
    internal const uint Product=106191;
    internal const long Ticket=490710881;
    internal const int Gold=2_000_000;
    internal const int Crystals=10;
    internal const long Crystal=3037;
    internal const long First=490710844, Last=490710855;
    internal const int Stack=1000;
    internal static bool Bead(long item) => item is >=First and <=Last;

    // chn_name_490710844..855 and the linked creature enchant cards
    // 490708072..082, 490710856. Weights total 10000, including the input.
    private static readonly (string Name,string Stat,int Weight)[] Pool=
    [
        ("武力","力量 +50",800), ("智慧","智力 +50",800),
        ("活力","体力 +50",800), ("冥想","精神 +50",800),
        ("物理攻击","物理攻击力 +60",800), ("魔法攻击","魔法攻击力 +60",800),
        ("独立攻击","独立攻击力 +60",800), ("火属性增幅","火属性强化 +16",900),
        ("冰属性增幅","冰属性强化 +16",900), ("暗属性增幅","暗属性强化 +16",900),
        ("光属性增幅","光属性强化 +16",900), ("所有属性增幅","所有属性强化 +14",800)
    ];

    internal static string Describe(long item)
    {
        if (!Bead(item)) return "";
        var entry=Pool[(int)(item-First)];
        return $"精灵之决意 [{entry.Name}]（{entry.Stat}）";
    }

    internal static long Roll()
    {
        int n=RandomNumberGenerator.GetInt32(10_000);
        for (int i=0;i<Pool.Length;i++)
        {
            n-=Pool[i].Weight;
            if (n<0) return First+i;
        }
        throw new InvalidDataException("精灵之决意宝珠原表权重不完整。");
    }
}

public sealed partial class CharStore
{
    internal PurchasedItem? BuyElfResolveTicket(CharRow row,int quantity)
    {
        if (row.Level<1 || quantity is <1 or >32 ||
            !CashShopCatalog.TryGet(ElfResolveOrb.Product,out var offer) ||
            offer is not {Item:ElfResolveOrb.Ticket,Count:1,Cera:0}) return null;
        int gold=GetGold(row), cost=checked(ElfResolveOrb.Gold*quantity);
        if (gold<cost) return null;
        var bag=GetInventory(row);
        if (!PlaceInBag(row,bag,ElfResolveOrb.Ticket,quantity,out var grant,quickFirst:true)) return null;
        var state=WriteReceivedItems(row,WithGold(row.StateJson,gold-cost),bag);
        if (state==null || GetGold(row with {StateJson=state})!=gold-cost) return null;
        var saved=CommitCharacterState(row,state);
        return saved==null ? null : new PurchasedItem(saved,grant.Slot,grant.Count,
            grant.IsNew,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    internal sealed record ElfOrbReceipt(CharRow Row,long Source,long Output,int ResultSlot);

    // Either order is accepted. Identify the two selected cells by their
    // contents. Never substitute a different unlocked ticket or bead.
    internal ElfOrbReceipt? ConvertElfResolveOrb(CharRow row,int first,int second,long expectedOrb,out string error)
    {
        error="请选择一张变更券和一颗精灵之决意宠物宝珠。";
        if (row.Level<1 || first==second || first is <3 or >ushort.MaxValue ||
            second is <3 or >ushort.MaxValue) return null;
        var inventory=GetInventory(row);
        var selected=inventory.Where(p=>p.Slot==first || p.Slot==second).ToArray();
        if (selected.Length!=2 || selected[0].Slot==selected[1].Slot ||
            selected.Any(p=>p.Count<1 || !AllowedBagPosition(row,p.ItemId,p.Slot))) return null;
        var ticket=selected.FirstOrDefault(p=>p.ItemId==ElfResolveOrb.Ticket);
        var bead=selected.FirstOrDefault(p=>ElfResolveOrb.Bead(p.ItemId));
        if (ticket.ItemId!=ElfResolveOrb.Ticket || bead.ItemId==0) return null;
        if (expectedOrb!=0 && bead.ItemId!=expectedOrb)
        {
            error="所选宝珠已经变化，请刷新物品栏后重新选择。";
            return null;
        }
        if (LockedInBag(row,ticket.Slot) || LockedInBag(row,bead.Slot))
        {
            error="变更券或所选宝珠已锁定，请先解锁。";
            return null;
        }

        var costs=new List<(uint Reason,int Slot,long TemplateId,long Count)>
        {
            (0,ticket.Slot,ticket.ItemId,1),
            (0,bead.Slot,bead.ItemId,1)
        };
        int left=ElfResolveOrb.Crystals;
        foreach (var cell in inventory.Where(p=>p.ItemId==ElfResolveOrb.Crystal)
            .OrderBy(p=>p.Slot==FixedCubeSlot(ElfResolveOrb.Crystal)?0:1).ThenBy(p=>p.Slot))
        {
            if (LockedInBag(row,cell.Slot)) continue;
            int take=(int)Math.Min(left,cell.Count);
            if (take<=0) continue;
            costs.Add((0,cell.Slot,cell.ItemId,take));
            left-=take;
            if (left==0) break;
        }
        if (left!=0)
        {
            error=$"每次需要 10 个无色小晶块，还缺 {left} 个可用的小晶块。";
            return null;
        }

        error="物品状态已变化，本次没有转换。请刷新后重新选择。";
        var root=PrepareBagRemoval(row,costs,out var bag);
        if (root==null) return null;

        // Plan against the remaining inventory before drawing. Rejecting a
        // result after the draw would favor items already in the bag.
        for (long item=ElfResolveOrb.First;item<=ElfResolveOrb.Last;item++)
        {
            if (!PetBeads.Rules.Value.ContainsKey(item))
            {
                error="宠物附魔资料不完整，本次没有转换。";
                return null;
            }
            if (!PlaceInBag(row,new(bag),item,1,out var candidate) || candidate.Count>ElfResolveOrb.Stack)
            {
                error="消耗品栏空间不足，请空出一格再转换。";
                return null;
            }
        }
        long winner=ElfResolveOrb.Roll();
        if (!PlaceInBag(row,bag,winner,1,out var result) || result.Count>ElfResolveOrb.Stack) return null;
        var state=WriteReceivedItems(row,root.ToJsonString(),bag);
        if (state==null) return null;
        var saved=CommitCharacterState(row,state);
        if (saved==null) return null;
        error="";
        return new(saved,bead.ItemId,winner,result.Slot);
    }
}

public sealed partial class GameServer
{
    private bool ElfOrbTown(GameSession s) =>
        CurrentPlayer(s) && s.Phase=="Town" && s.Selected is {Level:>=1} row && row.AccountId==s.Account &&
        ModCatalog.HasRepair("elf-resolve");

    private async Task BuyElfResolveTicketAsync(Stream stream,GameSession s,int quantity,int length)
    {
        var before=s.Selected;
        var grant=before!=null && length==4+15*quantity && ElfOrbTown(s)
            ? _store.BuyElfResolveTicket(before,quantity) : null;
        if (grant==null)
        {
            await SendAsync(stream,s,1,64,Packets.CashShopRejected(20,ElfResolveOrb.Product),"elf-orb-denied64");
        }
        else
        {
            ApplyTicketRow(s,grant.Row);
            int multiple=quantity>1 ? quantity : 0;
            await SendAsync(stream,s,1,64,Packets.CashShopPurchased(ElfResolveOrb.Product,multiple,multiple),"elf-orb-bought64");
            if (grant.IsNew)
                await SendAsync(stream,s,0,916,Packets.NewItem916(grant.Slot,ElfResolveOrb.Ticket,grant.Count),"elf-orb-new916");
            else
                await SendAsync(stream,s,0,14,Packets.UpdateItem14(grant.Slot,ElfResolveOrb.Ticket,grant.Count),"elf-orb-stack14");
        }
        if (s.Selected!=null)
        {
            await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)Math.Max(0,CharStore.GetGold(s.Selected))),"elf-orb-gold14");
            await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(s.Selected)),"elf-orb-cera53");
        }
    }

    // C44 is the opening click only. No charge until an explicit choice.
    private async Task OpenElfResolveTicketAsync(Stream stream,GameSession s,ushort slot,uint instance)
    {
        if (!ElfOrbTown(s) || s.Selected is not {} row || !CharStore.AllowedBagPosition(row,ElfResolveOrb.Ticket,slot) ||
            CharStore.LockedInBag(row,slot))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"elf-orb-open-denied44");
            return;
        }
        var current=CharStore.GetInventory(row).FirstOrDefault(x=>x.Slot==slot && x.ItemId==ElfResolveOrb.Ticket);
        if (current.Count<=0)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"elf-orb-open-changed44");
            return;
        }
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);
        ack.Add(0);
        Wire.PutU32(ack,instance);
        Wire.PutU32(ack,(uint)ElfResolveOrb.Ticket);
        await SendAsync(stream,s,1,44,ack.ToArray(),"elf-orb-select44");
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,ElfResolveOrb.Ticket,current.Count),"elf-orb-preserve14");
    }

}
