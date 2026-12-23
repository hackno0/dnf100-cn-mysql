#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class RemodelCN
{
    // CN100 etc/compoundblackpurgatory.etc [remodel gauge]
    internal static int Corruption(int grade) => grade switch
    {
        0=>30, 1=>40, 2=>45, 3=>55, 4=>70, >=5 and <=Limit=>100, _=>0
    };
}

public sealed partial class CharStore
{
    internal sealed record FallenResult(CharRow Row,ushort Slot,uint Item);

    internal FallenResult? ConvertFallen(CharRow row,byte[] body,IReadOnlyList<long> results,out string reason)
    {
        reason="请放入堕落的遗影，堕落之息达到100%后再变换。";
        if (PostgresUp || row.Level<100 || body.Length is <6 or >24 || body.Length%6!=0 ||
            results.Count!=135) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        var craft=GetCraftState(row);
        var options=GetChangeAbility(row);
        var support=SkillSwitchCN.Read(row);
        if (support==null) return null;
        var inputs=new List<(uint,int,long,long)>();
        var positions=new HashSet<int>();
        int gauge=0;
        for (int i=0;i<body.Length;i+=6)
        {
            int slot=BitConverter.ToUInt16(body,i);
            uint item=BitConverter.ToUInt32(body,i+2);
            if (gauge>=100 || slot is <9 or >64 || !positions.Add(slot) ||
                RemodelCN.Group(item)!=2 || PcRoomRental.IsRental(item) || PrivilegeRentals.Contains(item) ||
                !CraftBagRow(row,root,bag,slot,item) || !bag.Any(x=>x.Slot==slot && x.Count==1)) return null;
            var gear=craft.GetValueOrDefault(slot);
            if (gear!=null && (gear.Item!=item || gear.NoDisassembly || gear.NoEpicExchange ||
                gear.Fusion!=null || gear.GrowthUntil!=0 || gear.PrivilegeLease!=0 || gear.PurifiedSoul ||
                gear.Type!=0 || gear.Value!=0 || gear.Forge!=0) ||
                support.Parts.Any(t=>t.List==0 && t.Slot==slot))
            {
                reason="请检查装备限制、融合状态与登记。请先分离融合件或解除登记。";
                return null;
            }
            if (options.TryGetValue(slot,out var option) &&
                (option.Item!=item || !RemodelCN.ValidLight(option.Packed))) return null;
            int amount=RemodelCN.Corruption(gear?.Upgrade??0);
            if (amount==0) return null;
            gauge+=amount;
            inputs.Add((0,slot,item,1));
        }
        if (gauge<100 || PrepareBagRemoval(row,inputs,out var remaining) is not {} plan) return null;
        // Treat the result as a new piece even when the roll repeats an input ID.
        var empty=row with {StateJson=WithInventory(plan.ToJsonString(),remaining)};
        long result=results[RandomNumberGenerator.GetInt32(results.Count)];
        reason="请检查材料及装备栏位。";
        if (RemodelCN.Group(result)!=2 || RemodelCN.AfterLight(result)==0 ||
            !PlaceInBag(empty,remaining,result,1,out var grant,gear:true) || !grant.IsNew ||
            grant.Slot is <9 or >64 || LockedForCraft(plan,grant.Slot) ||
            WriteReceivedItems(empty,empty.StateJson,remaining) is not {} state) return null;
        var check=row with {StateJson=state};
        if (GetGold(check)!=GetGold(row) || GetCraftState(check).Keys.Any(positions.Contains) ||
            GetChangeAbility(check).Keys.Any(positions.Contains) ||
            !GetInventory(check).Any(x=>x.Slot==grant.Slot && x.ItemId==result && x.Count==1)) return null;
        var saved=CommitCharacterState(row,state);
        return saved==null ? null : new(saved,(ushort)grant.Slot,(uint)result);
    }
}

public sealed partial class GameServer
{
    private async Task HandleProductConversionAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        string reason="请在朱蒂·灵伍德处选择堕落的遗影变换器。";
        if (before==null || !AtLightAltar(s) ||
            _store.ConvertFallen(before,body,FallenLegacyEquips,out reason) is not {} result)
        {
            await SendPurgatoryError(stream,s,1857);
            if (before!=null) await ActivityFeedbackAsync(stream,s,reason+" 未消耗装备。");
            return;
        }
        s.PendingChangeAbility=null;
        ApplyTicketRow(s,result.Row);
        await SendCraftChangesAsync(stream,s,before);
        // The converter looks up the item in its new bag slot on receipt.
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(result.Slot,result.Item,1,
            CharStore.GetUnsealed(result.Row),CharStore.GetDurability(result.Row)),"fallen-result14");
        var ack=new List<byte>{1};
        Wire.PutU16(ack,result.Slot);
        Wire.PutU32(ack,result.Item);
        await SendAsync(stream,s,1,1857,ack.ToArray(),"fallen-conversion1857");
    }
}
