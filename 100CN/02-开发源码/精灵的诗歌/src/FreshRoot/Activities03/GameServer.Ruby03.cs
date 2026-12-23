#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 42/0 艾丽西亚·亚丁。100000655 仍由 12404、12405、12406 的原剧情入口管理。
    private RubyFloor03.Run? SelectRuby03(GameSession s,uint requested)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || s.SpecialRunKind!=0 ||
            s.Town!=42 || s.Area!=0 || !CharStore.RubyUnlocked03(row) ||
            !RubyFloor03.Managed(requested)) return null;
        if (RubyFloor03.Hidden(requested))
            return RubyFloor03.Find(s) is {} from && RubyMayEnterTomb(s,from,requested)
                ? RubyFloor03.PlanTomb(from,requested) : null;
        if (s.PartyId!=0)
        {
            var party=_parties.Members(s.PartyId);
            if (party.Count!=1 || party[0].Item2!=row.Id) return null;
        }
        var now=DateTimeOffset.UtcNow;
        string week=CharStore.DungeonCountsWeek(now);
        int done=CharStore.RubyCleared03(row,week);
        uint next=RubyFloor03.Next(done);
        if (next==0 || !GmPanelRates.FreeFatigue && CharStore.GetFatigueAt(row,now)<1) return null;
        if (s.Phase=="Town")
        {
            // 默认第一层按钮只续进保存的下一层。指定层号不能跳层或重入已结算的层。
            if (requested!=RubyFloor03.First && requested!=next) return null;
        }
        else if (s.Phase!="Dungeon" || !s.SettlementPublished || requested!=next ||
            RubyFloor03.Find(s) is not {} previous || !previous.Won(s) ||
            previous.Week!=week || previous.Floor!=done || !CharStore.RubyReceipt03(row,previous,settled:true)) return null;
        return RubyFloor03.Plan(row,done,week);
    }

    private bool RubyDeathAllowed03(GameSession s) =>
        CurrentPlayer(s) && !s.SettlementStarted && !s.SettlementPublished &&
        RubyFloor03.Find(s)?.InRoom(s)==true;

    private bool StrongRubyStone03(GameSession s) =>
        CurrentElfRing(s) is { Set:43,Effect.Buff:1390 } ring && EligibleElfRing(s,ring.Effect);

    private DungeonGroundDrop[] RollRubyStone03(GameSession s,ushort actor)
    {
        if (!RubyDeathAllowed03(s) || RubyFloor03.Find(s) is not {} run ||
            !run.Actors.TryGetValue(s.MapId,out var actors)) return [];
        var mob=Array.Find(actors,m=>m.Actor==actor);
        if (mob.Actor!=actor || mob.Object!=0 || mob.Type==3 || !run.Rolled.Add(actor)) return [];

        // 单机适配。原版有替换物及被动效果，未见服务器专属概率。
        // 同一个普通怪只取一次本版可堆叠物权重，命中后才替换，不再单抽第二块。
        if (!DungeonRewards.JewelPouchRoll(mob.Level,mob.Type,s.DungeonDifficulty,1)) return [];
        long item=StrongRubyStone03(s) ? RubyFloor03.BrightStone : RubyFloor03.NormalStone;
        ushort scene=checked((ushort)(2000+s.GroundDrops.Count));
        uint key;
        do key=(uint)Random.Shared.Next(10000,int.MaxValue); while (s.GroundDrops.ContainsKey(key));
        var drop=new DungeonGroundDrop(key,scene,item,1,s.MapId);
        s.GroundDrops.Add(key,drop);
        return [drop];
    }

    // 两种石头都是 [virtual]。只让原图拾取触发各自的 40 秒被动，
    // 不作普通背包物品，不保存 buff，不将拾取重试再广播为一次新的效果。
    private async Task PickRubyStone03Async(Stream stream,GameSession s,DungeonGroundDrop drop)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || RubyFloor03.Find(s)?.InRoom(s)!=true ||
            s.MapId!=drop.Map || drop.Count!=1 || drop.Picked ||
            drop.Item is not (RubyFloor03.NormalStone or RubyFloor03.BrightStone) ||
            !s.GroundDrops.TryGetValue(drop.Key,out var current) || current!=drop ||
            (drop.Item==RubyFloor03.BrightStone && !StrongRubyStone03(s)))
        {
            await SendAsync(stream,s,1,43,Packets.Fail(22),"ruby-stone-unavailable43");
            return;
        }
        s.GroundDrops[drop.Key]=drop with { Picked=true,Slot=-1 };
        await SendAsync(stream,s,1,43,new byte[]{1},"ruby-stone43");
        await SendAsync(stream,s,0,39,Packets.GroundPicked(drop,(ushort)row.Id,-1),"ruby-stone39");
    }

    private bool SaveRubyClear03(GameSession s)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || !s.SettlementStarted ||
            s.SettlementPublished || RubyFloor03.Find(s) is not {} run || !run.Won(s)) return false;
        var saved=_store.CompleteRuby03(row,run);
        if (saved==null && !_store.PostgresUp && _store.FindCharacter(row.Id) is {} actual && actual!=row &&
            CurrentPlayer(s) && s.Selected==row && actual.AccountId==s.Account &&
            (CharStore.RubyReceipt03(actual,run,false) || CharStore.RubyReceipt03(actual,run,true)))
        {
            ApplyTicketRow(s,actual);
            saved=_store.CompleteRuby03(actual,run);
        }
        if (saved==null) return false;
        if (row!=saved) ApplyTicketRow(s,saved);
        return true;
    }

    private async Task PublishRubyClear03Async(Stream stream,GameSession s)
    {
        // DGN [reward card] 0 / [result board] 0。沿用已有无翻牌的回城/继续入口。
        s.FreeCardClaimed=true;
        s.CardRound=null;
        s.AutoCardDue=default;
        var run=RubyFloor03.Find(s);
        bool more=run!=null && run.Week==CharStore.DungeonCountsWeek(DateTimeOffset.UtcNow) &&
            RubyFloor03.Next(run.Floor)!=0 && s.Selected is {} row && (GmPanelRates.FreeFatigue || CharStore.GetFatigue(row)>0);
        await SendAsync(stream,s,0,36,FatiguePacketFor(s),"ruby-fatigue36");
        await PublishRubyWindowAsync(stream,s,progress:true);
        if (run!=null && RubyMayEnterTomb(s,run,run.Portal))
        {
            await SendRubyLayerAsync(stream,s,run.Portal,run.Floor);
            await ActivityFeedbackAsync(stream,s,"红玉的诅咒 · 发现伪墓，可选择进入，消耗 3 点疲劳值");
            more=true;
        }
        else if (run is { IsTomb:true } && run.Week==CharStore.DungeonCountsWeek(DateTimeOffset.UtcNow))
        {
            await SendRubyLayerAsync(stream,s,0,run.Floor);
            string boxes=string.Join("、",Array.ConvertAll(run.TombBoxes,RubyBoxName));
            await ActivityFeedbackAsync(stream,s,$"伪墓 · {boxes}已放入红玉匣，本次可合成一次");
        }
        await SendAsync(stream,s,0,261,new byte[]{(byte)(more?9:1)},"ruby-options261");
    }
}
