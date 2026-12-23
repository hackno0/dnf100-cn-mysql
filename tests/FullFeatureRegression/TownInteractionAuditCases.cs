using System.Collections.Concurrent;
using FreshRoot;

internal static class TownInteractionAuditCases
{
    private sealed class DisconnectedStream:MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> value,CancellationToken token=default)
            =>ValueTask.FromException(new IOException("synthetic scene viewer disconnected"));
    }
    internal static void Run(CharStore store,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,
        Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];var players=new List<GameSession>();
        for(int n=0;n<6;n++) {
            string account="townfx"+n+suffix;store.CreateAccount(account,"synthetic-town-interaction-only");
            var role=store.CreateCharacter(account,"烟"+n+suffix,0,0,0)!;
            var player=new GameSession{Authed=true,Account=account,Selected=role,Stream=new MemoryStream(),Phase="Town",Town=39,Area=0,GamePort=10019};
            players.Add(player);online.TryAdd(role.Id,player);
        }
        var sender=players[0];var visible=players[1];var unseen=players[2];var elsewhere=players[3];var channel=players[4];var failed=players[5];
        foreach(var viewer in new[]{visible,elsewhere,channel,failed})viewer.KnownTownActors.TryAdd(sender.Selected!.Id,0);
        elsewhere.Area=1;channel.GamePort=20000;
        const uint item=10002625;
        var added=store.AddInventoryItem(sender.Account!,sender.Selected!.Id,item,5);sender.Selected=added.Row!;int slot=added.Slot;
        byte[] request=[..BitConverter.GetBytes(item),..BitConverter.GetBytes((ushort)slot)];
        void Clear(){foreach(var player in players)if(player.Stream is MemoryStream {CanWrite:true} stream)stream.SetLength(0);}
        long Held(long template=item)=>CharStore.GetInventory(sender.Selected!).Where(entry=>entry.ItemId==template).Sum(entry=>entry.Count);
        void Send(byte[] body)=>dispatch(sender,251,body).GetAwaiter().GetResult();
        try
        {
            test("one original town firework is visible only to the player's actual scene viewers",()=>{
                long before=Held();Clear();Send(request);
                check(frames(sender).Single(frame=>frame.Class==1&&frame.Op==251).Body[0]==1&&Held()==before-1,
                    "native firework accepts one real copy and consumes exactly one");
                var own=frames(sender).Single(frame=>frame.Class==0&&frame.Op==219).Body;
                check(own.Length==7&&BitConverter.ToUInt16(own)==sender.Selected!.Id&&BitConverter.ToUInt32(own,2)==item&&own[6]==0,
                    "effect payload uses the authenticated actor and actual original item");
                check(frames(visible).Count(frame=>frame.Class==0&&frame.Op==219&&frame.Body.SequenceEqual(own))==1,
                    "one same-scene player with this visible actor receives the same native firework");
                check(new[]{unseen,elsewhere,channel}.All(player=>!frames(player).Any(frame=>frame.Op==219)),
                    "unseen actors and different area or channel receive no firework");
            });
            test("each other original pure town-effect item keeps its native item identity and one-copy debit",()=>{
                foreach(uint template in new uint[]{2680401,2680415,7576,10000113,10000114}) {
                    var supply=store.AddInventoryItem(sender.Account!,sender.Selected!.Id,template,1);sender.Selected=supply.Row!;Clear();long before=Held(template);
                    Send([..BitConverter.GetBytes(template),..BitConverter.GetBytes((ushort)supply.Slot)]);
                    check(frames(sender).Single(frame=>frame.Class==1&&frame.Op==251).Body[0]==1&&Held(template)==before-1,
                        $"original town-effect item {template} consumes one exact copy");
                    check(frames(visible).Count(frame=>frame.Class==0&&frame.Op==219&&BitConverter.ToUInt32(frame.Body,2)==template)==1,
                        $"original town-effect item {template} reaches its actual scene viewer");
                }
            });
            test("denied firework requests preserve the item and publish no scene effect",()=>{
                Clear();long before=Held();sender.PotionReadyAt[(int)item]=Environment.TickCount64+10000;Send(request);
                check(frames(sender).Single(frame=>frame.Class==1&&frame.Op==251).Body[0]==0&&Held()==before,
                    "active item cooldown is acknowledged without another copy consumed");
                check(players.All(player=>!frames(player).Any(frame=>frame.Op==219)),"cooldown rejection emits no scene firework");
                Clear();sender.PotionReadyAt.Remove((int)item);sender.Phase="Dungeon";
                try{Send(request);}finally{sender.Phase="Town";}
                check(Held()==before&&players.All(player=>!frames(player).Any(frame=>frame.Op==219)),
                    "a dungeon request preserves the same copy and cannot generate a town display");
            });
            test("a disconnected firework viewer cannot break another viewer or the source inventory refresh",()=>{
                Clear();sender.PotionReadyAt.Remove((int)item);failed.Stream=new DisconnectedStream();long before=Held();Send(request);
                check(failed.TransportFailed,"only the disconnected scene viewer is marked as a failed transport");
                check(!sender.TransportFailed&&Held()==before-1&&frames(sender).Any(frame=>frame.Class==0&&frame.Op==14),
                    "the actual source connection retains its committed copy count and native item refresh");
                check(frames(visible).Count(frame=>frame.Class==0&&frame.Op==219)==1,"the healthy scene viewer still receives exactly one firework");
            });
            test("fireworks inside one account's Seria room do not appear in another account's room",()=>{
                Clear();sender.PotionReadyAt.Remove((int)item);sender.Town=visible.Town=38;sender.Area=visible.Area=1;
                long before=Held();Send(request);
                check(Held()==before-1&&frames(sender).Count(frame=>frame.Class==0&&frame.Op==219)==1,
                    "original pure-effect item remains usable in its owner's permitted private room");
                check(!frames(visible).Any(frame=>frame.Op==219),"a stale known-actor entry cannot cross the private-room account boundary");
            });
        }
        finally{foreach(var player in players)online.TryRemove(player.Selected!.Id,out _);}
    }
}
