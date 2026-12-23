#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CN100 runesystem.etc and the client's skill rows. A conversion updates a single copy,
    // so its original slot and socket order are never taken from another stone of the same ID.
    internal StoneMove? ChangeRune(CharRow row,ushort op,byte[] body)
    {
        if(PostgresUp || body.Length!=(op switch {1766=>21,1818=>21,1819=>19,1820=>24,_=>-1}))return null;
        int slot=op==1766 ? BitConverter.ToInt32(body,17) : BitConverter.ToUInt16(body,op==1820?14:13);
        var bag=GetTalismanItems(row);
        if(slot is <0 or >=320 || bag.Select(x=>x.Slot).Distinct().Count()!=bag.Count ||
           bag.FirstOrDefault(x=>x.Slot==slot) is not {} old ||
           RuneBook.Find(old.Item) is not {} source || !InCompoundBag(old,source) || !source.CanWear(row) ||
           (op!=1766 && BitConverter.ToUInt32(body,op==1820?16:15)!=old.Item))return null;
        if(source.Family>0 && (old.Sockets is not {Length:3} || old.Sockets.Any(c=>c is <1 or >5) ||
           old.Sockets.Distinct().Count()!=3))return null;
        var costs=new List<(uint,int,long,long)>();
        TalismanItem result;
        if(op is 1819 or 1820)
        {
            if(row.Level<100 || (op==1819 ? source.Family!=1 : source.Family!=0 || body[13]!=0) ||
               RuneBook.UpgradeOf(source) is not {} upgrade ||
               (op==1820 && BitConverter.ToUInt32(body,20)!=upgrade.Item) ||
               !PlanLandMaterial(row,10317419,op==1819?200:100,costs) ||
               !PlanLandMaterial(row,10312876,50,costs))return null;
            result=old with { Item=upgrade.Item };
        }
        else
        {
            // C1766 is Monica's original recipe. C1818 consumes one change-rune-type tool.
            if(source.Family==0 || source.Rarity is not (2 or 3) || (op==1766 && source.Family!=1))return null;
            int material=op==1766 ? 490014022 : 10317421;
            int location=op==1766 ? BitConverter.ToInt32(body,13) : BitConverter.ToUInt16(body,19);
            if(!AllowedBagPosition(row,material,location))return null;
            costs.Add((0,location,material,op==1766?source.Rarity-1:1));
            if(NewStone([],old.Item,false) is not {} draw)return null;
            result=old with { Sockets=draw.Sockets };
        }
        if(PrepareBagRemoval(row,costs,out var inventory) is not {} root)return null;
        bag[bag.IndexOf(old)]=result;
        root["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
        string state=WithInventory(root.ToJsonString(),inventory);
        var check=row with {StateJson=state};
        if(!GetInventory(check).OrderBy(v=>v.Slot).SequenceEqual(inventory.OrderBy(v=>v.Slot)) ||
           !SameRune(GetTalismanItems(check).FirstOrDefault(x=>x.Slot==slot),result))return null;
        var saved=CommitCharacterState(row,state);
        return saved==null?null:new(saved,slot,result.Item);
    }
}

public sealed partial class GameServer
{
    private async Task HandleRuneWorkshopAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        var ready=CurrentPlayer(s) && s.Phase=="Town" && s.SpecialRunKind==0 &&
            (op is not (1819 or 1820) || (s.Town,s.Area) is (92,0) or (93,1));
        int key=-2000000000-op;
        bool reroll=op is 1766 or 1818;
        if(reroll && s.PotionReadyAt.TryGetValue(key,out var next) && next>Environment.TickCount64)ready=false;
        var result=ready ? _store.ChangeRune(s.Selected!,op,body) : null;
        if(result==null)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(20),"rune-workshop-rejected");
            if(CurrentPlayer(s))await ActivityFeedbackAsync(stream,s,op switch {
                1819=>"请在流放者山脉商人处放入本职业的魔界大战神器护石，准备黑夜残息 200 个和堇青石 50 个。",
                1820=>"请在流放者山脉商人处放入本职业的稀有符文，准备黑夜残息 100 个和堇青石 50 个。",
                1766=>"重锻未执行。请放入本职业的魔界大战护石，稀有需 1 个不稳定的护石碎片，神器需 2 个。",
                _=>"重调未执行。请核对本职业护石与重调器的背包位置。"
            });
            return;
        }
        ApplyTicketRow(s,result.Row);
        if(reroll)s.PotionReadyAt[key]=Environment.TickCount64+1000;
        await SendAsync(stream,s,0,13,TalismanInventory(result.Row),"rune-workshop46");
        await SendItemMain13Async(stream,s);
        var ack=new List<byte>{1};
        // F94A98 reads three DWORDs. F93C30 has no payload. Both upgrade forms
        // consume a slot and item ID after inspecting the updated list 46.
        if(op==1766){Wire.PutU32(ack,result.Item);Wire.PutU32(ack,(uint)result.Destination);Wire.PutU32(ack,0);}
        else if(op!=1818){Wire.PutU16(ack,(ushort)result.Destination);Wire.PutU32(ack,result.Item);}
        await SendAsync(stream,s,1,op,ack.ToArray(),"rune-workshop-ok");
        if(reroll)s.PotionReadyAt[key]=Environment.TickCount64+1000;
    }
}
