#nullable enable
using System;
using System.Linq;

namespace FreshRoot;

// CN100 etc/upgrade.etc, [table type] normal. Row 0 is the cost of
// raising +0 to +1. All weights below belong to reinforcement, not amplify.
internal static class KiriUpgrade
{
    internal const long ClearCube=3037;
    internal static readonly int[] Cubes=[10,20,30,40,50,60,70,80,90,100,120,140,160,180,200,220,240,260,280,300,350,400,450,500,550,600,650,700,750,800,850];
    private static readonly int[] Cost=[0,120,160,220,260,320,360,400,460,520,600,680,760,840,920,1000,1100,1180,1260,1340,1440,1540,1640,1720,1820,1920,2020,2120,2200,2300,3000,3150,3300,3450,3600,3750,3900,4050,4200,4350,4500,4725,4950,5175,5400,5625,5850,6075,6300,6525,8525,8840,9155,9470,9785,10100,10415,10730,11045,13545,13905,14265,18405,18855,19305,25805,26435,27065,27695,28325,34825,35455,36085,36715,37345,37975,38605,39235,39865,40495,46995,47835,48675,49515,50355,51195,52035,52875,53715,54555,55395,57075,58755,60435,62115,63795,65475,67155,68835,70515,72195,73875];
    private static readonly int[] HighCost=[73875,73875,73875,73875,73875];
    private static readonly float[] Type=[1.2f,0f,1f,1f,1f,1f,1f,1f,1f,1f,1f,1f,1f];
    private static readonly float[] Quality=[0.5f,1.5f,3f,5f,8f,4f,6f,8f];
    private static readonly float[] HighQuality=[0.5f,1.5f,3f,8f,8f,4f,8f,8f];
    private static readonly float[] LevelWeight=[0.5f,0.5f,0.5f,0.5f,1f,1.1f,1.2f,1.3f,1.4f,1.5f,1.5f,2.5f,4f,6f,8.5f,11.5f,15f,16f,16f];

    internal static int Price(long item,int from,bool discounted)
    {
        int grade=WeaponCraftCN.UpgradeGrade(item);
        int level=EquipmentMetadata.Level(item), rarity=EquipmentMetadata.Rarity(item);
        int part=EquipmentMetadata.WornSlot(item);
        if (grade<0 || level is <1 or >100 || rarity is <0 or >7 ||
            part is <11 or 17 or >23 || (uint)from>=Cubes.Length || PcRoomRental.IsRental(item) || PrivilegeRentals.Contains(item))
            return 0;
        int actor=CharStore.ActorSlotForEquipSlot(part);
        int kind=actor-(actor>24 ? 13 : 12);
        if ((uint)kind>=Type.Length) return 0;
        bool high=level>=96;
        if (!high && (uint)grade>=Cost.Length) return 0;
        int Round(float value) => (int)(value+0.5f);
        int amount=Round((high ? HighCost[level-96] : Cost[grade])*Type[kind]);
        amount=Round(amount*(high ? HighQuality : Quality)[rarity]);
        // The 100CN table ends at +18. Do not charge an extrapolated price.
        if ((uint)from>=LevelWeight.Length) return 0;
        amount=Round(amount*LevelWeight[from]);
        return discounted ? (int)((long)amount*90/100) : amount;
    }
}

public sealed partial class GameServer
{
    // Npc/Kiri.npc (17). The ordinary and storm variants of
    // new_hendon_main.map put her at the same coordinates.
    private bool AtKiri(GameSession s,CharRow row) =>
        !_store.PostgresUp && s.Phase=="Town" && s.Town==39 && s.Area==0 &&
        s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s) &&
        row.Level>=17 && QuestCatalog.EffectiveCompleted(row).Contains(3156u) &&
        Math.Abs((long)s.X-2701)<=180 && Math.Abs((long)s.Y-156)<=100;
}
