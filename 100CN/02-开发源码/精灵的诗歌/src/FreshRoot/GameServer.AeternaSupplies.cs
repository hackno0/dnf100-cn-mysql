#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class AeternaCN
{
    internal const long Aid=490019768;
    internal static bool TalinMedicine(long item) => item is >=490019763 and <=490019766 or Aid or 490019769 or 490019772;
    internal static bool UsableSupply(long item) => item is >=490019558 and <=490019568 ||
        TalinMedicine(item) || DisguisePotion(item);
    internal sealed record Destination(uint Area,int X,int Y,string Place);

    // [ilrustrea way point] specifies an area of town 47, not a dungeon or a spawn id.
    internal static Destination? Waypoint(long item) => item switch
    {
        490019565 => new(54,1531,392,"黄金平原"),
        490019566 => new(18,524,307,"迷失沙漠"),
        490019567 => new(33,946,468,"刀刃溪谷"),
        490019568 => new(49,729,372,"黑风之森"),
        _ => null
    };

    internal static RegularPotions.Potion Timer(long item) => item switch
    {
        Aid => new(1,10000,1,false,0),
        490019772 => new(1,10000,0,false,0),
        >=490019763 and <=490019766 or 490019769 => new(1,10000,10,false,0),
        _ when DisguisePotion(item) => new(100,10000,checked(-(int)item),false,0),
        >=490019565 and <=490019568 => new(100,5000,0,false,0),
        _ => new(100,1000,checked(-(int)item),false,0)
    };
}

public sealed partial class CharStore
{
    internal CharRow? UseExpeditionSupply(CharRow row,ushort slot,long item,Dictionary<int,long> timers)
    {
        lock(_gate)
        {
            if(!AeternaCN.UsableSupply(item) || !ExpeditionCurrent(row) ||
                !AllowedBagPosition(row,item,slot)) return null;
            if(AeternaCN.Waypoint(item) is {} target &&
                (ExpeditionProfile(row)?.Level ?? 0)<AeternaCN.AreaLevel(target.Area)) return null;
            // The material line of Talin's original supply is a shop price.
            // Consuming an existing item never charges another 100 guardian coins.
            return RemoveBagItems(row,[(0u,slot,item,1L)],AeternaCN.Timer(item),timers);
        }
    }
}

public sealed partial class GameServer
{
    private async Task UseExpeditionSupplyAsync(Stream stream,GameSession s,ushort slot,uint instance,long item)
    {
        async Task Reject(string text)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"ilrustrea-supply-denied44");
            if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"永恒大陆 · "+text+"，未扣道具。");
        }
        if(!CurrentPlayer(s) || !ExpeditionChannel(s) || s.Selected is not {} row)
        { await Reject("该道具只能在永恒大陆使用"); return; }
        var target=AeternaCN.Waypoint(item);
        var view=s.ExpeditionView;
        bool disguise=AeternaCN.DisguisePotion(item);
        if(disguise)
        {
            if(view==null || view.Character!=row.Id || row.Level<100 ||
                (!ExpeditionTown(s) && s.Expedition?.CanUseSupply(s)!=true))
            { await Reject("请在永恒大陆使用变身药水"); return; }
            if(view.PendingDisguise is {} claim && claim.Waiting(Environment.TickCount64))
            { await Reject("上一瓶变身药水还在生效中"); return; }
        }
        else if(target!=null)
        {
            if(!ExpeditionTown(s) || s.Expedition!=null)
            { await Reject("请在永恒大陆城镇使用移动卷轴"); return; }
            int level=AeternaCN.AreaLevel(target.Area);
            if((_store.ExpeditionProfile(row)?.Level ?? 0)<level)
            { await Reject($"前往{target.Place}需要探险等级 {level} 级"); return; }
            if(s.Area==target.Area && s.X==target.X && s.Y==target.Y)
            { await Reject("已经在卷轴的目的地"); return; }
        }
        else if(s.Expedition?.CanUseSupply(s)!=true)
        { await Reject("请在永恒大陆挑战中使用"); return; }

        var timer=AeternaCN.Timer(item);
        if(s.PotionReadyAt.GetValueOrDefault(timer.Key)>Environment.TickCount64)
        { await Reject("道具还在冷却中"); return; }
        var saved=_store.UseExpeditionSupply(row,slot,item,s.PotionReadyAt);
        if(saved==null)
        { await Reject("请检查格子、锁定状态和道具数量后重试"); return; }
        if(disguise) view!.PendingDisguise=new((int)item,0,Environment.TickCount64);
        // A successful C44 lets the original client execute its HP, throw or set
        // action. A use by itself does not grant a boss defeat or quest progress.
        await ConfirmExpeditionItemAsync(stream,s,row,saved,slot,instance,item);
        if(target==null) return;
        s.ChannelEntryAreaPending=false;
        s.Area=target.Area;
        s.X=target.X;
        s.Y=target.Y;
        await SendTownAreaAsync(stream,s);
        await SendExpeditionFieldAsync(stream,s,true);
        await ActivityFeedbackAsync(stream,s,"永恒大陆 · 已到达"+target.Place+"。");
    }
}
