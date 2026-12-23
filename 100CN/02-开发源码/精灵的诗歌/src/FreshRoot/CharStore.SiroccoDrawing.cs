#nullable enable
using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace FreshRoot;

internal static class SiroccoDrawingCN
{
    // CN100 stackable/10319001/10319562..67. No [fail output] or [remodel random].
    internal sealed record Design(string Name,int Item);
    internal static Design? Find(long paper) => paper switch
    {
        10319562 => new("无言怒火",100313137),
        10319563 => new("无形青岩",100301424),
        10319564 => new("无念剑环",100323023),
        10319565 => new("支配者王冠",100345549),
        10319566 => new("灵魂掠夺者",100353691),
        10319567 => new("无我灵晶",100390605),
        _ => null
    };
    internal static readonly (int Item,int Count,string Name)[] Inputs =
    [
        (10312876,95,"堇青石"), (3167,150,"上级元素结晶"), (3262,50,"金色小晶块")
    ];
    internal const int SuccessRate=1000,Scale=10000;
}

public sealed partial class CharStore
{
    private AssemblyReceipt? AssembleSiroccoDrawing(CharRow before,int slot,long paper,
        SiroccoDrawingCN.Design design,out string reason)
    {
        reason="请检查所选设计图的栏位和道具锁。";
        if(!AllowedBagPosition(before,paper,slot) || LockedInBag(before,slot) ||
            RemodelCN.Group(design.Item)!=1 || EquipmentMetadata.Rarity(design.Item)!=4 ||
            EquipmentMetadata.Level(design.Item)!=100) return null;
        var costs=new List<(uint Reason,int Slot,long TemplateId,long Count)>{(0u,slot,paper,1L)};
        foreach(var material in SiroccoDrawingCN.Inputs)
        {
            if(PlanLandMaterial(before,material.Item,material.Count,costs)) continue;
            reason=$"需要未锁定的{material.Name} ×{material.Count}。";
            return null;
        }
        if(costs.Count>byte.MaxValue || PrepareBagRemoval(before,costs,out var bag) is not {} paid) return null;

        // Validate the product slot before rolling, without committing any charge.
        reason="请为成品留出一个装备栏空位。";
        var gearBag=new List<(int Slot,long ItemId,long Count)>(bag);
        if(!PlaceInBag(before,gearBag,design.Item,1,out var gear,gear:true) || !gear.IsNew) return null;
        reason="背包已发生变化，请重新打开设计图再试。";
        bool success=RandomNumberGenerator.GetInt32(SiroccoDrawingCN.Scale)<SiroccoDrawingCN.SuccessRate;
        if(WriteReceivedItems(before,paid.ToJsonString(),success?gearBag:bag) is not {} state) return null;
        // 03008160 processes the charge list first. A zero result count at
        // 0300833D reaches 0300886D, then 0458F680, without an inventory row.
        var ack=new List<byte>(4+7*costs.Count+(success?154:0)){1,(byte)costs.Count};
        foreach(var part in costs)
        {
            ack.Add(0);
            Wire.PutU16(ack,(ushort)part.Slot);
            Wire.PutU32(ack,(uint)part.Count);
        }
        ack.Add(0);
        ack.Add(success?(byte)1:(byte)0);
        if(success)
        {
            var after=before with {StateJson=state};
            var product=Packets.UpdateItem14(gear.Slot,design.Item,1,
                GetUnsealed(after),GetDurability(after)).AsSpan(3);
            if(product.Length!=153) return null;
            ack.Add(0);
            ack.AddRange(product.ToArray());
        }
        if(CommitCharacterState(before,state) is not {} saved) return null;
        return new(saved,design.Name,ack.ToArray(),success
            ? $"制作成功，{design.Name}已放入装备栏。"
            : $"制作{design.Name}失败，图纸和材料已消耗。","sirocco-drawing25");
    }
}
