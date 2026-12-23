#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.IO;
using System.Threading.Tasks;
using System.Text.Json;

namespace FreshRoot;

public static partial class GiftCatalog
{
    internal const long PurifiedSoulBox=10313457;
    internal const long SiroccoChoiceBox=10316034,OzmaChoiceBox=490021465;
    internal static bool RestrictedChoiceBox(long source) =>
        source is PurifiedSoulBox or SiroccoChoiceBox or OzmaChoiceBox;
    // Each quest has its own selection pool. A regular drop of the same
    // equipment remains a regular drop, even when the character owns both.
    private static HashSet<long> ReadQuestChoices(long source,int count)
    {
        if (!Definitions.Value.TryGetValue(source,out var text))return new();
        if (source!=PurifiedSoulBox && (!text.Contains("[set disjoint instance type]") ||
            !text.Contains("[set ban transport stone]")))return new();
        var result=new HashSet<long>();
        foreach(Match block in Regex.Matches(text,@"(?ms)^\[equipment\]\s*(.*?)^\[/equipment\]"))
        {
            var pairs=Numbers(block.Groups[1].Value);
            if(pairs.Length%2!=0)return new();
            for(int i=0;i<pairs.Length;i+=2)
                if(pairs[i+1]!=1 || !result.Add(pairs[i]))return new();
        }
        return result.Count==count ? result : new();
    }
    private static readonly Lazy<HashSet<long>> PurifiedChoices=new(()=>ReadQuestChoices(PurifiedSoulBox,124));
    private static readonly Lazy<HashSet<long>> SiroccoChoices=new(()=>ReadQuestChoices(SiroccoChoiceBox,15));
    private static readonly Lazy<HashSet<long>> OzmaChoices=new(()=>ReadQuestChoices(OzmaChoiceBox,25));
    internal static bool QuestChoice(long box,long item)=>box switch
    {
        PurifiedSoulBox => PurifiedChoices.Value.Contains(item),
        SiroccoChoiceBox => SiroccoChoices.Value.Contains(item) && AmalgamationCN.Group(item)==2,
        OzmaChoiceBox => OzmaChoices.Value.Contains(item) && AmalgamationCN.Group(item)==4,
        _ => false
    };
}

public sealed partial class CharStore
{
    // The box selection and its instance restrictions must survive in the
    // same save. An existing copy of the same item is never relabelled.
    private static string? ApplyPurifiedSoulGift(CharRow row,GiftCatalog.Plan plan,string state)
    {
        if(plan.OpenCount!=1 || plan.Rewards.Count!=1 || LockedInBag(row,plan.Slot))return null;
        var choice=plan.Rewards[0];
        if(choice.Kind!="equipment" || choice.Count!=1 || choice.Upgrade!=0 || choice.Forge!=0 ||
           !GiftCatalog.QuestChoice(plan.Source,choice.Item))return null;
        var before=GetInventory(row);
        var source=before.SingleOrDefault(p=>p.Slot==plan.Slot);
        if(source.ItemId!=plan.Source || source.Count<=0)return null;
        var added=plan.Inventory.Where(p=>p.ItemId==choice.Item && p.Count==1 &&
            before.All(old=>old.Slot!=p.Slot)).ToArray();
        if(added.Length!=1 || !AllowedBagPosition(row,choice.Item,added[0].Slot))return null;
        before.Remove(source);
        if(source.Count>1)before.Add((source.Slot,source.ItemId,source.Count-1));
        before.Add(added[0]);
        if(!before.OrderBy(i=>i.Slot).SequenceEqual(plan.Inventory.OrderBy(i=>i.Slot)))return null;
        int slot=added[0].Slot;
        var values=GetCraftState(row with{StateJson=state});
        var option=plan.Source==GiftCatalog.OzmaChoiceBox ? EpicChoiceCN.OzmaOption(choice.Item,false) : "";
        if (option==null || values.ContainsKey(slot))return null;
        values[slot]=new CraftState(choice.Item,Myth:option,NoDisassembly:true,PurifiedSoul:true);
        return WithCraftState(state,values);
    }

    // CN100 epicitemexchange.etc [regular exchange], groups 3, 4 and 5.
    // These sources share a marker, but their EQU lists do not overlap.
    internal CharRow? ExchangeQuestEpic(CharRow before,uint slot,uint input,uint output,uint group,out string reason)
    {
        reason="请放入背包中未融合、未锁定的任务自选装备，并选择同一任务的其他装备。";
        if (PostgresUp || slot is <9 or >64 || input==output || group is <3 or >5) return null;
        int pos=(int)slot;
        var (box,pay,amount)=group switch {
            3 => (GiftCatalog.PurifiedSoulBox,10313061,70),
            4 => (GiftCatalog.SiroccoChoiceBox,10316031,55),
            _ => (GiftCatalog.OzmaChoiceBox,490021192,73)
        };
        var old=GetCraftState(before).GetValueOrDefault(pos);
        if (old is not { PurifiedSoul:true,NoDisassembly:true,Fusion:null,GrowthUntil:0,PrivilegeLease:0 } ||
            old.Item!=input || !GiftCatalog.QuestChoice(box,output) || !AllowedBagPosition(before,input,pos) ||
            !AllowedBagPosition(before,output,pos) ||
            !GetInventory(before).Any(i=>i.Slot==pos && i.ItemId==input && i.Count==1)) return null;
        // A converted armor piece can leave the list of default textures.
        // It remains the same base choice, never a ticket for another group.
        var textures=EquipmentAdjustments.Data.Value.Texture.GetValueOrDefault(input);
        if (textures!=null && textures.Contains((long)output) ||
            !GiftCatalog.QuestChoice(box,input) && (textures==null || !textures.Any(i=>GiftCatalog.QuestChoice(box,i)))) return null;
        reason="请先取消该件装备的 BUFF 强化登记。";
        var support=SkillSwitchCN.Read(before);
        if (support==null || support.Parts.Any(i=>i.List==0 && i.Slot==pos)) return null;
        reason=group switch {
            3 => "变换需要70个暴戾搜捕团的灵魂和1个史诗灵魂。",
            4 => "变换需要55个紫英花瓣和1个史诗灵魂。",
            _ => "变换需要73个混沌灵念和1个史诗灵魂。"
        };
        var lines=new List<(uint,int,long,long)>{(0u,pos,input,1)};
        if (!PlanLandMaterial(before,pay,amount,lines) || !PlanLandMaterial(before,10158124,1,lines)) return null;
        reason="装备或材料的位置和锁定状态已变化，请重新选择。";
        var plan=PrepareBagRemoval(before,lines,out var bag);
        if (plan==null) return null;
        bag.Add((pos,output,1));
        var state=WriteReceivedItems(before,plan.ToJsonString(),bag);
        if (state==null) return null;
        var option=group==5 ? EpicChoiceCN.OzmaOption(output,false) : "";
        if (option==null) return null;
        var marks=GetCraftState(before with {StateJson=state});
        marks[pos]=new CraftState(output,Myth:option,NoDisassembly:true,PurifiedSoul:true);
        state=WithCraftState(state,marks);
        var check=before with {StateJson=state};
        if (GetCraftState(check).GetValueOrDefault(pos)!=marks[pos] || GetGold(check)!=GetGold(before) ||
            GetChangeAbility(check).ContainsKey(pos) ||
            !GetInventory(check).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot)))return null;
        return CommitCharacterState(before,state);
    }
}

public sealed partial class GameServer
{
    // C1561: slot, original item, selected item, ability group. The reply
    // carries the group on both paths, after the normal success/error header.
    private async Task HandleQuestExchangeAsync(Stream stream,GameSession s,byte[] body)
    {
        uint group=body.Length==16 ? BitConverter.ToUInt32(body,12) : 0;
        var before=s.Selected;
        CharRow? result=null;
        string reason="请在对应的任务装备变换窗口操作。";
        try
        {
            if (before!=null && before.Level>=100 && CurrentPlayer(s) && s.Phase=="Town" &&
                s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && body.Length==16 &&
                (group switch
                {
                    3 => s.Town==40 && s.Area==3 && !IsAnyRaidChannel(s) ||
                         s.Town==81 && s.Area==2 && IsOculusChannel(s),
                    4 => CanUseFusion(s,false),
                    5 => CanUseFusion(s,true),
                    _ => false
                }))
                result=_store.ExchangeQuestEpic(before,BitConverter.ToUInt32(body,0),
                    BitConverter.ToUInt32(body,4),BitConverter.ToUInt32(body,8),group,out reason);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            reason="装备资料已变化，请重新选择。";
        }
        var ack=new List<byte>();
        if (before==null || result==null)
        {
            ack.AddRange(Packets.Fail(20));Wire.PutU32(ack,group);
            await SendAsync(stream,s,1,1561,ack.ToArray(),"quest-epic-rejected1561");
            if (before!=null)await ActivityFeedbackAsync(stream,s,reason+" 未扣除材料。");
            return;
        }
        s.PendingChangeAbility=null;
        ApplyTicketRow(s,result);
        ack.Add(1);Wire.PutU32(ack,group);
        await SendCraftChangesAsync(stream,s,before);
        await SendAsync(stream,s,1,1561,ack.ToArray(),"quest-epic-exchanged1561");
    }
}
