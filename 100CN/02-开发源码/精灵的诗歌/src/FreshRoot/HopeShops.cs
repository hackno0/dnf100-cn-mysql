#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static partial class HopeShops
{
    internal const uint Album=10307437,GoldenBox=490011161;

    internal static bool SpecialGoods(long item) => Stock.ContainsKey(item);
    internal static bool Conversion(long item) => Stock.TryGetValue(item,out var p) && p.Conversion;

    internal static Price? Find(CharRow row,uint town,uint area,uint npc,uint shop,uint item)
    {
        if(town!=54 || area>1 || row.Level<90 || row.Job is <0 or >15 ||
           !Stock.TryGetValue(item,out var rule) || (rule.Jobs & (1<<row.Job))==0)return null;
        var cleared=CharStore.GetCompletedQuests(row);
        // BlackMarket_Before and BlackMarket_Liberation contain 611.
        // 6356 switches the NPC at this position to Zasura in the liberated phase.
        if(!cleared.Contains(5936u))return null;
        bool active=cleared.Contains(6356u)
            ? area==1 && cleared.Contains(6045u) && npc==100000175 && shop==100000065
            : npc==611 && shop==100000000;
        return active ? rule : null;
    }
}

public sealed partial class CharStore
{
    internal NpcBuyResult? BuyHopeGoods(CharRow row,uint town,uint area,uint npc,uint shop,
        uint item,uint quantity,DateTimeOffset time)
    {
        bool album=item==HopeShops.Album;
        if(quantity is 0 or > ushort.MaxValue || (album || item==HopeShops.GoldenBox) && quantity!=1 ||
           album && PostgresUp || HopeShops.Find(row,town,area,npc,shop,item) is not {} price)return null;
        long need=(long)price.Amount*quantity;
        if(need<=0 || need>int.MaxValue)return null;
        var lines=new List<(uint,int,long,long)>();
        foreach(var part in GetInventory(row).Where(i=>i.ItemId==price.Item).OrderBy(i=>i.Slot))
        {
            if(part.Count<=0 || !AllowedBagPosition(row,part.ItemId,part.Slot) || LockedInBag(row,part.Slot))continue;
            long used=Math.Min(need,part.Count);
            lines.Add((0u,part.Slot,part.ItemId,used));
            need-=used;
            if(need==0)break;
        }
        if(need!=0)return null;
        var root=PrepareBagRemoval(row,lines,out var inv);
        if(root==null || !PlaceInBag(row,inv,item,quantity,out var placement))return null;
        var state=WriteReceivedItems(row,root.ToJsonString(),inv);
        if(state==null)return null;
        CharRow? saved;
        if(album)
        {
            // Both NPCs sell the same weekly purchase. Store it outside the
            // character, with the debit and the item in a single file commit.
            lock(_gate)
            {
                var account=AdventureData(row.AccountId);
                string week=DungeonCountsWeek(time);
                if(account.HopeAlbumWeek==week)return null;
                saved=CommitTeamAndCharacter(row,account with {HopeAlbumWeek=week},state,row.Level);
            }
        }
        else saved=CommitCharacterState(row,state);
        return saved==null ? null : new(saved,placement.Slot,item,placement.Count);
    }
}
