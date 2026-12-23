#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    internal sealed record KnightTrip(int Character,long Run,uint Dungeon,uint Map,
        ushort Actor=0,ushort Anchor=0,byte Level=0,bool Present=false,bool Gone=false)
    {
        internal bool Current(GameSession s) => s.Selected?.Id==Character && s.DungeonId==Dungeon &&
            s.DungeonEnteredAt.UtcTicks==Run;
    }

    // A random encounter is documented, but no original server rate is in
    // the client. Select one room from the actual route once per run. Skipped
    // rooms and rooms without an eligible native placement never get rerolled.
    // Keep this selection provisional, separate from the official 30/10 rules.
    private static KnightTrip? ChooseKnightRoom(GameSession s,CharRow row)
    {
        var maps=s.ActiveDungeonRoute is {} route && route.Dungeon==s.DungeonId
            ? route.Rooms.Select(room=>room.Id).Distinct().ToArray()
            : Packets.DungeonRooms(s.DungeonId).Distinct().ToArray();
        if (maps.Length==0) return null;
        uint chosen=maps[RandomNumberGenerator.GetInt32(maps.Length)];
        return new(row.Id,s.DungeonEnteredAt.UtcTicks,s.DungeonId,chosen);
    }

    private Task<byte[]> FestivalMapAsync(GameSession s,uint map,HashSet<uint>? dead,byte wisdom=0) =>
        AssembleKnightVisitorAsync(s,map,dead,()=>StartMapFor(s,map,dead,wisdom),wisdom);

    private async Task<byte[]> AssembleKnightVisitorAsync(GameSession s,uint map,HashSet<uint>? dead,
        Func<byte[]> Ordinary,byte wisdom=0)
    {
        if (RubyFloor03.Managed(s.DungeonId)) return Ordinary();
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not { Level:>=50 } row ||
            s.DungeonEnteredAt==default || s.MapId!=map || s.SettlementPublished || s.SettlementStarted ||
            s.SpecialRunKind!=0 || s.GrowthRun!=null || s.AccelerationRun!=null || s.MiangRun!=null ||
            s.ForestRun!=null || s.SoulTournament!=null || s.SanctuaryRun!=null || s.DarkRun!=null ||
            !KnightActivityMap(s,row) ||
            !VisibleTogether(2365) || KnightPeriod03(DateTimeOffset.UtcNow)==null) return Ordinary();

        if (s.KnightTrip==null || !s.KnightTrip.Current(s)) s.KnightTrip=ChooseKnightRoom(s,row);
        if (s.KnightTrip is not { Gone:false } pick || pick.Map!=map) return Ordinary();
        s.KnightTrip=pick=pick with {Present=false};
        var monsters=Packets.BaseRoomMonsters(map);
        if (monsters.Length is 0 or >=254 || monsters.Any(m=>m.Item2==KnightMonster03 || m.Item4==3))
            return Ordinary();
        if (dead==null) s.KilledByMap.TryGetValue(map,out dead);
        if (pick.Actor==0)
        {
            var eligible=monsters.Where(m=>m.Item1>0 && m.Item2 is not (0 or 56718) &&
                m.Item4==0 && m.Item5==0 && !Packets.IsExtendedFriend(map,m.Item1) &&
                dead?.Contains(m.Item1)!=true).ToArray();
            if (eligible.Length==0) return Ordinary();
            var source=eligible[RandomNumberGenerator.GetInt32(eligible.Length)];
            int next=monsters.Max(m=>(int)m.Item1)+1;
            if (next>=ushort.MaxValue || dead?.Contains((uint)next)==true) return Ordinary();
            s.KnightTrip=pick=pick with {Actor=(ushort)next,Anchor=source.Item1,
                Level=(byte)Math.Clamp((int)source.Item3,30,50)};
        }
        if (monsters.Any(m=>m.Item1==pick.Actor) || !monsters.Any(m=>m.Item1==pick.Anchor) ||
            !await RegisterKnight03Async(s,map,pick.Actor) || !pick.Current(s) || s.MapId!=map)
            return Ordinary();

        // Keep every original actor and its ordinal. Only the extra actor
        // shares a normal MONSTER placement, never the APC vector or a boss.
        var packet=Packets.StartMap(map,523124044u,dead,wisdom,visitor:
            (pick.Actor,KnightMonster03,pick.Level,pick.Anchor));
        s.KnightTrip=pick with {Present=true};
        return packet;
    }

    private async Task<bool> KnightDeathAsync(Stream stream,GameSession s,uint actor)
    {
        if (s.KnightTrip is not { Present:true } pick || pick.Actor!=actor ||
            pick.Map!=s.MapId || !pick.Current(s) || !CurrentPlayer(s)) return false;
        // The visitor is never part of the required kill count, story triggers,
        // combat EXP, normal rolls or progress from the underlying map.
        DungeonGroundDrop[] drops=[];
        bool defeated=!pick.Gone && !s.SettlementStarted && !s.SettlementPublished;
        if (defeated)
            drops=await DefeatKnight03Async(s,pick.Actor);
        if (!pick.Current(s) || s.MapId!=pick.Map) return true;
        s.KnightTrip=pick with {Gone=true};
        await SendAsync(stream,s,0,38,EnemyGround(s,defeated,pick.Actor,0,drops),"joust-knight38");
        return true;
    }
}
