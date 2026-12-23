#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class EpicChoiceCN
{
    // Only the 25 original pieces in compoundgachasystem.cos, group 0.
    // Keep the order used by the client when it serializes the exclusions.
    internal static readonly uint[] CompoundPool =
    [
        400170163,400220163,400270167,400300504,400350506,
        400150172,400200172,400250178,400300505,400350507,
        400180178,400230176,400280183,400300506,400350508,
        400190156,400240156,400290162,400300507,400350509,
        400160185,400210186,400260192,400300508,400350510
    ];
}

public sealed partial class CharStore
{
    private const string CompoundStateKey="ozma_compound_v1";
    internal sealed record OzmaDraft(uint Result, uint[] Excluded);

    private static bool ReadOzmaDraft(CharRow row,out OzmaDraft? draft)
    {
        draft=null;
        try
        {
            using var json=JsonDocument.Parse(row.StateJson);
            if(!json.RootElement.TryGetProperty(CompoundStateKey,out var saved))return true;
            draft=saved.Deserialize<OzmaDraft>();
            return draft is {Excluded.Length:6 or 12 or 18 or 24} &&
                EpicChoiceCN.CompoundPool.Contains(draft.Result) &&
                !draft.Excluded.Contains(draft.Result) &&
                EpicChoiceCN.CompoundPool.Intersect(draft.Excluded).Count()==draft.Excluded.Length;
        }
        catch(JsonException){return false;}
    }

    // N2071 contains five 126-byte group records. Index 0xff marks an unused group.
    internal static byte[] OzmaDraftNotice(CharRow row)
    {
        byte[] data=new byte[630];
        for(int i=0;i<5;i++)data[i*126]=0xff;
        if(!ReadOzmaDraft(row,out var draft)||draft==null)return data;
        data[0]=0;
        data[1]=(byte)(draft.Excluded.Length/6);
        BitConverter.GetBytes(draft.Result).CopyTo(data,2);
        Buffer.BlockCopy(draft.Excluded,0,data,6,draft.Excluded.Length*4);
        return data;
    }

    private static bool CompoundSource(CharRow row,int slot,long item,bool imported=false)
    {
        if(!AllowedBagPosition(row,item,slot) || item<=0 || item>uint.MaxValue ||
            !EpicChoiceCN.CompoundPool.Contains(imported?OzmaChange.Basic((uint)item):(uint)item))return false;
        var mark=GetCraftState(row).GetValueOrDefault(slot)??new CraftState(item);
        return mark.Item==item && !mark.PurifiedSoul && mark.PrivilegeLease==0 && !mark.Inherited &&
            mark.Fusion==null && mark.GrowthUntil==0 && mark.Type==0 && mark.Value==0 &&
            mark.Upgrade==0 && mark.Forge==0 && mark.EnchantCard==0 && mark.EnchantStage==0 &&
            mark.Emblems is not {Length:>0} && string.IsNullOrEmpty(mark.Gems) &&
            EpicChoiceCN.ReplaceableOption(item,mark.Myth) && mark.Reinforce11==0 && mark.Reinforce12==0 &&
            !GetUnsealed(row).ContainsKey(slot) && !GetChangeAbility(row).ContainsKey(slot);
    }

    // C1903 = group, action, 5 equipment slots, 30 item IDs. After the first
    // roll the first material is a preview in the UI and its slot is zero.
    internal CharRow? ChangeOzmaDraft(CharRow before,byte[] body,out uint result,out string reason)
    {
        result=0;
        reason="请检查奥兹玛合成材料和排除列表。";
        if(PostgresUp || before.Level<100 || body.Length!=132 || body[0]!=0 || body[1]>1 ||
            body.AsSpan(6,6).IndexOfAnyExcept((byte)0)>=0 || !ReadOzmaDraft(before,out var draft))return null;
        string? state;
        if(body[1]==1)
        {
            reason="当前没有可领取的合成结果。";
            if(draft==null || body.AsSpan(2).IndexOfAnyExcept((byte)0)>=0)return null;
            var inv=GetInventory(before);
            result=draft.Result;
            reason="请先给装备背包留出一个空位，合成进度会保留。";
            if(!PlaceInBag(before,inv,result,1,out var gain,gear:true) || !gain.IsNew)return null;
            var json=JsonNode.Parse(before.StateJson)!.AsObject();
            json.Remove(CompoundStateKey);
            state=WriteReceivedItems(before,json.ToJsonString(),inv);
            reason="领取失败，请重新打开奥兹玛合成窗口。";
            var option=EpicChoiceCN.OzmaOption(result,true);
            if(state==null || option==null)return null;
            var marks=GetCraftState(before with {StateJson=state});
            int quality=RandomNumberGenerator.GetInt32(101);
            var mark=new CraftState(result,Quality:quality==100?999999998u:999999893u+(uint)quality,Myth:option);
            marks[gain.Slot]=mark;
            state=WithCraftState(state,marks);
            var check=before with {StateJson=state};
            if(!GetInventory(check).Contains((gain.Slot,draft.Result,1L)) ||
                GetCraftState(check).GetValueOrDefault(gain.Slot)!=mark ||
                !ReadOzmaDraft(check,out var remaining) || remaining!=null)return null;
        }
        else
        {
            var old=draft?.Excluded??[];
            if(old.Length==24){reason="已经合成至最后一轮，请领取装备。";return null;}
            int left=BitConverter.ToUInt16(body,2),right=BitConverter.ToUInt16(body,4);
            if(right==0 || left==right || (left==0)!=(draft!=null))return null;
            var ids=new uint[30];
            Buffer.BlockCopy(body,12,ids,0,120);
            var bans=ids.TakeWhile(id=>id!=0).ToArray();
            reason="每轮须额外排除6件装备，已排除的装备不可恢复。";
            if(bans.Length!=old.Length+6 || ids.Skip(bans.Length).Any(id=>id!=0) ||
                old.Except(bans).Any() || EpicChoiceCN.CompoundPool.Intersect(bans).Count()!=bans.Length)return null;
            var support=SkillSwitchCN.Read(before);
            var inv=GetInventory(before);
            var take=new List<(uint,int,long,long)>();
            foreach(var slot in left==0?new[]{right}:new[]{left,right})
            {
                var gear=inv.FirstOrDefault(i=>i.Slot==slot);
                reason="请选择背包中的奥兹玛史诗装备，先解除登记、锁定和融合。";
                if(gear.Count!=1 || !CompoundSource(before,slot,gear.ItemId) ||
                    support==null || support.Parts.Any(p=>p.List==0 && p.Slot==slot))return null;
                take.Add((0,slot,gear.ItemId,1));
            }
            var root=PrepareBagRemoval(before,take,out var bag);
            if(root==null)return null;
            var pool=EpicChoiceCN.CompoundPool.Except(bans).ToArray();
            result=pool[RandomNumberGenerator.GetInt32(pool.Length)];
            root[CompoundStateKey]=JsonSerializer.SerializeToNode(new OzmaDraft(result,bans));
            reason="合成失败，材料未扣除。";
            state=WriteReceivedItems(before,root.ToJsonString(),bag);
            if(state==null || !ReadOzmaDraft(before with {StateJson=state},out var saved) ||
                saved==null || saved.Result!=result || !bans.SequenceEqual(saved.Excluded))return null;
        }
        return CommitCharacterState(before,state);
    }
}

public sealed partial class GameServer
{
    private Task SendOzmaDraftAsync(Stream stream,GameSession s) =>
        s.Selected==null || s.Selected.Level<100 ? Task.CompletedTask :
            SendAsync(stream,s,0,2071,CharStore.OzmaDraftNotice(s.Selected),"ozma-compound-state");

    private async Task HandleOzmaCompoundAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        uint result=0;
        string reason="请在奥兹玛攻坚战准备区或普通频道的净化之圣杯使用合成。";
        var saved=before!=null&&CanUseFusion(s,true)
            ? _store.ChangeOzmaDraft(before,body,out result,out reason) : null;
        byte action=body.Length>1&&body[1]==1?(byte)1:(byte)0;
        if(saved==null || before==null)
        {
            await SendAsync(stream,s,1,1903,[..Packets.Fail(20),0,action,0,0,0,0],"ozma-compound-denied");
            if(before!=null)
            {
                await SendOzmaDraftAsync(stream,s);
                await ActivityFeedbackAsync(stream,s,reason);
            }
            return;
        }
        ApplyTicketRow(s,saved);
        await SendQuestInventoryChangesAsync(stream,s,before,saved);
        await SendOzmaDraftAsync(stream,s);
        await SendAsync(stream,s,1,1903,[1,0,action,..BitConverter.GetBytes(result)],"ozma-compound");
    }
}
