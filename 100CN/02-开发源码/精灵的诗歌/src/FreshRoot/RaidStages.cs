using System;
using System.Linq;
using System.Security.Cryptography;
namespace FreshRoot;

// CN100 siroco.etc and ozma.etc, phase triggers. The live branch is inferred
// from the opened dungeons. An alternate branch never satisfies its partner.
public sealed partial class SiroccoRun
{
    internal uint FirstExit { get; private set; }
    internal uint LastExit { get; private set; }

    private bool All(params uint[] ids) => ids.All(Cleared.Contains);
    internal bool HasFirstPhase(uint final) => FirstExit!=0 && Cleared.Contains(FirstExit) && (final switch
    {
        >=100000269 and <=100000271 => FirstExit is 100000245 or 100000246 && All(100000245,100000246),
        >=100000367 and <=100000369 => FirstExit is 100000357 or 100000358 or 100000374 && All(100000357,100000358,100000374),
        100000411 => FirstExit is 100000401 or 100000402,
        100000471 => FirstExit is 100000461 or 100000462,
        _ => false
    });

    internal bool CompletedAt(uint dungeon) => Finished && !Failed && Phase==2 && LastExit==dungeon &&
        HasFirstPhase(dungeon) && Cleared.Contains(dungeon);

    private bool FirstCleared(uint id) => id switch
    {
        100000245 or 100000246 => All(100000245,100000246),
        100000357 or 100000358 or 100000374 => All(100000357,100000358,100000374),
        100000401 => All(100000387,100000394,100000397),
        100000402 => All(100000387,100000394,100000398),
        100000461 => All(100000447,100000454,100000457),
        100000462 => All(100000447,100000454,100000458),
        _ => false
    };

    private bool FloorOpen(uint id)
    {
        if (SiroccoDungeons.IsPhase1(id))
        {
            if (FirstExit!=0 || Phase!=1 || InBreak) return false;
            if (id is >=100000387 and <=100000402 or >=100000447 and <=100000462)
            {
                uint start=id<100000447 ? 100000387u : 100000447u;
                bool left=Cleared.Contains(start+8) || Cleared.Contains(start+10);
                bool right=Cleared.Contains(start+9) || Cleared.Contains(start+11);
                return (id-start) switch
                {
                    0 => true,
                    >=4 and <=7 => Cleared.Contains(start),
                    8 or 10 => !right && Cleared.Contains(start+7),
                    9 or 11 => !left && Cleared.Contains(start+7),
                    12 or 14 => Cleared.Contains(start+10),
                    13 or 15 => Cleared.Contains(start+11),
                    _ => false
                };
            }
            bool hard=id>=100000343;
            uint gate=hard ? 100000343u : 100000231u;
            if (id<gate+4) return true;
            if (!All(gate,gate+1,gate+2,gate+3)) return false;
            if (id<gate+8) return true;
            if (!Cleared.Contains(gate+7)) return false;
            if (id<gate+12) return true;
            return hard ? All(100000353,100000354) : All(100000239,100000240);
        }
        if (FirstExit==0 || !SiroccoDungeons.IsPhase2(id)) return false;
        if (id is >=100000403 and <=100000416 or >=100000463 and <=100000476)
        {
            uint start=id<100000463 ? 100000403u : 100000463u;
            return (id-start) switch
            {
                0 => true,
                4 or 6 => Cleared.Contains(start),
                11 or 12 => Cleared.Contains(start+6),
                13 => Cleared.Contains(start+11),
                8 => Cleared.Contains(start+13), // Luoxi releases the true coffin.
                _ => false
            };
        }
        uint baseId=id<100000359 ? 100000261u : 100000359u;
        if (id<baseId+4) return true;
        if (!All(baseId,baseId+1,baseId+2,baseId+3)) return false;
        return id<baseId+8 || All(baseId+6,baseId+7);
    }
}

public sealed partial class OzmaRun
{
    internal uint FirstExit { get; private set; }
    internal uint LastExit { get; private set; }
    internal bool CompletedAt(uint dungeon) => Finished && !Failed && Phase==2 && LastExit==dungeon &&
        Cleared.Contains(dungeon) && FirstExit!=0 && Cleared.Contains(FirstExit) && (dungeon switch
        {
            100000612 => FirstExit==100000601 && Phase1Main.All(Cleared.Contains),
            400001555 => FirstExit==400001552 && (Cleared.Contains(400001551)||Cleared.Contains(400001553)),
            400001560 => FirstExit==400001557 && (Cleared.Contains(400001556)||Cleared.Contains(400001558)),
            _ => false
        });

    private bool StageOpen(uint id,DateTimeOffset now)
    {
        if (IsPhase2(id))
        {
            // The four shared IDs are hidden in both single-player phase 2 tables.
            return FirstExit switch
            {
                100000601 => Phase2Dungeons.Contains(id),
                400001552 => id==400001555,
                400001557 => id==400001560,
                _ => false
            };
        }
        if (FirstExit!=0 || InBreak || Phase!=1) return false;
        // A single-mode clear of Khazan has its own ID, even when the
        // shared 100000601 node is marked clear by a native script.
        if (id==100000601 && Admission?.Paid==490021190) return false;
        if (id is 400001551 or 400001553) return !Cleared.Contains(400001551) && !Cleared.Contains(400001553);
        if (id is 400001556 or 400001558) return !Cleared.Contains(400001556) && !Cleared.Contains(400001558);
        if (id==400001552) return Cleared.Contains(400001551)||Cleared.Contains(400001553);
        if (id==400001557) return Cleared.Contains(400001556)||Cleared.Contains(400001558);
        if (id is 400001554 or 400001559)
            return (now-PhaseStartedAt).TotalSeconds>=ElinosDelaySeconds;
        return true;
    }
}

internal static class RaidStageLoot
{
    // FIX-0013. Each first-stage booster contains two independent one-draw
    // material groups. A one-row group always picks its only positive entry.
    internal static (uint Item,uint Count)[] First(uint exit)
    {
        static uint Draw(int percentage,uint low,uint high) =>
            RandomNumberGenerator.GetInt32(100)<percentage ? high : low;
        return exit switch
        {
            100000245 or 100000246 or 100000357 or 100000358 or 100000374 =>
                [(10316031, Draw(20,1,2)),(10316032,2)],
            100000401 or 100000402 or 100000461 or 100000462 =>
                [(10316031,1),(10316032,Draw(20,1,2))],
            100000601 => [(490021192,Draw(20,2,3)),(490021193,3)],
            400001552 => [(490021192,Draw(12,1,2)),(490021193,2)],
            400001557 => [(490021192,2),(490021193,Draw(16,2,3))],
            _ => Array.Empty<(uint,uint)>()
        };
    }
}
