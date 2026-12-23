#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class Sanctuary
{
    internal const uint MaterialBag=490026539;

    // etc/independent_drop.etc rows 2002..2005 use the same three
    // weights and a 15-piece stack on all four bosses. The 2022-05-27
    // CN report confirms a guaranteed stack of 15 on Expert (勇士).
    // Lower tiers are inferred from the relative weights, not separately
    // documented quantities. Keep this local to these four rows.
    internal static int Marks(byte difficulty)
    {
        int weight=difficulty switch { 0=>26666, 1=>44444, 2=>66666, _=>0 };
        return (weight*15+33333)/66666;
    }

    internal static bool ValidReward(Run run,long item,long count) =>
        run.Layout.Dungeon>=Normal && run.Difficulty<=2 &&
        (item==Mark && count==Marks(run.Difficulty) ||
         item==MaterialBag && count==1 && run.Layout.Maze==1);
}

public sealed partial class GameServer
{
    private bool SanctuaryOpen(Sanctuary.Run run)
    {
        var schedule=Activities.Read();
        return schedule.MasterEnabled &&
            schedule.Events.FirstOrDefault(e=>e.Id==Sanctuary.Event) is {} entry &&
            (entry.StartUtc ?? DateTimeOffset.UnixEpoch)==run.Start &&
            ActivityControl.MayPeriod(entry,DateTimeOffset.UtcNow,out int day) &&
            (run.Layout.Dungeon-Sanctuary.First)%3<=day/7;
    }

    // The death notification carries the actual registered ground keys.
    // No award on entry, on the scenario actors, on a replay, or on C46.
    private static DungeonGroundDrop[] SanctuaryGround(GameSession s,ushort actor)
    {
        if (s.SanctuaryRun is not {} run || !run.Active(s) || s.DungeonId<Sanctuary.Normal ||
            s.MapId!=run.Layout.Boss || run.Furthest!=5 ||
            !Packets.TryGetRoomMonster(s.MapId,actor,out uint code,out _,out _) ||
            code!=Sanctuary.BossId(s.DungeonId,run.Layout.Maze) ||
            s.GroundDrops.Values.Any(d=>d.Map==s.MapId && d.Item==Sanctuary.Mark)) return [];

        var drops=new List<DungeonGroundDrop>(2);
        void Add(uint item,int count)
        {
            ushort scene=checked((ushort)(500+s.GroundDrops.Count));
            uint key;
            do { key=(uint)RandomNumberGenerator.GetInt32(10000,int.MaxValue); }
            while (s.GroundDrops.ContainsKey(key));
            var drop=new DungeonGroundDrop(key,scene,item,count,s.MapId);
            s.GroundDrops.Add(key,drop);
            drops.Add(drop);
        }
        Add(Sanctuary.Mark,Sanctuary.Marks(run.Difficulty));
        // Independent row 2006, one bag on the hidden encounter.
        if (code==109013890) Add(Sanctuary.MaterialBag,1);
        return drops.ToArray();
    }

    private async Task PickSanctuaryAsync(Stream stream,GameSession s,DungeonGroundDrop drop)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} before || s.SanctuaryRun is not {} run ||
            !run.Won(s) || !Sanctuary.ValidReward(run,drop.Item,drop.Count) ||
            !drop.Picked && !SanctuaryOpen(run))
        {
            await SendAsync(stream,s,1,43,Packets.Fail(22),"sanctuary-drop-invalid43");
            return;
        }
        if (!drop.Picked)
        {
            var saved=_store.PickSanctuary(s,drop);
            if (saved.Row is not {} after)
            {
                await SendAsync(stream,s,1,43,Packets.Fail(22),"sanctuary-pick-pending43");
                await ActivityFeedbackAsync(stream,s,drop.Item==Sanctuary.MaterialBag
                    ? "圣域降临 · 礼袋未保存，请检查背包空位后在本房间重新拾取。"
                    : "圣域降临 · 圣域之痕未保存，请在本房间重新拾取。");
                return;
            }
            ApplyTicketRow(s,after);
            s.GroundDrops[drop.Key]=drop=drop with {Picked=true,Slot=saved.Slot};
            if (drop.Item==Sanctuary.Mark) await UpdateAdventureProgressAsync(stream,s);
            else await SendQuestInventoryChangesAsync(stream,s,before,after);
            if (before!=after)
            {
                await UpdateJourneyAsync(s,JourneyFact.Pickup,item:drop.Item);
                await ActivityTextAsync(stream,s,drop.Item==Sanctuary.Mark
                    ? $"圣域降临 · 圣域之痕 ×{drop.Count} 已存入账号共用材料。"
                    : $"圣域降临 · 圣域的材料礼袋 ×1 已放入{RewardTab(saved.Slot)}，本版暂缺袋内材料。");
            }
        }
        await SendAsync(stream,s,1,43,new byte[]{1},"sanctuary-ground43");
        await SendAsync(stream,s,0,39,Packets.GroundPicked(drop,(ushort)before.Id,drop.Slot),"sanctuary-remove39");
    }

    private CharStore.StoryClear? SaveSanctuaryClear(GameSession s)
    {
        if (!CurrentPlayer(s) || s.SanctuaryRun is not {} run || !SanctuaryOpen(run)) return null;
        EnsureCardRound(s);
        var saved=_store.CommitSanctuaryClear(s,BladeSongOpen(),OpalExpAmount(OrdinaryClearBasis(s),OpalExp(s)));
        if (saved!=null) ApplyTicketRow(s,saved.Row);
        return saved;
    }
}

public sealed partial class CharStore
{
    internal (CharRow? Row,int Slot) PickSanctuary(GameSession s,DungeonGroundDrop drop)
    {
        if (PostgresUp || s.Selected is not {} row || s.SanctuaryRun is not {} run ||
            !run.Won(s) || drop.Map!=s.MapId || drop.Picked || drop.Raw!=null ||
            !s.GroundDrops.TryGetValue(drop.Key,out var current) || current!=drop ||
            !Sanctuary.ValidReward(run,drop.Item,drop.Count)) return (null,-1);
        lock (_gate)
        {
            if (!_file.Characters.Contains(row)) return (null,-1);
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            if (root["sanctuary_entry"]?.GetValue<string>()!=run.Token.ToString("N") ||
                (root["sanctuary_pickups"]??=new JsonObject()) is not JsonObject receipts) return (null,-1);
            string key=drop.Item.ToString(CultureInfo.InvariantCulture);
            if (receipts[key]!=null)
                return receipts[key]?["key"]?.GetValue<uint>()==drop.Key &&
                    receipts[key]?["count"]?.GetValue<long>()==drop.Count &&
                    receipts[key]?["slot"]?.GetValue<int>() is int oldSlot ? (row,oldSlot) : (null,-1);

            var team=AdventureData(row.AccountId);
            var bag=GetInventory(row);
            int slot=0;
            if (drop.Item==Sanctuary.Mark)
            {
                if (!team.Materials.Festival.Change(drop.Item,(int)drop.Count,out var marks)) return (null,-1);
                team=team with { Materials=team.Materials with { Festival=marks } };
            }
            else
            {
                if (!PlaceInBag(row,bag,drop.Item,drop.Count,out var placed)) return (null,-1);
                slot=placed.Slot;
            }
            receipts[key]=new JsonObject {["key"]=drop.Key,["count"]=drop.Count,["slot"]=slot};
            var state=root.ToJsonString();
            if (drop.Item==Sanctuary.MaterialBag)
            {
                var written=WriteReceivedItems(row,state,bag);
                if (written==null) return (null,-1);
                state=written;
            }
            var saved=CommitTeamAndCharacter(row,team,state,row.Level);
            return (saved,saved==null?-1:slot);
        }
    }

    internal StoryClear? CommitSanctuaryClear(GameSession s,bool growthOpen,uint basis)
    {
        if (PostgresUp || !s.Authed || !s.SettlementStarted || s.SettlementPublished ||
            s.Selected is not { Level: >=100 } row || s.SanctuaryRun is not {} run ||
            !run.Won(s) || s.DungeonEnteredAt==default) return null;
        var raw=JsonNode.Parse(row.StateJson)!.AsObject();
        string token=run.Token.ToString("N");
        if (raw["sanctuary_entry"]?.GetValue<string>()!=token ||
            raw["sanctuary_clear"]?.GetValue<string>()==token) return null;
        string state=PlanQuestAndTitleClear(row,s.DungeonId,s.DungeonDifficulty,default,null,s.EntryPetSerial);
        state=PetProgress.Grow(row,state,s.EntryPetSerial,s.PetFatiguePaid);
        var root=JsonNode.Parse(state)!.AsObject();
        // All six DGN files have [reward card] 1. Reuse the ordinary
        // reserved draw so that a retry or reconnect cannot draw twice.
        if (!PlanStoryCard(s,root)) return null;
        root["sanctuary_clear"]=token;
        var saved=CommitClearProgress(s,row,root.ToJsonString(),row.Level,growthOpen,null,basis);
        return saved==null ? null : new StoryClear(saved,row.Level,0);
    }
}
