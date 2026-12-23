#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 490017334..337.stk each specify [stack in account common item inventory].
    // Old saves can have these on their material, quick or consumable tab.
    private static bool MoveLegacyFragments(CharRow row,ref AdventureAccount account,out string state)
    {
        state=row.StateJson;
        var lines=new List<(uint Reason,int Slot,long TemplateId,long Count)>();
        var wallet=account.Materials;
        foreach(var p in GetInventory(row))
        {
            if(!AradMaterials.IsCompassFragment(p.ItemId) || !PalaceSource(row,p.Slot,p.ItemId))continue;
            if(p.Count is <=0 or >int.MaxValue || !wallet.ChangeFragment((int)p.ItemId,(int)p.Count,out var more))
                return false;
            wallet=more;
            lines.Add((0,p.Slot,p.ItemId,p.Count));
        }
        if(lines.Count==0)return true;
        if(PrepareBagRemoval(row,lines,out var remaining) is not {} root)return false;
        state=WithInventory(root.ToJsonString(),remaining);
        account=account with {Materials=wallet};
        return true;
    }

    internal CharRow CollectLegacyFragments(CharRow row)
    {
        if(PostgresUp || !GetInventory(row).Any(p=>AradMaterials.IsCompassFragment(p.ItemId)))return row;
        lock(_gate)
        {
            var account=AdventureData(row.AccountId);
            if(!MoveLegacyFragments(row,ref account,out string state) || state==row.StateJson)return row;
            return CommitTeamAndCharacter(row,account,state,row.Level)??row;
        }
    }
}
