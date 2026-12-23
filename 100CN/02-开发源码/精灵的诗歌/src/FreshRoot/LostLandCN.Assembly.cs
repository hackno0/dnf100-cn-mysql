#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class LostLandCN
{
    // The order of rings and bracelets differs from the fragment order.
    internal sealed record Assembly(string Name,int Equipment,int[] Ingredients);
    internal static Assembly? Drawing(long item) => item switch
    {
        10092904 => new("梦幻水晶项链",100300097,[10092857,10092858,10092859]),
        10092905 => new("梦幻水晶戒指",100321882,[10092863,10092864,10092865]),
        10092906 => new("梦幻水晶手镯",100312032,[10092860,10092861,10092862]),
        10092907 => new("遗忘水晶项链",100300098,[10092866,10092867,10092868]),
        10092908 => new("遗忘水晶戒指",100321883,[10092872,10092873,10092874]),
        10092909 => new("遗忘水晶手镯",100312033,[10092869,10092870,10092871]),
        10092910 => new("堕落水晶项链",100300099,[10092875,10092876,10092877]),
        10092911 => new("堕落水晶戒指",100321884,[10092881,10092882,10092883]),
        10092912 => new("堕落水晶手镯",100312034,[10092878,10092879,10092880]),
        _ => null
    };
}

public sealed partial class CharStore
{
    internal sealed record AssemblyReceipt(CharRow Row,string Name,byte[] Packet,string? Notice=null,string? Trace=null);

    internal AssemblyReceipt? AssembleLandJewelry(CharRow before,int slot,out string reason)
    {
        reason="请检查所选组装图的栏位和道具锁。";
        if(PostgresUp || before.Level<1 || slot is <3 or >120) return null;
        var bag=GetInventory(before);
        if(bag.Count(i=>i.Slot==slot)!=1) return null;
        var drawing=bag.First(i=>i.Slot==slot);
        if(OculusDrawingCN.Find(drawing.ItemId) is {} plan)
            return AssembleOculusDrawing(before,slot,drawing.ItemId,plan,out reason);
        if(SiroccoDrawingCN.Find(drawing.ItemId) is {} challenge)
            return AssembleSiroccoDrawing(before,slot,drawing.ItemId,challenge,out reason);
        if(LostLandCN.Drawing(drawing.ItemId) is not {} recipe ||
            !AllowedBagPosition(before,drawing.ItemId,slot) || LockedInBag(before,slot)) return null;
        var costs=new List<(uint Reason,int Slot,long TemplateId,long Count)>{(0u,slot,drawing.ItemId,1L)};
        for(int index=0;index<recipe.Ingredients.Length;index++)
        {
            if(PlanLandMaterial(before,recipe.Ingredients[index],1,costs)) continue;
            reason=$"需要未锁定的{recipe.Name}碎片 {index+1} ×1。";
            return null;
        }
        var root=PrepareBagRemoval(before,costs,out var inv);
        if(root==null) return null;
        reason="请为成品留出一个可用的装备栏空位。";
        if(!PlaceInBag(before,inv,recipe.Equipment,1,out var gain,gear:true)) return null;
        reason="背包已发生变化，请重新打开图纸再试。";
        if(WriteReceivedItems(before,root.ToJsonString(),inv) is not {} state) return null;
        var after=before with {StateJson=state};
        // The native callback reads the recipe class before removing the
        // recipe, subtracts each quantity, then installs the 153-byte result.
        var ack=new List<byte>(186){1,(byte)costs.Count};
        foreach(var part in costs)
        {
            ack.Add(0);
            Wire.PutU16(ack,(ushort)part.Slot);
            Wire.PutU32(ack,(uint)part.Count);
        }
        ack.Add(0); // ordinary result text
        ack.Add(1); // one product
        ack.Add(0); // actual bag slot
        ack.AddRange(Packets.UpdateItem14(gain.Slot,recipe.Equipment,gain.Count,
            GetUnsealed(after),GetDurability(after)).AsSpan(3).ToArray());
        if(CommitCharacterState(before,state) is not {} saved) return null;
        return new(saved,recipe.Name,ack.ToArray());
    }
}

public sealed partial class GameServer
{
    private async Task HandleAssemblyAsync(Stream stream,GameSession s,byte[] body)
    {
        string reason="请在原版组装窗口确认单张图纸。";
        CharStore.AssemblyReceipt? result=null;
        if(CurrentPlayer(s) && s.Selected is {} row &&
            (s.Phase=="Town" || s.Phase=="Dungeon" && !s.SettlementStarted && !s.PlayerDead) &&
            body.Length==9 && body[4]==0 && BitConverter.ToUInt16(body,5)==1 && body[7]==0 && body[8]==1)
            result=_store.AssembleLandJewelry(row,BitConverter.ToInt32(body),out reason);
        if(result==null)
        {
            await SendAsync(stream,s,1,25,Packets.Fail(1),"assembly-declined25");
            if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,reason+"图纸和材料未扣除。");
            return;
        }
        ApplyTicketRow(s,result.Row);
        await SendAsync(stream,s,1,25,result.Packet,result.Trace??(result.Notice==null?"land-assembly25":"oculus-drawing25"));
        if(s.AcceptedQuests.Count>0)
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
                QuestCatalog.EffectiveAccepted(result.Row,s.AcceptedQuests),result.Row),"land-assembly561");
        await ActivityFeedbackAsync(stream,s,result.Notice??$"组装完成，{result.Name} ×1 已放入装备栏。");
    }
}
