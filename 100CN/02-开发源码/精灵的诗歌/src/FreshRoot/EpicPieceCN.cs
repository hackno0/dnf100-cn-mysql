#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 305B340 reads a reset flag and absolute (piece item ID, quantity) pairs.
    // A full snapshot also clears a previous character's displayed collection.
    internal byte[] EpicPieceList(string account)
    {
        lock(_gate)
        {
            var data=_file.AdventureAccounts.GetValueOrDefault(account)?.EpicPieces;
            var rows=data?.Where(x=>x.Value>0).OrderBy(x=>x.Key).ToArray() ?? [];
            var response=new List<byte>(5+8*rows.Length){0};
            Wire.PutU32(response,(uint)rows.Length);
            foreach(var part in rows)
            {
                Wire.PutU32(response,part.Key);
                Wire.PutU32(response,(uint)Math.Min(int.MaxValue,part.Value));
            }
            return response.ToArray();
        }
    }

    internal CharRow? MakeCatalogEpic(CharRow row,uint equipment)
    {
        var recipe=EpicPieceCN.For(equipment);
        uint material=recipe.Piece;
        if(material==0 || PostgresUp)return null;
        lock(_gate)
        {
            // Each recipe costs 1,000 matching fragments and two individually
            // specified soul amounts. Finish all checks before committing either inventory.
            var data=AdventureData(row.AccountId);
            long count=data.EpicPieces?.GetValueOrDefault(material) ?? 0;
            if(count<1000)return null;
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            var bag=GetInventory(row);
            bool Spend(uint id,int amount)
            {
                int slot=FixedCubeSlot(id);
                if(!CraftBagRow(row,root,bag,slot,id) || !ConsumeCraft(bag,slot,id,amount))return false;
                return bag.Any(i=>i.Slot==slot) || ClearBagPosition(root,row,slot,false);
            }
            if(!Spend(10099775,recipe.Legendary) || !Spend(10158124,recipe.Epic) ||
                !PlaceInBag(row,bag,equipment,1,out _,gear:true))return null;
            var state=WriteReceivedItems(row,root.ToJsonString(),bag);
            if(state==null)return null;
            var next=new Dictionary<uint,long>(data.EpicPieces!);
            if(count==1000)next.Remove(material);
            else next[material]=count-1000;
            return CommitTeamAndCharacter(row,data with {EpicPieces=next},state,row.Level);
        }
    }
}

public sealed partial class GameServer
{
    private async Task SendEpicPieceListAsync(Stream stream,GameSession s)
    {
        if(!_store.PostgresUp && s.Selected is {} row && s.Account==row.AccountId)
            await SendAsync(stream,s,0,1140,_store.EpicPieceList(row.AccountId),"epic-catalog1140");
    }

    // 2504D29 -> 23F2110 sends only the output equipment ID. 300DF20
    // consumes the standard command status, with no extra success payload.
    private async Task MakeCatalogEpicAsync(Stream stream,GameSession s,byte[] body)
    {
        var prior=s.Selected;
        var seq=s.EpicMachineSeq;
        s.EpicMachineSeq=null;
        var seen=s.EpicMachineOpens;
        while(seen.TryPeek(out var first) && s.EpicMachineFrame-first.Frame>ushort.MaxValue)
            seen.Dequeue();
        if(prior==null || !CurrentPlayer(s) || s.Phase!="Town" || body.Length!=4 ||
           (seq.HasValue && seen.Any(x=>x.Char==prior.Id && x.Op==780 && x.Seq==seq.Value)) ||
           _store.MakeCatalogEpic(prior,BitConverter.ToUInt32(body)) is not {} made)
        {
            await SendAsync(stream,s,1,780,Packets.Fail(3),"epic-catalog-denied780");
            return;
        }
        if(seq.HasValue)
        {
            if(seen.Count>=32)seen.Dequeue();
            seen.Enqueue((prior.Id,780,seq.Value,s.EpicMachineFrame,body.ToArray()));
        }
        ApplyTicketRow(s,made);
        await SendCraftChangesAsync(stream,s,prior);
        await SendEpicPieceListAsync(stream,s);
        await SendAsync(stream,s,1,780,new byte[]{1},"epic-catalog-made780");
    }
}

