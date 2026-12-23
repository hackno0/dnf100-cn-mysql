#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// The quest ship (77/0), channel ship (79/0) and WDM 188 (79/1) are
// different areas. 9651 and 100000285 are not courtyard selections.
internal static partial class DarkDimensionCN
{
    internal const uint Trace=9650, First=400000897, Last=400000916;
    internal static bool CourtyardId(uint id) => id is >=First and <=Last;
    internal static bool Selectable(uint id) => id==Trace || CourtyardId(id);

    private static readonly Lazy<Dictionary<uint,Layout[]>> Choices = new(BuildChoices);
    private static Dictionary<uint,Layout[]> BuildChoices() =>
        Dungeons.Where(d=>Selectable(d.Dungeon)).GroupBy(d=>d.Dungeon)
            .ToDictionary(g=>g.Key,g=>g.ToArray());

    internal static Layout? Pick(uint id)
    {
        if (!Choices.Value.TryGetValue(id,out var routes) || routes.Length==0) return null;
        return routes[Random.Shared.Next(routes.Length)];
    }

    internal sealed record Run(int Character,Guid Entry,int Week,int Window,int Floor,
        Layout Source,SirocoQuestChain.Layout Route)
    {
        // 仅供本次通关提示。实际发放记录在账号账本，不能根据本字段发奖。
        internal bool StageMailed { get; set; }
        internal bool VictoryMailed { get; set; }
        internal (GiftCatalog.Reward[] Items,bool Queued)? TraceReceipt { get; set; }

        // Capture the actual group at first load. A preset alone is insufficient.
        private EliteParty? deployed;
        private bool checkedDeployment;
        internal bool Fallen { get; set; }
        internal string? ChallengeNotice { get; set; }

        internal void ObserveGroup(GameSession s,EliteParty? validated)
        {
            if (Floor!=0 || Source.Dungeon!=Trace) return;
            if (!checkedDeployment)
            {
                checkedDeployment=true;
                if (s.MapId==Route.First && s.Selected?.Id==Character) deployed=validated;
            }
            if (!SameDeployment(validated)) deployed=null;
        }

        // A fresh C1810 can re-create the same roster on a map load. Compare
        // the three deployed character slots, not the allocation of the array.
        private bool SameDeployment(EliteParty? group) =>
            deployed is {Group:1,Members.Length:3} && group is {Group:1,Members.Length:3} &&
            deployed.Members.All(m=>m!=null) &&
            deployed.Members.Select(m=>m!.Character).SequenceEqual(group.Members.Select(m=>m?.Character??0));

        internal bool EliteClear(GameSession s) =>
            Entry!=Guid.Empty && Floor==0 && Source.Dungeon==Trace && Won(s) && !s.PlayerDead &&
            s.EliteOwner==Character && SameDeployment(s.LoadedEliteParty);

        // Solo equivalent. APC deaths have no individual report in the current server.
        // Require the same three real escorts, both branches and no player death or coin.
        internal bool FlawlessTrace(GameSession s) =>
            EliteClear(s) && !Fallen && s.PaidRevivalEntry!=s.DungeonEnteredAt &&
            Source.Rooms.All(room=>GameServer.StoryRoomCleared(s,room.Map));

        internal bool Current(GameSession s) =>
            s.Selected?.Id==Character && s.Selected.AccountId==s.Account &&
            s.DarkRun==this && s.DungeonId==Source.Dungeon &&
            s.ActiveDungeonRoute==Route && s.DungeonDifficulty==Source.Difficulty &&
            s.SpecialRunKind==0 && s.PartyId==0 && s.DungeonEnteredAt!=default &&
            s.Phase=="Dungeon" && SirocoQuestChain.CurrentRoom(Route,s)!=null;

        internal bool Won(GameSession s) => Current(s) && s.MapId==Route.Boss &&
            Packets.RoomMonsterCount(s.MapId)>0 && GameServer.StoryRoomCleared(s,s.MapId);

        internal bool CanMove(GameSession s,SirocoQuestChain.Room next)
        {
            if (!Current(s) || s.SettlementStarted || s.PlayerDead ||
                !GameServer.StoryRoomCleared(s,s.MapId)) return false;
            var here=SirocoQuestChain.CurrentRoom(Route,s);
            var from=Source.Rooms.FirstOrDefault(t=>t.Map==s.MapId && t.X==here.X && t.Y==here.Y);
            var to=Source.Rooms.FirstOrDefault(t=>t.Map==next.Id && t.X==next.X && t.Y==next.Y);
            if (from==null || to==null) return false;
            // A=0, B=east, C=north, E=west, I=south. Both ends must be
            // connected. The detached helper maps are not ordinary doors.
            return (to.X-from.X,to.Y-from.Y) switch
            {
                (1,0) => (from.Doors&1)!=0 && (to.Doors&4)!=0,
                (-1,0) => (from.Doors&4)!=0 && (to.Doors&1)!=0,
                (0,-1) => (from.Doors&2)!=0 && (to.Doors&8)!=0,
                (0,1) => (from.Doors&8)!=0 && (to.Doors&2)!=0,
                _=>false
            };
        }
    }

    internal static Run? Bind(Layout source,int character,int week,int window,int floor)
    {
        var start=source.Rooms.SingleOrDefault(t=>t.X==source.StartX && t.Y==source.StartY);
        var boss=source.Rooms.SingleOrDefault(t=>t.X==source.EndX && t.Y==source.EndY);
        if (start==null || boss is not { Boss:true } || source.Variant is <0 or >=255 ||
            !Scenes.Any(s=>s.Id==boss.Map && s.Monsters.Any(m=>m.Boss))) return null;
        var rooms=source.Rooms.Select(t=>new SirocoQuestChain.Room(t.Map,
            checked((byte)t.X),checked((byte)t.Y),false)).ToArray();
        var layout=new SirocoQuestChain.Layout(0,source.Dungeon,start.Map,boss.Map,
            boss.Map,rooms,(byte)source.Variant);
        return new(character,Guid.NewGuid(),week,window,floor,source,layout);
    }

    // The Scar map dummies and Duke seals are scenery. Shubrath's core
    // is itself a scripted boss in 653513, so "fixture" alone is not enough.
    internal static bool Scenery(uint code) => code is 109011592 or 107002239 or 407001303 or 407001320;
}

public static partial class Packets
{
    private static void LoadDarkRooms(Dictionary<uint,ExtendedRoom> rooms)
    {
        var live=DarkDimensionCN.Dungeons.Where(d=>DarkDimensionCN.Selectable(d.Dungeon))
            .SelectMany(d=>d.Rooms).Select(t=>t.Map).ToHashSet();
        int next=402;
        foreach (var scene in DarkDimensionCN.Scenes.Where(r=>live.Contains(r.Id)))
        {
            var actors=new List<long[]>();
            var enemies=new List<int>();
            foreach(var mob in scene.Monsters)
            {
                int id=next++;
                actors.Add([id,mob.Id,135,mob.Boss ? 3 : 0,0,255]);
                if (!DarkDimensionCN.Scenery(mob.Id)) enemies.Add(id);
            }
            // All mazes start at (0,0). C45 obtains the actual room's X/Y
            // from this run's route since several MAPs occupy different cells.
            rooms.Add(scene.Id,new(scene.Id,0,0,actors.ToArray(),enemies.ToArray()));
        }
    }
}
