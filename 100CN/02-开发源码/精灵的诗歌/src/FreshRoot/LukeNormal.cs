#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// CN100 etc/sequential_dungeon_info.etc gate 42. Never redirect a raid
// or a Luke story quest. The two branches reuse MAPs but have distinct DGNs.
internal static class LukeNormal
{
    internal const uint Gate=42;
    internal static readonly uint[][] Order =
    [
        [5054,5055,5056,5057,5059,5064,5061],
        [100000153,100000154,100000155,5058,5060,5065,5062]
    ];
    private static readonly string[][] Names =
    [
        ["诞生之圣所","湮灭之圣所","蔓延之圣所","光明之祭坛","力量之祭坛","光之圣殿","机械王座·明"],
        ["诞生之圣所","湮灭之圣所","蔓延之圣所","黑暗之祭坛","智慧之祭坛","暗之圣殿","机械王座·暗"]
    ];
    internal static bool Is(uint d) => d is (>=5054 and <=5062) or 5064 or 5065 or (>=100000153 and <=100000155);
    internal static bool OnRoute(GameSession s) =>
        Is(s.DungeonId) && s.SpecialRunKind==0 && s.SirocoChainQuest==0 && s.DungeonDifficulty==2 &&
        s.ActiveDungeonRoute is { Quest:0 } route && route.Dungeon==s.DungeonId;
    internal static bool Won(GameSession s) =>
        OnRoute(s) && s.ActiveDungeonRoute!.Boss==s.MapId && GameServer.StoryRoomCleared(s,s.MapId);

    internal static bool Continuing(GameSession s)
    {
        if (s.Phase!="Dungeon" || !s.SettlementPublished || !s.SettlementStarted ||
            s.PlayerDead || s.Selected is not {} row || !Won(s)) return false;
        var p=At(row,Now);
        return !p.Closed && p.Step>0 && Order[p.Side][p.Step-1]==s.DungeonId;
    }

    // Either side can be used in the same service week. The reference
    // provides both routes but no server seed. Rotate at China 06:00.
    internal static DateTimeOffset Now => DateTimeOffset.UtcNow;
    internal readonly record struct Progress(string Day,string Week,int Side,int Step,int Weekly)
    {
        internal bool Closed => Step==7 || Weekly>=2;
        internal uint Next => Closed ? 0 : Order[Side][Step];
        internal string Hint => Weekly>=2 ? "本周已完成 2 次。" :
            Step==7 ? "今日已完成。" :
            $"{(Side==0?"明":"暗")}路线 {Step}/7，下一站 {Names[Side][Step]}。每图需要 5 个数据芯片和 8 点疲劳。";
        internal byte[] Packet()
        {
            byte[] data=GameServer.BuildDefaultSequential589(Gate);
            data[4]=(byte)Step;
            BitConverter.GetBytes((1u<<Step)-1).CopyTo(data,5);
            BitConverter.GetBytes((uint)(Side+1)).CopyTo(data,9);
            data[13]=(byte)(Closed?0:1);
            BitConverter.GetBytes((ushort)Weekly).CopyTo(data,14);
            data[16]=(byte)(Closed?1:0);
            return data;
        }
    }
    internal static Progress At(CharRow row,DateTimeOffset now)
    {
        string day=CharStore.FatigueDay(now), week=CharStore.DungeonCountsWeek(now);
        var state=JsonNode.Parse(row.StateJson)?["luke_normal"];
        int side=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).Date).DayNumber%2;
        int step=state?["day"]?.GetValue<string>()==day ? state["step"]!.GetValue<int>() : 0;
        int weekly=state?["week"]?.GetValue<string>()==week ? state["weekly"]!.GetValue<int>() : 0;
        return new(day,week,side,Math.Clamp(step,0,7),Math.Clamp(weekly,0,2));
    }
    // Twenty-five entries in [monster index check] with an unconditional
    // 10159142 row in independent_drop.etc. The furnace is not one of them.
    internal static int Roots(uint monster) => monster switch
    {
        59873 or 56063 or 56700 or 59278 or 57155 or 59872 or 56674 => 10,
        56699 or 56698 => 20,
        56673 or 56067 or 56066 => 21,
        59098 or 57156 or 59099 or 56065 or 59096 or 59875 or 56166 or 59171 => 22,
        56068 or 59095 or 59874 => 40,
        66473 or 66467 => 58,
        _ => 0
    };
    // Use the eight relative weights from [clear reward item]. The sum
    // is 9991. Do not create a ninth, empty reward for the difference.
    private static readonly (int Weight,long Box)[] Rewards =
    [
        (4000,10312643),(2500,10312644),(2500,10312645),(500,10312646),
        (1,10312642),(125,10312640),(125,10312647),(240,10312641)
    ];
    internal static long Draw()
    {
        int roll=Random.Shared.Next(Rewards.Sum(x=>x.Weight));
        foreach (var candidate in Rewards)
            if ((roll-=candidate.Weight)<0) return candidate.Box;
        throw new InvalidOperationException();
    }
    internal static bool Box(long id) => id is >=10312640 and <=10312647;
}

public sealed partial class CharStore
{
    // Phase advancement, the one reward roll, bag (or outbox), free card
    // and normal quest progress share CommitStoryClear's single write.
    private static bool PlanLukeNormal(GameSession s,CharRow row,ref JsonObject root)
    {
        if (!LukeNormal.Won(s) || !QuestCatalog.EffectiveCompleted(row).Contains(4872u)) return false;
        var p=LukeNormal.At(row,s.DungeonEnteredAt);
        if (p.Next!=s.DungeonId) return false;
        bool throne=p.Step==6;
        root["luke_normal"]=new JsonObject
        {
            ["day"]=p.Day,["week"]=p.Week,["step"]=p.Step+1,["weekly"]=p.Weekly+(throne?1:0)
        };
        if (!throne) return true;
        long box=LukeNormal.Draw();
        var current=row with { StateJson=root.ToJsonString() };
        var bag=GetInventory(current);
        if (PlaceInBag(current,bag,box,1,out _))
        {
            root=JsonNode.Parse(WithInventory(current.StateJson,bag))!.AsObject();
            return true;
        }
        string key=$"card:luke:{s.DungeonEnteredAt.UtcTicks}";
        var receipts=(root["dungeon_reward_receipts"] ??= new JsonObject()).AsObject();
        var pending=(root[StoryMailQueue] ??= new JsonObject()).AsObject();
        if (receipts.ContainsKey(key) || pending.ContainsKey(key)) return false;
        receipts[key]=true;
        pending[key]=new JsonObject { ["luke_box"]=box };
        return true;
    }
}

public sealed partial class GameServer
{
    private async Task ContinueLukeAsync(Stream stream,GameSession s,string remote,byte[] body)
    {
        if (body[0]==2 && (body.Length!=3 || body[2]!=1)) return;
        uint next=LukeNormal.At(s.Selected!,LukeNormal.Now).Next;
        if (next==0 || !CurrentPlayer(s) || CharStore.GetFatigue(s.Selected!)<GmPanelRates.Cost(8) ||
            QuestCollectionDrops.Held(s.Selected!,10099829)<5)
        {
            await SendAsync(stream,s,1,72,new byte[]{0,22,0,0},"luke-denied72");
            return;
        }
        await SendAsync(stream,s,1,72,new byte[]{1,body[0],0},"luke-next72");
        if (body[0]==2) return;
        await SendAsync(stream,s,0,27,new byte[47],"luke-selector27");
        var request=new byte[21];
        BitConverter.GetBytes(next).CopyTo(request,0);
        request[4]=2;
        await DispatchAsync(stream,s,remote,16,request);
    }

    private async Task SendLukeNormalAsync(Stream stream,GameSession s)
    {
        if (s.Selected is not {} row || row.AccountId!=s.Account || !CurrentPlayer(s)) return;
        var info=LukeNormal.At(row,LukeNormal.Now);
        await SendAsync(stream,s,0,589,info.Packet(),"luke-normal589");
    }

    private async Task<bool> CheckLukeNormalAsync(Stream stream,GameSession s,uint dungeon)
    {
        string? reason=!CurrentPlayer(s) || s.Selected is not {} row || row.AccountId!=s.Account ||
            _store.PostgresUp || s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 ||
            s.Town!=22 || s.Area!=4 || (s.Phase!="Town" && !LukeNormal.Continuing(s)) ||
            _parties.Members(s.PartyId).Count>1
            ? "请从克洛诺斯岛的讨伐战入口单人进入。"
            : row.Level<90 || !QuestCatalog.EffectiveCompleted(row).Contains(4872u)
            ? "到达 90 级并完成「未来之路」后开放。"
            : LukeNormal.At(row,LukeNormal.Now) is var progress && progress.Next!=dungeon ? progress.Hint
            : QuestCollectionDrops.Held(row,10099829)<5 ? "请准备 5 个未锁定的数据芯片。"
            : CharStore.GetFatigue(row)<GmPanelRates.Cost(8) ? $"每图需要 {GmPanelRates.Cost(8)} 点疲劳。" : null;
        if (reason==null && s.Phase=="Dungeon" && !s.FreeCardClaimed)
        {
            await ClaimFreeCardOnExitAsync(stream,s,"luke-next");
            if (!s.FreeCardClaimed) reason="请先领取本图通关奖励。";
        }
        if (reason==null) return true;
        await SendAsync(stream,s,1,16,Packets.Fail(20),"luke-normal-gate16");
        if (CurrentPlayer(s))
        {
            await SendLukeNormalAsync(stream,s);
            await ActivityFeedbackAsync(stream,s,"卢克讨伐战 · "+reason);
        }
        return false;
    }
}
