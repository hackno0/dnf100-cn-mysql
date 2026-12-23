#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class CharStore
{
    internal sealed record PanelGift(long Id,int Count=1,CraftState? Gear=null,byte[]? Raw=null);

    internal static object PanelJades(CharRow row)
    {
        var c=MiangCatalog.Current;
        return new{
            tickets=c.CompassesByItemId.Values.OrderBy(x=>x.Floor).ThenBy(x=>x.ItemId)
                .Select(x=>new{x.ItemId,x.Floor,x.Party,x.Special,x.Damaged,x.Trade}),
            jades=c.Data.OddDefinitions.Values.OrderBy(x=>x.ItemId).Select(x=>new{x.ItemId,x.Real,x.Mounts,
                rank=MiangCatalog.RarityRank(x.Rarity),name=MiangCatalog.RarityName(x.Rarity),seal=x.Attach=="sealing"}),
            real=c.Data.RealOddOptions,other=c.Data.VirtualOddOptions,
            owned=JadeInventory.Read(row).Concat(JadeInventory.ReadCompasses(row)).Select(x=>new{x.Slot,x.ItemId})
        };
    }

    internal static object PanelOutfits(CharRow row)=>new{
        worn=GetWornAvatars(row).Select(x=>new{x.Slot,x.ItemId,x.Ability}),
        bag=GetAvatarInventory(row).Select(x=>new{x.Slot,x.ItemId,x.Ability}),
        room=LastAvatarSlot(row)+1-GetAvatarInventory(row).Count
    };

    private static byte[] PanelRoll(long item,JsonElement args)
    {
        var c=MiangCatalog.Current;
        if(c.FindCompass(item)!=null)return JadeInventory.CreateCompass(item);
        var odd=c.FindOdd(item)??throw new InvalidDataException("找不到此未央物品。");
        var raw=JadeInventory.Create(item,args.Number("floor",1,18));
        if(!args.GetProperty("seal").GetBoolean())raw[13]=0;
        if(args.TryGetProperty("lines",out var list))
        {
            int n=MiangCatalog.RarityRank(odd.Rarity);
            if(list.GetArrayLength()!=n||n is <1 or >4)throw new InvalidDataException("品级与词条数量不符。");
            Array.Clear(raw,128,8);
            int i=0,power=0;
            var used=new HashSet<int>();
            foreach(var line in list.EnumerateArray())
            {
                int id=line.Number("id",1,255);
                var def=(odd.Real?c.Data.RealOddOptions:c.Data.VirtualOddOptions).SingleOrDefault(o=>o.Id==id);
                if(def==null||(!odd.Real&&(!used.Add(id)||def.Mount!=odd.Mounts[Math.Min(i,odd.Mounts.Length-1)])))
                    throw new InvalidDataException("玉荣词条颜色不适用或有重复。");
                int v=line.Number("value",def.Minimum,def.Maximum);
                raw[128+i]=(byte)id;
                raw[132+i]=odd.Real?unchecked((byte)checked((sbyte)v)):checked((byte)v);
                power+=Math.Abs(v)*c.Data.PowerSeparation;
                ++i;
            }
            if(!odd.Real)power=c.VirtualOddPower(raw);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(136),(ushort)Math.Min(65535,power));
        }
        if(!c.CompleteOdd(raw))throw new InvalidDataException("词条不完整，请换来源阶或重新选择词条。");
        return JadeInventory.Validate(item,raw);
    }

    internal static List<PanelGift> PanelGifts(CharRow row,string panel,JsonElement args)
    {
        var gifts=new List<PanelGift>();
        if(panel=="jade")
        {
            int item=args.Number("item",1,int.MaxValue);
            int amount=args.Number("quantity",1,9);
            for(int i=0;i<amount;i++)gifts.Add(new(item,Raw:PanelRoll(item,args)));
            return gifts;
        }
        var items=args.GetProperty("items");
        if(items.GetArrayLength() is <1 or >9)throw new InvalidDataException("请选 1 至 9 件物品。");
        var parts=new HashSet<int>();
        foreach(var entry in items.EnumerateArray())
        {
            long id=entry.Number("itemId",1,int.MaxValue);
            if(id is >=490840000 and <=490851474||JadeInventory.IsJade(id)||JadeInventory.IsCompass(id)||
                PcRoomRental.IsRental(id)||PrivilegeRentals.Contains(id))
                throw new InvalidDataException("租赁、临时和未央专用物品请走对应入口。");
            int part=AvatarWornSlot(id);
            if(part>=0&&!AvatarOptionRules.CanWear(row,id,AvatarOptionRules.Default(id)))
                throw new InvalidDataException("所选装扮与角色不符，请重新选择。");
            if(panel=="closet"&&(part<0||!parts.Add(part)))throw new InvalidDataException("请选择可识别且部位不重复的装扮。");
            int amount=entry.Number("count",1,1000000);
            int level=entry.Number("level",0,31),type=entry.Number("attribute",0,4),forge=entry.Number("forge",0,8);
            bool gear=EditableGear(id);
            if((level!=0||type!=0||forge!=0)&&(!gear||forge>0&&WornSlotForEquipment(id)!=11||
               RemodelCN.CanRemodel(id)&&(type!=0||forge!=0)))throw new InvalidDataException("该装备不支持所选强化、增幅或锻造。");
            if(gear||part>=0)
            {
                if(amount+gifts.Count>9)throw new InvalidDataException("每批最多 9 封邮件。");
                for(int i=0;i<amount;i++)gifts.Add(new(id,1,gear&&(level!=0||type!=0||forge!=0)?new CraftState(id,Type:type,Upgrade:level,Forge:(byte)forge):null));
            }
            else gifts.Add(new(id,amount));
        }
        if(gifts.Count>9)throw new InvalidDataException("每批最多 9 封邮件。");
        return gifts;
    }

    private static string? PanelPutAvatar(CharRow row,long id,long now)
    {
        int ability=AvatarOptionRules.Default(id);
        if(AvatarWornSlot(id)<0||!AvatarOptionRules.CanWear(row,id,ability))return null;
        var bag=GetAvatarInventory(row);
        var used=bag.Select(x=>x.Slot).ToHashSet();
        if(used.Count!=bag.Count)return null;
        int slot=FirstFreeSlot(used,0,LastAvatarSlot(row));
        if(slot<0)return null;
        bag.Add((slot,id,3,now,1,ability));
        return WithAvatarInventory(row.StateJson,bag);
    }
    internal object PanelAddOutfits(CharRow row,List<PanelGift> gifts)
    {
        var next=row;
        foreach(var g in gifts)next=next with{StateJson=PanelPutAvatar(next,g.Id,DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            ??throw new InvalidDataException("装扮栏已满或职业不符，整批未发。")};
        return SaveGm(row,JsonNode.Parse(next.StateJson)!.AsObject(),$"已放入装扮栏 {gifts.Count} 件。");
    }
    internal object PanelAddJades(CharRow row,List<PanelGift> gifts)
    {
        var next=row;
        foreach(var g in gifts)
        {
            bool ticket=JadeInventory.IsCompass(g.Id);
            int slot=ticket?JadeInventory.FreeCompassSlot(next):JadeInventory.FreeSlot(next);
            if(slot<0)throw new InvalidDataException("专用栏已满，整批未发。");
            next=next with{StateJson=ticket?JadeInventory.AddCompass(next.StateJson,slot,g.Id,g.Raw!):JadeInventory.Add(next.StateJson,slot,g.Id,g.Raw!)};
        }
        return SaveGm(row,JsonNode.Parse(next.StateJson)!.AsObject(),$"已放入未央专用栏 {gifts.Count} 件。");
    }
}
