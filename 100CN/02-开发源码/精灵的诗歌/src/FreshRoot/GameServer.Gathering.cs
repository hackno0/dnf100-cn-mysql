#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// 9608 TheEvildomgathering.dgn. Quest maps 9609/9610, the easy map and
// TheEvildomWar are separate. No ordinary drops, fatigue, XP or random gear.
internal sealed class GatheringRun
{
    internal const uint Dungeon=9608, Boss=109008152;
    private static readonly uint[][] Maps=[
        [312479,312464,312465,312466,312477],
        [312480,312465,312466,312467,312478],
        [312481,312466,312467,312468,312474],
        [312482,312467,312468,312464,312475],
        [312483,312468,312464,312465,312476]
    ];

    internal readonly Guid Entry=Guid.NewGuid();
    internal readonly int Day, Captain;
    internal readonly string Account;
    internal readonly SirocoQuestChain.Layout Route;
    internal GatheringRun(CharRow row,int day)
    {
        Day=day;
        Captain=row.Id;
        Account=row.AccountId;
        byte maze=(byte)Random.Shared.Next(Maps.Length);
        var path=Maps[maze];
        Route=new(0,Dungeon,path[0],path[^1],path[^1],
            path.Select((id,i)=>new SirocoQuestChain.Room(id,(byte)i,0,false)).ToArray(),maze);
    }

    internal bool Active(GameSession s) =>
        s.Gathering==this && s.Selected?.Id==Captain && s.Selected.AccountId==Account &&
        s.Account==Account && s.PartyId==0 && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
        s.ActiveDungeonRoute==Route && s.DungeonId==Dungeon && s.DungeonDifficulty==0 &&
        s.Phase=="Dungeon" && s.DungeonEnteredAt!=default && !s.PlayerDead &&
        s.Room>=0 && s.Room<Route.Rooms.Length && Route.Rooms[s.Room].Id==s.MapId;

    internal bool CanMove(GameSession s,SirocoQuestChain.Room to) =>
        Active(s) && !s.SettlementStarted && !s.SettlementPublished &&
        to.Y==0 && !to.Layer && Math.Abs(s.Room-to.X)==1 && GameServer.StoryRoomCleared(s,s.MapId);

    internal bool Won(GameSession s) =>
        Active(s) && s.MapId==Route.Boss &&
        Route.Rooms.Skip(1).Take(3).All(r=>Packets.RoomMonsterCount(r.Id)>0 &&
            GameServer.StoryRoomCleared(s,r.Id)) &&
        s.KilledByMap.TryGetValue(Route.Boss,out var dead) &&
        Packets.BaseRoomMonsters(Route.Boss).Any(m=>m.Item2==Boss && dead.Contains(m.Item1));

    // tagevildomgathering.etc [clear reward], in table order. The PVF
    // booster generators yield two materials and sometimes a named bead.
    internal CharRow? Before;
    internal string? Receipt;
    internal bool Queued, Explained;
    private Dictionary<int,int>? prize;
    internal Dictionary<int,int> Prize()
    {
        if (prize!=null) return prize;
        int roll=Random.Shared.Next(10000);
        int n=roll is >=9000 and <9400 ? 135 : 81;
        prize=new() { [10309367]=n, [10309368]=n };
        if (roll>=9400) prize[490012783+2*((roll-9400)/100)]=1;
        return prize;
    }
}

public static partial class Packets
{
    private static void LoadGatheringRooms(Dictionary<uint,ExtendedRoom> rooms)
    {
        int actor=402;
        void Register(uint map,params uint[] codes)
        {
            var spawn=new List<long[]>();
            var hostile=new List<int>();
            foreach (uint code in codes)
            {
                hostile.Add(actor);
                spawn.Add([actor++,code,135,code==GatheringRun.Boss ? 3 : 0,0,255]);
            }
            rooms[map]=new(map,0,0,spawn.ToArray(),hostile.ToArray());
        }
        for (uint map=312479;map<=312483;map++) Register(map);
        Register(312464,109008155);
        Register(312465,109008158);
        Register(312466,109008157);
        Register(312467,109008159);
        Register(312468,109008156);
        Register(312474,109008155,109008153,109008152);
        Register(312475,109008158,109008152,109008154);
        Register(312476,109008157,109008153,109008152);
        Register(312477,109008159,109008152,109008154);
        Register(312478,109008156,109008153,109008152);
    }
}

public sealed partial class CharStore
{
    internal GatheringRun? EnterGathering(CharRow row,out string reason)
    {
        lock (_gate)
        {
            reason="需达到95级，且同账号完成一次「东边吹来的风」。";
            if (PostgresUp || row.Level<95 || !_file.Characters.Contains(row) ||
                !_file.Characters.Any(c=>c.AccountId==row.AccountId && GetCompletedQuests(c).Contains(6308u))) return null;
            int day=AdventureServiceDay();
            var ledger=ChallengeLedger.Read(AdventureData(row.AccountId).ChallengeState);
            reason=ledger.GatheringDenied(day,row.Id) ?? "";
            return reason.Length==0 ? new GatheringRun(row,day) : null;
        }
    }

    // A change in allowance after selection does not consume anything. The
    // character inventory (or pending mail) and team ledger are one save.
    internal CharRow? FinishGathering(GameSession s,GatheringRun run,out string notice,out bool mailed,
        out bool expired)
    {
        lock (_gate)
        {
            notice="保存未完成，请重新结算。";
            mailed=expired=false;
            if (PostgresUp || !s.SettlementStarted || s.SettlementPublished ||
                !run.Won(s) || s.Selected is not {} row || !_file.Characters.Contains(row)) return null;
            var team=AdventureData(row.AccountId);
            var ledger=ChallengeLedger.Read(team.ChallengeState);
            int today=AdventureServiceDay();
            if (!ledger.RecordGathering(run.Day,run.Captain,today))
            {
                expired=true;
                notice="本次入场的角色或账号次数已变化，未重复计数或发奖。";
                return null;
            }
            var items=run.Prize();
            var inventory=GetInventory(row);
            bool fits=items.All(p=>PlaceInBag(row,inventory,p.Key,p.Value,out var slot) && !LockedInBag(row,slot.Slot));
            string? state=fits ? WriteReceivedItems(row,row.StateJson,inventory) : null;
            if (state==null)
            {
                var root=JsonNode.Parse(row.StateJson)!.AsObject();
                if ((root[WeeklyMailQueue] ??= new JsonObject()) is not JsonObject queue) return null;
                queue.Add(run.Entry.ToString("N"),JsonSerializer.SerializeToNode(items));
                state=root.ToJsonString();
                mailed=true;
            }
            var saved=CommitTeamAndCharacter(row,WithLedger(team,ledger),state,row.Level);
            if (saved==null) return null;
            int count=items[10309367];
            string bead=items.Count==3 ? "、宝珠 ×1" : "";
            notice=$"入场日 {ledger.GatheringCount(run.Day)}/3 队，入场周 {ledger.GatheringUsed(run.Day)}/3 次，连续达成 {ledger.GatheringStreakAt(today)} 周。胜者之义、强者之利各 {count} 个{bead}";
            return saved;
        }
    }
}

public sealed partial class GameServer
{
    private async Task<GatheringRun?> SelectGatheringAsync(Stream stream,GameSession s,byte difficulty)
    {
        string reason="请在魔界竞技场入口单人挑战，使用普通难度。";
        if (CurrentPlayer(s) && s.Selected is {} row && s.Phase=="Town" && s.Town==63 && s.Area==0 &&
            s.PartyId==0 && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && s.Gathering==null &&
            !IsAnyRaidChannel(s) && difficulty==0)
        {
            var run=_store.EnterGathering(row,out reason);
            if (run!=null) return run;
        }
        await SendAsync(stream,s,1,16,Packets.Fail(20),"gathering-denied16");
        if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"再战魔界 · "+reason);
        return null;
    }

    private async Task DefeatGatheringAsync(Stream stream,GameSession s,byte[] body)
    {
        if (s.Gathering is not {} run || !CurrentPlayer(s) || !run.Active(s) || s.SettlementPublished ||
            body.Length<4 || QuestObjects.IsObjectReport(body)) return;
        uint id=BitConverter.ToUInt32(body,0);
        if (id>ushort.MaxValue || !TryGetRoomMonsterFor(s,(ushort)id,out uint code,out _,out _) ||
            code is <109008152 or >109008159) return;
        if (!s.KilledByMap.TryGetValue(s.MapId,out var killed)) s.KilledByMap[s.MapId]=killed=new();
        bool fresh=!s.SettlementStarted && killed.Add(id);
        if (fresh) s.Kills++;
        if (!killed.Contains(id)) return;
        if (run.Won(s))
        {
            s.SettlementStarted=true;
            // Commit before announcing victory. C46 and C42 retry only an unsaved result.
            BookGathering(s,run);
        }
        await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)id,0,[]),"gathering-defeat38");
        if (fresh) await DirectModDropsAsync(stream,s,id);
        if (!s.SettlementStarted || s.Op31Sent) return;
        await SendAsync(stream,s,0,31,new byte[1],"gathering-win31");
        s.Op31Sent=true;
    }

    private bool BookGathering(GameSession s,GatheringRun run)
    {
        if (run.Receipt!=null) return true;
        var before=s.Selected;
        var after=_store.FinishGathering(s,run,out var notice,out bool mailed,out bool expired);
        if (after==null && !expired) return false;
        if (after!=null)
        {
            run.Before=before;
            ApplyTicketRow(s,after);
            run.Queued=mailed;
        }
        run.Receipt=notice;
        return true;
    }

    private async Task PublishGatheringAsync(Stream stream,GameSession s,byte[] body)
    {
        if (s.Gathering is not {} run || s.Selected is not {} before || !CurrentPlayer(s) ||
            !s.SettlementStarted || s.SettlementPublished || !run.Won(s)) return;
        if (!BookGathering(s,run))
        {
            await ActivityFeedbackAsync(stream,s,"再战魔界 · 保存未完成，请重新结算。");
            return;
        }
        s.SettlementPublished=true;
        s.FreeCardClaimed=true;
        s.CardRound=null;
        s.AutoCardDue=default;
        string notice=run.Receipt!;
        if (run.Before is {} original)
        {
            if (run.Queued) await FlushAradMailAsync(s);
            else await SendQuestInventoryChangesAsync(stream,s,original,s.Selected!);
            notice+=!run.Queued ? "已放入背包。" :
                s.Selected?.StateJson.Contains(run.Entry.ToString("N"),StringComparison.Ordinal)==true ?
                    "已保留待寄送，回城可重试。" : "已寄到邮箱。";
            await UpdateAdventureProgressAsync(stream,s);
        }
        await ActivityFeedbackAsync(stream,s,"再战魔界 · "+notice);
        if (body.Length==0) return;
        uint elapsed=(uint)Math.Clamp((DateTimeOffset.UtcNow-s.DungeonEnteredAt).TotalMilliseconds,0,int.MaxValue);
        await SendAsync(stream,s,0,34,Packets.PlayResult((ushort)before.Id,elapsed,
            body.Length>10 ? body[10] : (byte)0,[(ushort)before.Id]),"gathering-result34");
        await SendAsync(stream,s,0,35,Packets.ClearReward(0,partyRewards:new Dictionary<int,uint>()),"gathering-no-draw35");
        await SendAsync(stream,s,0,261,new byte[]{1},"gathering-return261");
    }
}
