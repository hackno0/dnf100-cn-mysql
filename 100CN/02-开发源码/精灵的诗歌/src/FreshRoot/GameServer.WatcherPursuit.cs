#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// 原物品来自美罐、探险记、花篮和土罐商店。次数是进对应地下城的次数，并非持续分钟。
internal sealed record WatcherPursuit(long Item,uint Dungeon,int Entries,bool Certain,int CoolGroup,int CoolMs)
{
    internal string Name => Dungeon==CharStore.EndDungeon ? "希洛克追击药水" :
        Certain ? "完美的普利昂追击药水" : "普利昂追击药水";
    internal static WatcherPursuit? Find(long item) => item switch
    {
        490026294=>new(item,CharStore.WatcherDungeon,5,false,490025335,60000),
        490026295=>new(item,CharStore.EndDungeon,1,false,490025336,0),
        490710356=>new(item,CharStore.WatcherDungeon,5,false,490709559,60000),
        490025772 or 490025854 or 490026086=>new(item,CharStore.WatcherDungeon,1,true,490709559,60000),
        _=>null
    };
}

public sealed partial class CharStore
{
    private const string PursuitKey="watcher_pursuit";
    private static int PursuitDay(DateTimeOffset now)=>
        DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime.AddHours(-6)).DayNumber;

    internal CharRow? UseWatcherPursuit(CharRow row,int slot,WatcherPursuit potion,out string reason)
    {
        reason="请检查物品位置、锁定状态和使用条件";
        if (PostgresUp || row.Level<100 || slot<3 || !AllowedBagPosition(row,potion.Item,slot) ||
            !ActivitySwitches.Enabled(FestivalSupplies.EventOf(potion.Item))) return null;
        var root=PrepareBagRemoval(row,[(0u,slot,potion.Item,1L)],out var inv);
        if (root==null) return null;
        var now=DateTimeOffset.UtcNow;
        int day=PursuitDay(now);
        if ((root[PursuitKey]??=new JsonObject()) is not JsonObject ledger) return null;
        string key=potion.Dungeon.ToString(),cooldown="cool_"+potion.CoolGroup;
        if (ledger[key] is JsonObject active && active["day"]?.GetValue<int>()>=day &&
            active["left"]?.GetValue<int>() is >0)
        {
            reason=$"该地下城的追击药水还剩 {active["left"]} 次，使用完后再喝";
            return null;
        }
        if (ledger[cooldown]?.GetValue<long>()>now.ToUnixTimeMilliseconds())
        {
            reason="该组药水仍在冷却中";
            return null;
        }
        ledger[key]=new JsonObject {["day"]=day,["item"]=potion.Item,["left"]=potion.Entries};
        if (potion.CoolMs>0) ledger[cooldown]=now.ToUnixTimeMilliseconds()+potion.CoolMs;
        var state=WriteReceivedItems(row,root.ToJsonString(),inv);
        if (state==null) return null;
        reason="状态未保存，请重试";
        return CommitCharacterState(row,state);
    }

    // 在门票、凝视之光、疲劳值和 watcher_visit 的同一份入场快照里扣一次。
    private static (WatcherPursuit? Potion,int Left) PlanWatcherCharge(JsonObject root,uint dungeon,
        DateTimeOffset now,ActivityControl? activities)
    {
        if (root[PursuitKey] is not JsonObject ledger ||
            ledger[dungeon.ToString()] is not JsonObject record ||
            record["day"]?.GetValue<int>()!=PursuitDay(now) ||
            WatcherPursuit.Find(record["item"]?.GetValue<long>()??0) is not {} potion ||
            potion.Dungeon!=dungeon || activities?.Enabled(FestivalSupplies.EventOf(potion.Item))!=true ||
            record["left"]?.GetValue<int>() is not int left || left<=0 || left>potion.Entries) return default;
        record["left"]=--left;
        return (potion,left);
    }
}

public sealed partial class GameServer
{
    private async Task UseWatcherPursuitAsync(Stream stream,GameSession s,ushort slot,uint instance,WatcherPursuit potion)
    {
        string reason="请用 100 级角色在普通城镇使用，须已加载裂缝和终末地图";
        CharRow? saved=null;
        if (CurrentPlayer(s) && s.Phase=="Town" && s.Selected is {} row && s.SpecialRunKind==0 &&
            s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s) && SupplyAvailable(s,potion.Item) &&
            ModCatalog.HasRepair("jewel-watcher-room-v1"))
            saved=_store.UseWatcherPursuit(row,slot,potion,out reason);
        if (saved==null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"watcher-potion-rejected44");
            await ActivityFeedbackAsync(stream,s,$"{potion.Name} · {reason}，未消耗");
            return;
        }
        ApplyTicketRow(s,saved);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);
        ack.Add(0);
        Wire.PutU32(ack,instance);
        Wire.PutU32(ack,(uint)potion.Item);
        await SendAsync(stream,s,1,44,ack.ToArray(),"watcher-potion44");
        long left=CharStore.GetInventory(saved).FirstOrDefault(i=>i.Slot==slot && i.ItemId==potion.Item).Count;
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,left>0?potion.Item:uint.MaxValue,left),"watcher-potion14");
        string target=potion.Dungeon==CharStore.EndDungeon ? "终末的引导" : "裂缝注视者";
        string effect=potion.Certain ? "必定出现普利昂" : "目标出现几率加倍";
        await ActivityFeedbackAsync(stream,s,$"{potion.Name} · 单人{target} {potion.Entries} 次，{effect}，早 6 点重置");
    }
}
