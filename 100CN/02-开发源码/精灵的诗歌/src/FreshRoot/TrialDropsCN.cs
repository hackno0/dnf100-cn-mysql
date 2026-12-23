#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

// CN100 independent_drop.etc and independent_drop_card.etc. Direct monster rows
// only. All five rate columns and all five quantity columns agree for each row.
// These are drops on death, not a replacement for the separate clear rewards.
internal static class TrialDropsCN
{
    internal static List<(uint Item,int Quantity)> Roll(uint dungeon,uint enemy,Random rng)
    {
        var drops=new List<(uint,int)>();
        void Draw(uint item,int rate,int count=1)
        {
            if (rng.Next(1_000_000)<rate) drops.Add((item,count));
        }

        if (dungeon is 120 or 121)
        {
            if (SoulTournament.PublicEvent(dungeon)?.Pool.Any(m=>m.Code==enemy)!=true) return drops;
            int rate=dungeon==120 ? 250000 : 312500;
            // Two separate rows for 3326 per fighter, each granting two.
            Draw(3326,rate,2);
            Draw(3326,rate,2);
            Draw(3330,425000);
            Draw(3331,125000);
            return drops;
        }

        if (dungeon==11006)
        {
            switch (enemy)
            {
                case 61215: Draw(3624,8000); break;
                case 56126: Draw(3698,2500); break;
                case 56421: Draw(3659,6000); break;
                case 56423: Draw(3699,2000); break;
                case 56004: Draw(3697,8000); break;
                case 56007: Draw(3700,2000); break;
                case 61165: Draw(3701,1000); break;
            }
            if (enemy!=61165) return drops;
        }
        else if (dungeon==11007)
        {
            if (enemy is 59011 or 56016 or 56719 or 56439 or 56445) Draw(3307,1000000);
            if (enemy!=62134) return drops;
            Draw(3307,500000,2);
        }
        else return drops;

        // Gaps 2747165 and 2747180 have no matching row.
        uint first=dungeon==11006 ? 2747157u : 2747172u;
        for (uint i=0;i<8;i++) Draw(first+i,50);
        for (uint i=9;i<13;i++) Draw(first+i,20);
        for (uint i=2747185;i<=2747195;i++) Draw(i,50);
        for (uint i=2747196;i<=2747199;i++) Draw(i,20);
        return drops;
    }
}

public sealed partial class CharStore
{
    internal CharRow? TakeAltarArtifact(CharRow row,DungeonGroundDrop drop,long entered,out int slot)
    {
        slot=-1;
        if (drop.Picked || drop.Count!=1 || drop.Item is <1 or >uint.MaxValue ||
            !PetArtifacts.Items.ContainsKey((uint)drop.Item)) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        string key=$"pickup:{entered}:{drop.Key}";
        if ((root["dungeon_reward_receipts"]??=new JsonObject()) is not JsonObject receipts ||
            receipts.ContainsKey(key)) return null;
        var pets=PetInventory.Read(row);
        slot=FirstFreeSlot(pets.Select(p=>p.Slot).ToHashSet(),160,215);
        if (slot<0) return null;
        pets.Add(new PetItem(slot,(uint)drop.Item,1u));
        receipts[key]=true;
        string state;
        try { state=PetInventory.Write(root.ToJsonString(),pets); }
        catch (InvalidDataException) { return null; }
        return CommitCharacterState(row,state);
    }
}

public sealed partial class GameServer
{
    private static int nextTrialKey=0x13000000;
    private static List<DungeonGroundDrop> TrialLoot(GameSession s,uint enemy)
    {
        var result=new List<DungeonGroundDrop>();
        foreach (var item in TrialDropsCN.Roll(s.DungeonId,enemy,Random.Shared))
        {
            uint key;
            do key=unchecked((uint)Interlocked.Increment(ref nextTrialKey));
            while (key==0 || s.GroundDrops.ContainsKey(key));
            ushort scene=checked((ushort)(2000+s.GroundDrops.Count));
            var drop=new DungeonGroundDrop(key,scene,item.Item,item.Quantity,s.MapId);
            s.GroundDrops.Add(key,drop);
            result.Add(drop);
        }
        return result;
    }

    private async Task<bool> HandleTrialPickupAsync(Stream stream,GameSession s,byte[] body)
    {
        // The last foe can drop an item after the clear flag is set. Only a
        // live owner who is still in that room may collect it before C42.
        if (!CurrentPlayer(s) || s.PlayerDead || s.DungeonEnteredAt==default ||
            !(s.Altar?.InRoom(s)==true || s.SoulTournament is {PublicMatch:true} tournament && tournament.Current(s)) ||
            body.Length<4 || !s.GroundDrops.TryGetValue(BitConverter.ToUInt32(body,0),out var drop) ||
            drop.Map!=s.MapId || drop.Picked)
        {
            await SendAsync(stream,s,1,43,Packets.Fail(22),"trial-pickup-denied43");
            return true;
        }
        // Let the existing common pickup commit materials and cards.
        if (s.Altar==null || !PetArtifacts.Items.ContainsKey((uint)drop.Item)) return false;
        var saved=_store.TakeAltarArtifact(s.Selected!,drop,s.DungeonEnteredAt.UtcTicks,out int slot);
        if (saved==null)
        {
            await SendAsync(stream,s,1,43,Packets.Fail(22),"altar-artifact-full43");
            await ActivityFeedbackAsync(stream,s,"宠物装备未拾取，请检查宠物装备栏空位。");
            return true;
        }
        ApplyTicketRow(s,saved);
        s.GroundDrops[drop.Key]=drop with { Picked=true,Slot=slot };
        await SendPetsAsync(stream,s);
        await SendAsync(stream,s,1,43,new byte[]{1},"altar-artifact43");
        await SendAsync(stream,s,0,39,Packets.GroundPicked(drop,(ushort)saved.Id,slot),"altar-artifact39");
        return true;
    }
}
