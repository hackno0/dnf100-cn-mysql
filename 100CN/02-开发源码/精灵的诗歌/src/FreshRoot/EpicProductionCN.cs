#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Bag = System.Collections.Generic.List<(int Slot,long ItemId,long Count)>;

namespace FreshRoot;

internal static partial class EpicProductionCN
{
    internal const int MaxPoints=1380000, Weekly=7, Carbon=10163135;
    internal const string Key="epic_production";
    internal sealed record Machine(string Week="", int Used=0, int Target=0, int Charge=0,
        int SinceBig=0, int SpecialMade=0);
    internal sealed record Change(CharRow Row,byte[] Ack);
    internal readonly record struct Input(int Item,int Slot,int Count);

    internal static Machine? Read(CharRow row, DateTimeOffset now)
    {
        var week=CharStore.DungeonCountsWeek(now);
        var n=JsonNode.Parse(row.StateJson)?[Key];
        if(n==null)return new(week);
        Machine? state;
        try {state=n.Deserialize<Machine>();}
        catch(JsonException){return null;}
        if(state==null || state.Week==null || state.Used is <0 or >Weekly ||
           state.Charge is <0 or >=MaxPoints || state.SinceBig is <0 or >10 ||
           state.SpecialMade is <0 or >=int.MaxValue ||
           (state.Target==0 ? state.Charge!=0 : !Selectable(row.Job,state.Target))) return null;
        return string.CompareOrdinal(week,state.Week)>0 ? state with{Week=week,Used=0} : state;
    }

    // Client N1346 consumes a dword and 28 bytes. It compares +1D with
    // the weekly cap; this field is the number already processed.
    internal static byte[] Snapshot(CharRow row,Machine m)
    {
        var b=new byte[32];
        BitConverter.GetBytes(row.Id).CopyTo(b,0);
        BitConverter.GetBytes(m.Target==0?-1:m.Target).CopyTo(b,8);
        BitConverter.GetBytes(m.Charge).CopyTo(b,12);
        b[17]=(byte)m.Used;
        BitConverter.GetBytes(m.SpecialMade).CopyTo(b,20);
        return b;
    }

    internal static bool Pending(CharRow row,uint q) =>
        q is 10024 or 10026 && row.Level>=(q==10024 ? 55 : 85) &&
        CharStore.GetAcceptedQuests(row).Contains(q) && !CharStore.GetCompletedQuests(row).Contains(q)
        && QuestCatalog.RequirementsMet(row,q);
    internal static uint Remaining(CharRow row,uint q) =>
        Pending(row,q) && JsonNode.Parse(row.StateJson)?["quest_clear_counts"]?[q.ToString()]?.GetValue<int>()==1 ? 0u : 1u;

    internal static Input[]? Decode(ushort op,byte[] b)
    {
        if(op==1409)return b.Length==4 ? Array.Empty<Input>() : null;
        int off=op==1412 ? 4 : 0, width=op==1412 ? 12 : 8;
        if(op is not (1412 or 1411) || b.Length<off+2)return null;
        int n=BitConverter.ToUInt16(b,off);
        off+=2;
        if(n<1 || n>(op==1412 ? 64 : 3) || b.Length!=off+width*n)return null;
        var list=new Input[n];
        var slots=new HashSet<int>();
        for(int i=0;i<n;i++,off+=width)
        {
            int item=BitConverter.ToInt32(b,off),slot=BitConverter.ToInt32(b,off+4);
            int count=op==1412 ? BitConverter.ToInt32(b,off+8) : 1;
            if(item<=0 || count<=0 || !slots.Add(slot))return null;
            list[i]=new(item,slot,count);
        }
        return list;
    }

    internal static bool Resealable(int item) =>
        EquipmentMetadata.WornSlot(item)==11 && EquipmentMetadata.Level(item) is >=70 and <=85 &&
        EquipmentMetadata.Rarity(item)==3 &&
        AccountCargoPolicy.Allows(item,false) && !AccountCargoPolicy.Allows(item,true);

    // The compulsory soul is added automatically by the machine, not
    // taken from an arbitrary slot chosen by the client.
    internal static int Produce(int level,int liquid,Input[] rows,Random rng,out int soul)
    {
        soul=0;
        switch(liquid)
        {
            case 10163130:
                long total=0;
                int smallest=int.MaxValue;
                foreach(var input in rows)
                {
                    int weight=Points(input.Item);
                    if(weight<=0 || input.Count>750)return 0;
                    total+=(long)weight*input.Count;
                    smallest=Math.Min(smallest,weight);
                }
                return total>=75000 && total-smallest<75000 ? 1 : 0;
            case 10163131 when level>=75:
                return rows.All(x=>x.Item is 3137 or 3141 or 3146 or 3150 or 3155 or 3160 &&
                        x.Count<=50) && rows.Sum(x=>x.Count)==50 ? 1 : 0;
            case 10163132 when level>=85 && rows is [{Item:var id, Count:1}] && Resealable(id):
                soul=10099774;
                return rng.Next(1000000)<300000 ? 4 : 3;
            case 10163133 when level>=86 && rows is [{Item:var special, Count:1}] && Special(special):
                return 1;
            case 10163134 when level>=86 && rows is [{Item:10163136, Count:1}]:
                soul=10099775;
                return 1;
            default:return 0;
        }
    }

    internal static int Gain(int level,int tries,Input[] rows)
    {
        var groups=new HashSet<int>();
        int points=0;
        foreach(var input in rows)
        {
            var (group,amount)=input.Item switch
            {
                10163130=>(2,1000),
                10163131 when level>=75=>(1,2000),
                10163132 when level>=85=>(0,7000),
                10163133 when level>=86=>(0,10000+1000*Math.Min(5,Math.Max(0,tries-1)/20)),
                10163134 when level>=86=>(0,20000),
                _=>(-1,0)
            };
            if(amount==0 || !groups.Add(group))return 0;
            points+=amount;
        }
        return points;
    }
}

public sealed partial class CharStore
{
    internal EpicProductionCN.Change? EpicMachine(CharRow row,ushort op,byte[] body,DateTimeOffset now,Random rng)
    {
        if(row.Level<55 || EpicProductionCN.Decode(op,body) is not {} input ||
            EpicProductionCN.Read(row,now) is not {} m)return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        Bag inv=GetInventory(row);
        var changed=new HashSet<int>();
        bool Spend(int slot,int id,int count)
        {
            if(!changed.Add(slot) || !CraftBagRow(row,root,inv,slot,id) ||
               !ConsumeCraft(inv,slot,id,count))return false;
            return inv.Any(x=>x.Slot==slot) || ClearBagPosition(root,row,slot,false);
        }
        bool Automatic(int item)
        {
            var match=inv.Where(i=>i.ItemId==item && !LockedForCraft(root,i.Slot)).OrderBy(i=>i.Slot).FirstOrDefault();
            return match.ItemId==item && Spend(match.Slot,item,1);
        }
        int output=0,qty=0;
        var ack=new List<byte>{1};
        switch(op)
        {
            case 1409:
                int target=BitConverter.ToInt32(body);
                if(m.Target!=0 || !EpicProductionCN.Selectable(row.Job,target))return null;
                m=m with{Target=target};
                Wire.PutU32(ack,(uint)target);
                Wire.PutU32(ack,0);
                break;
            case 1412:
                output=BitConverter.ToInt32(body);
                qty=EpicProductionCN.Produce(row.Level,output,input,rng,out int soul);
                if(qty<=0 || (soul>0&&!Automatic(soul)))return null;
                foreach(var part in input)
                {
                    if(!Spend(part.Slot,part.Item,part.Count))return null;
                }
                if(output==10163133)m=m with{SpecialMade=m.SpecialMade+1};
                Wire.PutU32(ack,(uint)qty);
                ack.Add((byte)(output==10163133 ? 1 : 0));
                Wire.PutU32(ack,(uint)(output==10163133 ? m.SpecialMade : 0));
                break;
            case 1411:
                if(m.Target==0 || m.Used>=EpicProductionCN.Weekly)return null;
                int gain=EpicProductionCN.Gain(row.Level,m.SpecialMade,input);
                if(gain<=0 || !Automatic(EpicProductionCN.Carbon))return null;
                foreach(var part in input)
                    if(!Spend(part.Slot,part.Item,1))return null;
                int run=m.SinceBig+1;
                bool big=run>=10 || run>=6&&rng.Next(1000000)<80000;
                int charge=Math.Min(EpicProductionCN.MaxPoints,m.Charge+gain*(big?2:1));
                m=m with{Used=m.Used+1,SinceBig=big?0:run,Charge=charge};
                if(charge==EpicProductionCN.MaxPoints)
                {
                    output=m.Target;qty=1;
                    m=m with{Target=0,Charge=0,SinceBig=0};
                }
                foreach(uint q in GetAcceptedQuests(row))
                {
                    if(!EpicProductionCN.Pending(row,q))continue;
                    var counts=root["quest_clear_counts"]??=new JsonObject();
                    counts[q.ToString()]=1;
                }
                Wire.PutU32(ack,(uint)charge);
                ack.Add((byte)m.Used);
                ack.Add((byte)(big?1:0));
                break;
            default:return null;
        }
        root[EpicProductionCN.Key]=JsonSerializer.SerializeToNode(m);
        string state=root.ToJsonString();
        if(output>0)
        {
            if(!AddQuestItems(row,inv,[(output,qty)],ref state))return null;
        }
        else state=WithInventory(state,inv);
        var next=CommitCharacterState(row,state);
        return next==null ? null : new(next,ack.ToArray());
    }
}

public sealed partial class GameServer
{
    private async Task EpicMachineInfoAsync(Stream stream,GameSession s)
    {
        if(s.Selected is {Level:>=55} row && row.StateJson.Contains("\"epic_production\"",StringComparison.Ordinal)
           && EpicProductionCN.Read(row,DateTimeOffset.UtcNow) is {} m)
            await SendAsync(stream,s,0,1346,EpicProductionCN.Snapshot(row,m),"production-state1346");
    }

    private async Task EpicMachineAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        var old=s.Selected;
        var seq=s.EpicMachineSeq;
        s.EpicMachineSeq=null;
        var seen=s.EpicMachineOpens;
        while(seen.TryPeek(out var prior) && s.EpicMachineFrame-prior.Frame>ushort.MaxValue)
            seen.Dequeue();
        if(old==null || !CurrentPlayer(s) || s.Phase!="Town" ||
           (seq.HasValue && seen.Any(x=>x.Char==old.Id && x.Op==op && x.Seq==seq.Value && x.Data.AsSpan().SequenceEqual(body))) ||
           EpicProductionCN.Decode(op,body) is not {} rows || rows.Any(x=>!SupplySlotAvailable(s,x.Slot)) ||
           _store.EpicMachine(old,op,body,DateTimeOffset.UtcNow,Random.Shared) is not {} result)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(3),"production-denied");
            return;
        }
        if(seq.HasValue){
            if(seen.Count>=32)seen.Dequeue();
            seen.Enqueue((old.Id,op,seq.Value,s.EpicMachineFrame,body.ToArray()));
        }
        ApplyTicketRow(s,result.Row);
        await SendCraftChangesAsync(stream,s,old);
        await SendAsync(stream,s,1,op,result.Ack,"production-ok");
        if(op==1411 && BitConverter.ToInt32(result.Ack,1)==EpicProductionCN.MaxPoints)
            await EpicMachineInfoAsync(stream,s);
        if(op!=1409 && s.AcceptedQuests.Any(q=>q is >=10023 and <=10026))
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"production-quests561");
    }
}
