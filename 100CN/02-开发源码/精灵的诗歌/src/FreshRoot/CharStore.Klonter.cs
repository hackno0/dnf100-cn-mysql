#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
namespace FreshRoot;

public sealed partial class CharStore
{
    // NPC 26, shop 35, all 16 job tabs. crystal_contradictory.stk
    // declares 1000 clear cube fragments and no gold component.
    internal NpcBuyResult? BuyKlonterCrystal(CharRow row, uint quantity)
    {
        const uint crystal = 3242;
        if (PostgresUp || quantity is 0 or > ushort.MaxValue || quantity > StackCapacity(crystal)) return null;
        var payment = new List<(uint,int,long,long)>();
        if (!PlanLandMaterial(row,3037,1000L*quantity,payment)) return null;
        var root = PrepareBagRemoval(row,payment,out var bag);
        if (root == null || !PlaceInBag(row,bag,crystal,quantity,out var gain,gear:false) ||
            LockedInBag(row,gain.Slot)) return null;
        var state = WriteReceivedItems(row,root.ToJsonString(),bag);
        return state != null && CommitCharacterState(row,state) is {} saved
            ? new(saved,gain.Slot,crystal,gain.Count) : null;
    }
}

public sealed partial class GameServer
{
    // new_Alfhlyra.twn area 1, Alfhlyra_R.map, klonter.npc.
    private bool AtKlonter(GameSession s, CharRow row) =>
        !_store.PostgresUp && s.Phase=="Town" && s.Town==41 && s.Area==1 &&
        s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s) &&
        row.Level>=30 && QuestCatalog.EffectiveCompleted(row).Contains(3223u) &&
        Math.Abs((long)s.X-789)<=180 && Math.Abs((long)s.Y-105)<=100;
}
