#nullable enable
using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace FreshRoot;

internal static class OculusDrawingCN
{
    // CN100 stackable/10315001/10315113..25, verified by 核对图纸.py.
    internal sealed record Design(string Name,int Item);
    internal static Design? Find(long paper) => paper switch
    {
        10315113 => new("噙毒手套",100312940),
        10315114 => new("先知者的预言",100301229),
        10315115 => new("青面修罗的面具",100345349),
        10315116 => new("赤鬼的次元石",100353496),
        10315117 => new("逝魔之痕",100301224),
        10315118 => new("杀戮之决",100301225),
        10315119 => new("天御万物",100301226),
        10315120 => new("百变千蛛",100301227),
        10315121 => new("全能霸域",100301228),
        10315122 => new("冰雪公主结晶",100353493),
        10315123 => new("扭曲的异界魔石",100353494),
        10315124 => new("江山如故",100353495),
        10315125 => new("天衍万物",100312939),
        _ => null
    };
    internal static readonly (int Item,int Count,string Name)[] Inputs =
    [
        (10312876,50,"堇青石"), (10315126,400,"被蚕食的灵魂"), (3167,104,"上级元素结晶"),
        (3262,48,"金色小晶块"), (10000224,1,"小铁柱的火炉使用券")
    ];
    internal const int FailItem=10315126,FailAmount=100;
    // Same family: 10325766=3000 (30%), 490024679=4000 (40%), 10159242=10000 (100%).
    internal const int SuccessRate=1000,Scale=10000;
    // CN100 etc/itemmakingskill.etc [upgrade with compound remodel].
    private static readonly int[] Weights=[150,400,400,30,15,5];
    internal const int RemodelTotal=1000;
    internal static int RemodelRank(int roll)
    {
        if((uint)roll>=RemodelTotal) throw new ArgumentOutOfRangeException(nameof(roll));
        for(int rank=0;rank<Weights.Length;rank++)
            if((roll-=Weights[rank])<0) return rank;
        throw new InvalidOperationException("Invalid CN100 compound remodel weights");
    }
}

public sealed partial class CharStore
{
    private AssemblyReceipt? AssembleOculusDrawing(CharRow before,int slot,long paper,
        OculusDrawingCN.Design design,out string reason)
    {
        reason="请检查所选设计图的栏位和道具锁。";
        if(!AllowedBagPosition(before,paper,slot) || LockedInBag(before,slot) ||
            RemodelCN.Group(design.Item)!=1 || EquipmentMetadata.Rarity(design.Item)!=4 ||
            EquipmentMetadata.Level(design.Item)!=100) return null;
        var costs=new List<(uint Reason,int Slot,long TemplateId,long Count)>{(0u,slot,paper,1L)};
        foreach(var material in OculusDrawingCN.Inputs)
        {
            if(PlanLandMaterial(before,material.Item,material.Count,costs)) continue;
            reason=$"需要未锁定的{material.Name} ×{material.Count}。";
            return null;
        }
        if(costs.Count>byte.MaxValue || PrepareBagRemoval(before,costs,out var bag) is not {} paid) return null;

        // Validate both destinations before drawing. A full equipment tab must
        // never pick the failure path or cause a silent reroll.
        reason="请为成品留出一个装备栏空位。";
        var gearBag=new List<(int Slot,long ItemId,long Count)>(bag);
        if(!PlaceInBag(before,gearBag,design.Item,1,out var gear,gear:true) || !gear.IsNew) return null;
        reason="请为返还的被蚕食的灵魂留出材料空间。";
        if(!PlaceInBag(before,bag,OculusDrawingCN.FailItem,OculusDrawingCN.FailAmount,out var refund)) return null;

        reason="背包已发生变化，请重新打开设计图再试。";
        bool success=RandomNumberGenerator.GetInt32(OculusDrawingCN.Scale)<OculusDrawingCN.SuccessRate;
        if(WriteReceivedItems(before,paid.ToJsonString(),success?gearBag:bag) is not {} state) return null;
        var after=before with {StateJson=state};
        int rank=0;
        if(success)
        {
            rank=OculusDrawingCN.RemodelRank(RandomNumberGenerator.GetInt32(OculusDrawingCN.RemodelTotal));
            var craft=GetCraftState(after);
            if(!craft.TryAdd(gear.Slot,new CraftState(design.Item,Upgrade:rank))) return null;
            state=WithCraftState(state,craft);
            after=before with {StateJson=state};
        }

        // CN100 C25 reads the recipe before subtracting inputs. On an existing
        // stack +0xB0 adds the granted amount, not the final inventory total.
        var ack=new List<byte>(158+7*costs.Count){1,(byte)costs.Count};
        foreach(var part in costs)
        {
            ack.Add(0);
            Wire.PutU16(ack,(ushort)part.Slot);
            Wire.PutU32(ack,(uint)part.Count);
        }
        ack.Add(0); // ordinary result panel
        ack.Add(1);
        ack.Add(0); // actual bag position
        int target=success?gear.Slot:refund.Slot;
        var core=Packets.UpdateItem14(target,success?design.Item:OculusDrawingCN.FailItem,
            success?1:OculusDrawingCN.FailAmount,GetUnsealed(after),GetDurability(after)).AsSpan(3).ToArray();
        if(core.Length!=153) return null;
        if(success) Packets.ApplyCraftAttributes(core,0,target,GetCraftState(after),GetChangeAbility(after));
        ack.AddRange(core);
        if(CommitCharacterState(before,state) is not {} saved) return null;
        return new(saved,design.Name,ack.ToArray(),success
            ? $"制作成功，{design.Name}（改造 +{rank}）已放入装备栏。"
            : $"制作{design.Name}失败，图纸和材料已消耗，返还被蚕食的灵魂 ×{OculusDrawingCN.FailAmount}。");
    }
}
