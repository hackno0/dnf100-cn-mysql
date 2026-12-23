#nullable enable
using System.Linq;
using System.Security.Cryptography;

namespace FreshRoot;

public sealed partial class CharStore
{
    // etc/upgrade.etc 的 flag_upgrade_table，每档 24 列，按当前强化值查第 9/10 列。
    // 第 11 至 14 列的失败结果两组相同。该表到 +20 为止，不套用普通装备规则。
    private static readonly int[] MedalFailure =
    [
        0,15000,28000,39000,48000,56000,62000,68000,73000,77000,
        80000,83000,86000,88000,90000,91000,93000,94000,95000,95000
    ];

    internal CraftOutcome? UsePandaMedalTool(CharRow row,ushort slot,uint item,int toolSlot,long tool)
    {
        if (PostgresUp || row.Level<1 || !ActivitySwitches.Enabled(2637) ||
            tool is not (490026233 or 490026250) || toolSlot<3 || slot>=56 ||
            !AllowedBagPosition(row,tool,toolSlot) || !MedalDaphne.Data.Value.Flags.ContainsKey(item)) return null;
        var medals=GetMedals(row);
        var target=medals.FirstOrDefault(m=>m.Slot==slot);
        if (target==null || target.Item!=item || target.Count!=1 || target.Upgrade is <0 or >20 ||
            medals.Count(m=>m.Slot==slot)!=1 || !MedalDaphne.ValidSockets(target.Gems)) return null;
        int level=target.Upgrade;
        bool fixedLevel=tool==490026233;
        if (fixedLevel ? level==10 : level>=MedalFailure.Length) return null;
        var root=PrepareBagRemoval(row,[(0u,toolSlot,tool,1L)],out var bag);
        if (root==null) return null;
        // 固定券直接覆盖。强化器消耗自身，不扣公会硬币、金币或普通装备强化材料。
        bool success=fixedLevel || RandomNumberGenerator.GetInt32(100000)>=MedalFailure[level];
        byte result=success ? (byte)0 : level<7 ? (byte)1 : level<10 ? (byte)2 : (byte)3;
        int next=result switch {0=>fixedLevel?10:level+1,1=>level,2=>level-3,_=>0};
        medals.Remove(target);
        if (result!=3) medals.Add(target with {Upgrade=next});
        string? state=WriteReceivedItems(row,root.ToJsonString(),bag);
        if (state==null || !ActivitySwitches.Enabled(2637)) return null;
        var saved=CommitCharacterState(row,WithMedals(state,medals));
        if (saved==null) return null;
        long left=bag.FirstOrDefault(v=>v.Slot==toolSlot && v.ItemId==tool).Count;
        return new(saved,toolSlot,left,slot,new CraftState(item,Upgrade:next,Gems:target.Gems),
            (byte)level,result,new());
    }
}
