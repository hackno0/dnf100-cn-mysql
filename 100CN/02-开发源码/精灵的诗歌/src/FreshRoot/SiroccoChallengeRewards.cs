#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// CN100: map/kcontents2/siroco_challenge, list/monster.lst, STK 10319568..73.
// The online group probabilities were not published. Only the group mix and
// the chance of a drop use local estimates. Do not override the STK weights.
internal static class SiroccoChallengeRewards
{
    internal enum Tier { Ordinary, Named, Boss, Final }
    internal static Tier Group(uint map,uint monster,byte kind) => (map,monster,kind) switch
    {
        (100001931,109012183,3) => Tier.Final,
        (_,_,3) => Tier.Boss,
        (100001906,109012284,0) or (100001908,109012286,0) or (100001912,109012248,0)
            or (100001916,109012223,0) or (100001920,109012188,0) or (100001921,109012198,0) => Tier.Named,
        _ => Tier.Ordinary
    };

    internal static (long Item,long Count) Ground(Tier tier)
    {
        const long petal=10316032,stone=10312874,crystal=10312873;
        int ticket=Random.Shared.Next(10000);
        if(tier==Tier.Ordinary)
            return ticket switch
            {
                <300 => (stone,1), <340 => (crystal,1), <380 => (petal,1), _ => (0,0)
            };
        int myth=tier switch {Tier.Named=>5, Tier.Boss=>10, _=>50};
        int gear=tier switch {Tier.Named=>120, Tier.Boss=>200, _=>900};
        if(ticket<gear)return (DungeonRewards.RollWisdomEquipment(ticket<myth),1);
        if(tier==Tier.Named)
            return ticket<2320 ? (petal,Random.Shared.Next(1,3)) : (stone,1);
        if(tier==Tier.Boss)
            return ticket switch
            {
                <2700 => (petal,Random.Shared.Next(1,3)), <4200 => (crystal,1),
                _ => (stone,Random.Shared.Next(1,3))
            };
        return ticket switch
        {
            <1000 => (10319589,1), // 无形法则光环礼盒
            <1500 => (10319562+Random.Shared.Next(6),1),
            <2500 => (10319594+Random.Shared.Next(3),1),
            <4000 => (petal,Random.Shared.Next(1,3)),
            <5500 => (crystal,10),
            _ => (stone,Random.Shared.Next(2)==0 ? 10 : 12)
        };
    }

    private static readonly uint[] Seeds=[21,22,23,24,25,30];
    private static readonly uint[] Products=[100323023,100390605,100301424,100313137,100345549,100353691];
    internal static uint[][] Card(bool privilege)
    {
        // 10319569..72 add a second row to 21 seeds. 10319571 grants
        // finished products. Only the last monster drops the six drawings.
        int ticket=Random.Shared.Next(10000);
        uint count=ticket<1000 ? 21u : Seeds[Random.Shared.Next(Seeds.Length)];
        if(privilege)count+=Random.Shared.Next(10000)<6500 ? 2u : 3u;
        uint extra=ticket switch
        {
            <300 => 490019787,
            <500 => 10319561,
            <600 => Products[Random.Shared.Next(Products.Length)],
            <1000 => Random.Shared.Next(100000) switch
            {
                <5882 => 10319585, <17647 => 10319586, <41176 => 10319587, _ => 10319588
            },
            _ => 0
        };
        return extra==0 ? [[10319559,count]] : [[10319559,count],[extra,1]];
    }
}

public sealed partial class CharStore
{
    private const string ConquestDraws="sirocochallenge_ground";
    private sealed record ConquestDraw(long Item,long Count,long FirstEntry);
    private static string DropReceipt(ConquestDraw draw,uint key) => $"pickup:{draw.FirstEntry}:{key}";
    // Each entrance pays once. Keep the actual result, including a miss,
    // across re-entry. A successful C43 already records its receipt atomically.
    internal CharRow? ReserveConquestGround(GameSession s,ushort actor,DateTimeOffset now,out DungeonGroundDrop? result)
    {
        result=null;
        if(PostgresUp || s.Selected is not {} row || s.Account!=row.AccountId || s.Phase!="Dungeon" ||
            s.SettlementStarted || s.SettlementPublished || s.PlayerDead || s.DungeonEnteredAt==default ||
            s.SiroccoChallenge is not {} run || run.CharId!=row.Id || run.CurrentDungeon!=s.DungeonId ||
            run.Expired(now) || s.MapId is <100001902 or >100001931 ||
            SiroccoChallengeDungeons.Find(s.DungeonId)?.Rooms.Any(r=>r.Id==s.MapId)!=true ||
            actor is <402 or >417)return null;
        var monster=Packets.BaseRoomMonsters(s.MapId).FirstOrDefault(m=>m.Item1==actor);
        if(monster.Item2==0 || monster.Item5==1 || monster.Item4 is not (0 or 3))return null;
        var json=NormalizeSiroccoChallengeState(row.StateJson,now,out var state);
        if(!state.Open || state.Cleared.Length>=9 ||
            SiroccoChallengeDungeons.ChallengeOrder[state.Cleared.Length]!=s.DungeonId)return null;
        var root=JsonNode.Parse(json)!.AsObject();
        if(root[ConquestDraws] is not null and not JsonObject)return null;
        var draws=(root[ConquestDraws]??=new JsonObject()).AsObject();
        uint key=916000u+16u*(s.MapId-100001902u)+(uint)(actor-402);
        string id=key.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var next=row;
        ConquestDraw? draw;
        if(draws[id]!=null)
        {
            try {draw=draws[id]!.Deserialize<ConquestDraw>();}
            catch(JsonException){return null;}
            if(draw is null || draw.FirstEntry<=0)return null;
        }
        else
        {
            var tier=SiroccoChallengeRewards.Group(s.MapId,monster.Item2,monster.Item4);
            var reward=SiroccoChallengeRewards.Ground(tier);
            draw=new(reward.Item,reward.Count,s.DungeonEnteredAt.UtcTicks);
            draws[id]=JsonSerializer.SerializeToNode(draw);
            next=CommitCharacterState(row,root.ToJsonString());
            if(next==null)return null;
        }
        if(draw.Item>0 && draw.Count>0 &&
            root["dungeon_reward_receipts"]?[DropReceipt(draw,key)]==null)
        {
            result=new(key,checked((ushort)(1000+s.GroundDrops.Count)),draw.Item,draw.Count,s.MapId);
        }
        return next;
    }

    internal static string? ConquestPickupReceipt(GameSession s,DungeonGroundDrop drop,DateTimeOffset now)
    {
        if(s.Selected is not {} row || s.Account!=row.AccountId || s.MapId!=drop.Map ||
            s.SiroccoChallenge is not {} run || run.CharId!=row.Id || run.CurrentDungeon!=s.DungeonId ||
            run.Expired(now) || s.PlayerDead || s.MapId is <100001902 or >100001931 ||
            drop.Key<916000u || (drop.Key-916000u)/16u!=s.MapId-100001902u)return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(root["sirocochallenge_day"]?.GetValue<string>()!=DungeonCountsDay(now))return null;
        string id=drop.Key.ToString(System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            if(root[ConquestDraws]?[id]?.Deserialize<ConquestDraw>() is not {} draw ||
                draw.FirstEntry<=0 || draw.Count!=drop.Count || draw.Item!=drop.Item)return null;
            return DropReceipt(draw,drop.Key);
        }
        catch(JsonException){return null;}
    }
}
