#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

// [equip index info] is sorted in groups of three in the event data.
// The inventory item and combat equipment IDs are distinct.
internal static class DestinyRelics
{
    internal const int First=490023189,Last=490023212,FirstEffect=400311032;
    internal const int Size=Last-First+1;
    internal static bool Token(long item) => item is >=First and <=Last;
    internal static bool Effect(int item) => item>=FirstEffect && item<FirstEffect+Size;
    internal static int Flag(long token) => 1<<((int)token-First);
    internal static bool Owned(FestivalMaterials held,int effect) =>
        Effect(effect) && held.Count(First+effect-FirstEffect)>0;

    internal static int Draw(FestivalMaterials held)
    {
        var eligible=Enumerable.Range(First,Size).Where(item=>held.Count(item)==0).ToArray();
        return eligible.Length==0 ? 0 : eligible[RandomNumberGenerator.GetInt32(eligible.Length)];
    }
}

public sealed partial class GameServer
{
    private sealed partial record DestinyBook
    {
        public int[] Relics { get; init; }=new int[3];
    }

    private int[] ValidRelics(DestinyBook book,string account)
    {
        var held=_store.AdventureMaterials(account).Festival;
        var items=new int[3];
        if (book.Relics is not { Length:3 }) return items;
        for (int slot=0;slot<3;++slot)
        {
            int id=book.Relics[slot];
            if (DestinyRelics.Owned(held,id) && !items.Contains(id)) items[slot]=id;
        }
        return items;
    }

    private async Task WearDestinyAsync(Stream stream,GameSession s,byte[] body)
    {
        int item=body.Length==8 ? BitConverter.ToInt32(body,0) : -1;
        int slot=body.Length==8 ? BitConverter.ToInt32(body,4) : -1;
        bool ok=slot is >=0 and <3 && (item==0 || DestinyRelics.Effect(item)) &&
            AtDestinyGate(s) && await FestivalOperationAsync(stream,s,DestinyCN.Event,(row,old,day)=>
            {
                if (!AtDestinyGate(s) || old.Destiny==null) return null;
                var held=_store.AdventureMaterials(row.AccountId).Festival;
                var worn=ValidRelics(old.Destiny,row.AccountId);
                if (item!=0 && (!DestinyRelics.Owned(held,item) ||
                    worn[slot]!=item && worn.Contains(item))) return null;
                worn[slot]=item;
                return new(old with { Destiny=old.Destiny with {Relics=worn} },null,[]);
            });
        if (ok) DestinyFor(s).Pending=null;
        await PublishDestinyAsync(stream,s);
        await SendAsync(stream,s,1,1895,ok?Packets.Ack():Packets.Fail(20),
            ok?"destiny-relic1895":"destiny-no-relic1895");
    }

    private sealed partial class DestinyTrip
    {
        // The 77,000-point route has one random boss with one relic. Lesser
        // scores have no known exact threshold in this version.
        public int RelicBoss=-1;
        public int FoundRelic;
        public bool MoreGrace;
    }
}
