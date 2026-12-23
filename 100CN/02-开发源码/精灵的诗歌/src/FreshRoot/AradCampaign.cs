#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal sealed record AradWave(int FirstMap,int LastMap,int Kind,int[] Enemies);
internal sealed record AradEnemy(int Id,int Hp,int Attack,int Defence,int HpRatio,int AttackRatio,int Cooldown,int Critical,int Far);
internal sealed record AradArea(int World,int PreviousWorld,int Region,int PreviousRegion,int Mode,int Start,
    decimal Weight,int[] Powers,AradWave[] Waves);
internal sealed record AradRaid(int Area,int Id,int Floor,int Power,int ExcessPower,int Map,int Monster,int Scene,
    int Position,int Group,int Duration,int PartySize,int Attributes,int RewardGroup,int WeeklyLimit,
    int Reward,int Quantity,int Ruby,int Rubies,int Box,int[] Required,int[] Thresholds);
internal sealed record AradStage(int Id,int World,int Region,int Mode,int Floor,int Power)
{
    internal AradArea? Area { get; init; }
    internal AradRaid? Raid { get; init; }
    internal int PartySize => Raid?.PartySize ?? 4;
    internal int AttributeCount => Raid?.Attributes ?? 3;
    internal int Conquer => Raid?.Area ?? 0;
    internal int Duration => Raid?.Duration ?? 0;
    internal int RewardGroup => Raid?.RewardGroup ?? 0;
    internal int WeeklyLimit => Raid?.WeeklyLimit ?? 0;
    internal int[] Required => Raid?.Required ?? Array.Empty<int>();
    internal AradWave[] Waves => Area?.Waves ?? Array.Empty<AradWave>();
}

internal sealed class AradCampaignState
{
    public int Day { get; set; } = -1;
    public int Week { get; set; } = -1;
    public Dictionary<int,int> Best { get; set; } = new();
    public Dictionary<int,int[]> DailyAttributes { get; set; } = new();
    public int LimitClears { get; set; }
    public int LimitDungeon { get; set; }
    public int LimitRegion { get; set; }
    public int SessionCoins { get; set; }
    public int LastCleared { get; set; }
    public int ConquerArea { get; set; }
    public HashSet<int> Cleared { get; set; } = new();
    // Permanent one-time challenge evidence, never used for access or loot.
    public HashSet<int> SettledConquests { get; set; } = new();
    public Dictionary<int,int> Claims { get; set; } = new();
    public Dictionary<int,int> Formation { get; set; } = new();
    public Dictionary<int,int> RestCount { get; set; } = new();
    public Dictionary<int,long> RestUntil { get; set; } = new();
    public List<AradRun> Runs { get; set; } = new();
}

internal sealed class AradRun
{
    public int Dungeon { get; set; }
    public int Day { get; set; }
    public int Week { get; set; }
    public int Power { get; set; }
    public int Matches { get; set; }
    public int MatchedMembers { get; set; }
    public int Score { get; set; }
    public int Rank { get; set; }
    public int Monster { get; set; }
    public AradSeat[] Seats { get; set; } = [];
    public int[] Attributes { get; set; } = [];
    public Dictionary<string,int> Buffs { get; set; } = new();
    public long StartedAt { get; set; }
    public long LastAt { get; set; }
    public long EndsAt { get; set; }
    public long OnlineSeconds { get; set; }
    public bool Ready { get; set; }
}

internal sealed record AradSettlement(int Dungeon,bool Won,AradSeat[] Seats,int Coins,
    int Rank,int Score,Dictionary<int,int> Items)
{
    internal bool Hidden { get; init; }
    internal bool NewRecord { get; init; }
    internal int Seconds { get; init; }
    internal int AttributeCoins { get; init; }
    internal int SessionCoins { get; init; }
}

internal static partial class AradCampaign
{
    internal const int Soryun = 50007, SoryunReward = 10319246;
    internal static bool CanShowSoryun(AradRaid raid) =>
        raid is { Area:1, Scene:1, Id:>=30001 and <=30006 };
    internal static bool HasSoryun(AradRaid raid,AradRun? run) =>
        CanShowSoryun(raid) && run is { Monster:Soryun } && run.Dungeon==raid.Id &&
        run.Power>=raid.Power && run.Seats.Length==raid.PartySize &&
        run.Seats.All(s=>!s.Empty) && run.Seats.Select(MemberKey).Distinct().Count()==raid.PartySize;

    internal static readonly AradStage[] Stages = AradCampaignData.Areas.SelectMany(area =>
        area.Powers.Select((power,index) =>
            new AradStage(area.Start+index,area.World,area.Region,area.Mode,index+1,power) { Area=area }))
        .Concat(AradCampaignData.Raids.Select(r=>new AradStage(r.Id,0,0,3,r.Floor,r.Power){Raid=r}))
        .OrderBy(d=>d.Id).ToArray();

    private static readonly Dictionary<int,AradStage> ById = Stages.ToDictionary(d=>d.Id);
    private static readonly Dictionary<(int,int,int),int> ByRegion = Stages.Where(d=>d.Area!=null)
        .ToDictionary(d=>(d.Region,d.Mode,d.Floor),d=>d.Id);
    internal static AradStage? Resolve(int id) => ById.GetValueOrDefault(id);
    internal static AradEnemy? Enemy(int id) => AradCampaignData.Enemies.GetValueOrDefault(id);
    internal static int Dungeon(int region,int mode,int floor) => ByRegion.GetValueOrDefault((region,mode,floor));
    internal static int Best(AradCampaignState state,int region,bool hard) =>
        state.Best.GetValueOrDefault(region + (hard ? 10000 : 0));

    // A single daily area supplies all four difficulties in the selector.
    // Keep the assignment in the account copy across reconnects.
    internal static int LimitedRegion(AradCampaignState state)
    {
        if (Dungeon(state.LimitRegion,2,1)==0)
        {
            var choices=AradCampaignData.Areas.Where(a=>a.Mode==2).ToArray();
            state.LimitRegion=choices[Random.Shared.Next(choices.Length)].Region;
        }
        return state.LimitRegion;
    }

    // A character and a mercenary can have the same numeric id. The server
    // owns the identity, the third (region) field is only a display hint.
    private static int MemberKey(AradSeat seat) => seat.Empty ? 0 :
        seat.Character is not (0 or uint.MaxValue) ? (int)seat.Character : -(int)seat.Mercenary;

    internal static long RestUntil(AradCampaignState state,AradSeat seat) =>
        state.RestUntil.GetValueOrDefault(MemberKey(seat));

    internal static bool Busy(AradCampaignState state,AradSeat seat)
    {
        int key = MemberKey(seat);
        return key != 0 && state.Runs.Any(r=>!r.Ready && r.Seats.Any(member=>MemberKey(member)==key));
    }

    // A, B and C use the original [attribute data] indices. Stages of the
    // same region keep the same assignment throughout one China service day.
    internal static int[] Attributes(AradCampaignState state,int dungeon)
    {
        var d = Resolve(dungeon);
        if (d == null) return [];
        int key = d.Raid == null ? d.Region : d.Id;
        if (!state.DailyAttributes.TryGetValue(key,out var traits))
        {
            var list = new List<int> { Random.Shared.Next(1,15), Random.Shared.Next(15,20), Random.Shared.Next(20,24) };
            while (list.Count < d.AttributeCount)
            {
                int next = Random.Shared.Next(1,24);
                if (!list.Contains(next)) list.Add(next);
            }
            state.DailyAttributes[key] = traits = list.ToArray();
        }
        return traits.ToArray();
    }

    // arad_adv_guide_58..61, synergyinfo.cos. One positioning bonus and
    // only the first matching B or C synergy are active for the whole team.
    private static Dictionary<string,int> Synergy(IReadOnlyList<AradUnit> party)
    {
        var buffs = new Dictionary<string,int>();
        switch (string.Concat(party.Select(p=>p.AttackType).Order()))
        {
            case "0000": buffs["critical"]=2; break;
            case "1111": buffs["attack speed"]=2; break;
            case "2222": buffs["hp"]=2; break;
            case "0002": buffs["critical"]=1; buffs["hp"]=1; break;
            case "0012": buffs["critical"]=1; buffs["attack speed"]=1; break;
            case "0112": buffs["attack speed"]=1; buffs["evade"]=1; break;
            case "1112": buffs["attack speed"]=1; buffs["hp"]=1; break;
        }
        for (int attribute=15;attribute<=23;attribute++)
            if (party.Count(p=>p.Attributes.Contains(attribute))>=3) { buffs["power"]=3; break; }
        return buffs;
    }

    private static bool Accessible(AradCampaignState state,AradStage d)
    {
        if (state.Runs.Any(r=>r.Dungeon==d.Id)) return false;
        if (d.Raid is { } raid)
        {
            if ((state.ConquerArea!=0 && state.ConquerArea!=raid.Area) ||
                !raid.Required.All(state.Cleared.Contains)) return false;
            int used = state.Claims.GetValueOrDefault(raid.RewardGroup);
            foreach (var active in state.Runs)
            {
                if (Resolve(active.Dungeon)?.Raid is not { } other) continue;
                if (active.Week==state.Week && other.RewardGroup==raid.RewardGroup) used++;
                if (!active.Ready && (other.Area!=raid.Area || other.Group!=raid.Group || raid.Group==2)) return false;
            }
            return used<raid.WeeklyLimit && state.Runs.Count(r=>!r.Ready && Resolve(r.Dungeon)?.Raid!=null)<2;
        }

        if (state.Runs.Any(r=>Resolve(r.Dungeon)?.Raid==null)) return false;
        if (d.Mode==2) return state.LimitClears<AradCampaignData.DailyLimit && d.Region==LimitedRegion(state);
        var area = d.Area!;
        // Each difficulty has an independent record. Replays do not lower it.
        if (area.PreviousRegion>0 && Best(state,area.PreviousRegion,d.Mode==1)<50) return false;
        return d.Floor<=Best(state,d.Region,d.Mode==1)+1;
    }

    internal static int Monster(AradCampaignState state,int dungeon)
    {
        if (Resolve(dungeon)?.Raid is not { } raid) return 0;
        if (raid.Scene==2) return raid.Monster;
        int[][] pool = AradCampaignData.Formations[raid.Area];
        if (!state.Formation.TryGetValue(raid.Area,out int index) || index<0 || index>=pool.Length)
            state.Formation[raid.Area] = index = Random.Shared.Next(pool.Length);
        return pool[index][raid.Position];
    }

    internal static AradRun? Start(AradCampaignState state,AradRosterState roster,AradBattleStart request,
        DateTimeOffset now)
    {
        var stage=Resolve(request.Dungeon);
        if (stage?.Area==null || stage.Region!=request.Region || stage.Mode!=request.Mode) return null;
        if (stage.Mode==2)
        {
            if (stage.Floor!=request.LimitIndex+1) return null;
        }
        else
        {
            int expected;
            switch(request.Option)
            {
                case 0: expected=1; break;
                case 1:
                    int cleared=Best(state,stage.Region,stage.Mode==1);
                    expected=Math.Min(cleared+1,stage.Area.Powers.Length);
                    break;
                case 2:
                    var last=Resolve(state.LastCleared);
                    if (last==null || last.Region!=stage.Region || last.Mode!=stage.Mode) return null;
                    expected=last.Floor%stage.Area.Powers.Length+1;
                    break;
                default: return null;
            }
            if (expected!=stage.Floor) return null;
        }
        var run=Start(state,roster,stage.Id,request.Seats,now);
        if (run==null) return null;
        if (request.Option!=2 || stage.Mode==2) state.SessionCoins=0;
        state.LastCleared=0;
        return run;
    }

    internal static AradRun? Start(AradCampaignState state,AradRosterState roster,int dungeon,
        AradSeat[] seats,DateTimeOffset now)
    {
        var d = Resolve(dungeon);
        if (d==null || seats.Length==0 || seats.Length>d.PartySize || !Accessible(state,d)) return null;
        long at = now.ToUnixTimeSeconds();
        var party = new List<AradUnit>();
        var distinct = new HashSet<int>();
        foreach (var seat in seats)
        {
            if (seat.Empty) continue;
            var unit = AradRoster.Resolve(roster,seat);
            if (unit==null || !distinct.Add(MemberKey(seat)) || Busy(state,seat) ||
                (d.Raid!=null && RestUntil(state,seat)>at)) return null;
            party.Add(unit);
        }
        if (party.Count==0 || (d.Raid!=null && party.Count!=d.PartySize)) return null;
        long power = party.Sum(p=>(long)p.Power);
        // Normal adventure shows a recommendation. Suppression gates entry.
        if (power>int.MaxValue || (d.Raid!=null && power<d.Power)) return null;
        int[] traits = Attributes(state,d.Id);
        var run = new AradRun
        {
            Dungeon=d.Id, Day=state.Day, Week=state.Week, StartedAt=at, LastAt=at,
            EndsAt=d.Raid==null ? 0 : at+d.Duration,
            Seats=seats.ToArray(), Attributes=traits, Power=(int)power,
            Matches=traits.Count(t=>party.Any(p=>p.Attributes.Contains(t))),
            MatchedMembers=party.Count(p=>p.Attributes.Any(t=>traits.Contains(t))),
            Monster=Monster(state,dungeon)
        };
        if (d.Raid is { } raid)
        {
            state.ConquerArea=raid.Area;
            // Single-player rule. Keep 30005 ordinary and preserve the actual final boss.
            // Bind once, only after all four prerequisites and dispatch checks passed.
            if (CanShowSoryun(raid) && raid.Id==30006) run.Monster=Soryun;
            Grade(run,raid);
        }
        else run.Buffs=Synergy(party);
        state.Runs.Add(run);
        return run;
    }
}
