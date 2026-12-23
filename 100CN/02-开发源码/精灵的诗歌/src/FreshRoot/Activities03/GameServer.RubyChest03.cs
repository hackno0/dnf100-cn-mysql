#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // The NPC has two different roles. Only its original town shop sends
    // C21. Never treat an unknown chest-window message as a purchase.
    private const uint RubyTownShop03=400000201;
    private sealed record RubySale03(int Viewer,string Week,uint Grade,uint Quantity,long At,int Slot,long Count);
    private readonly ConditionalWeakTable<GameSession,RubySale03> _rubySales03=new();

    private async Task TakeRubyByGrade03Async(Stream stream,GameSession s,byte[] body)
    {
        uint grade=BitConverter.ToUInt32(body,0), qty=BitConverter.ToUInt32(body,4);
        Task Reject() => SendActivitySale03Async(stream,s,false,grade,-1,0,"ruby-chest");
        if (BitConverter.ToUInt32(body,12)!=385 || s.Town!=42 || s.Area!=0 ||
            s.SpecialRunKind!=0 || s.Selected is not {} row || row.AccountId!=s.Account ||
            grade is not (>=10312271 and <=10312274 or 10319994 or 10319996) || qty is <1 or >5 ||
            !CharStore.RubyUnlocked03(row) || !ModCatalog.HasRepair("ruby-chests-v1") ||
            _store.RubyOfferFor03(row) is not {} offer)
        {
            await Reject();
            return;
        }
        // No sequence number on C21. Collapse immediate retransmissions,
        // including the one after the fifth box. Do not replay stale bag data.
        var before=CharStore.GetInventory(row);
        if (_rubySales03.TryGetValue(s,out var last) && last.Viewer==row.Id &&
            last.Week==offer.Week && last.Grade==grade && last.Quantity==qty &&
            Environment.TickCount64-last.At<1500)
        {
            bool unchanged=before.Contains((last.Slot,(long)grade,last.Count));
            await SendActivitySale03Async(stream,s,unchanged,grade,last.Slot,last.Count,"ruby-repeat");
            return;
        }
        // Identical grades are fungible. Resolve against this week's server
        // snapshot in acquisition order. No client-supplied floor or price.
        int[] slots=Enumerable.Range(0,offer.Earned.Length)
            .Where(i=>offer.Available(i) && offer.Earned[i].Item==grade).Take((int)qty).ToArray();
        if (slots.Length!=qty || qty>offer.Remaining ||
            _store.ClaimRuby03(row,offer,slots) is not {} after)
        {
            await Reject();
            return;
        }
        ApplyTicketRow(s,after);
        var gains=CharStore.GetInventory(after).Where(i=>i.ItemId==grade && !before.Contains(i)).ToArray();
        var first=gains[0]; // ClaimRuby03 saves only after every PlaceInBag succeeded.
        _rubySales03.Remove(s);
        _rubySales03.Add(s,new(row.Id,offer.Week,grade,qty,Environment.TickCount64,first.Slot,first.Count));
        await SendActivitySale03Async(stream,s,true,grade,first.Slot,first.Count,"ruby-chest");
        if (gains.Length>1) await SendQuestInventoryChangesAsync(stream,s,row,after);
        await PublishRubyWindowAsync(stream,s);
        await PublishBagReceiptAsync(stream,s,"红玉匣",row,after,RubyBoxName);
    }
}
