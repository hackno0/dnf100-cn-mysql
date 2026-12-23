using System.Collections.Concurrent;
using System.Reflection;
using System.Net;
using System.Net.Sockets;
using System.Buffers.Binary;
using FreshRoot;

internal static class RelayAuditCases
{
    internal static void Run(CharStore store,GameServer game,ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];var hub=(PartyHub)typeof(GameServer).GetField("_parties",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(game)!;
        var authorize=typeof(GameServer).GetMethod("RelayMembers",BindingFlags.Instance|BindingFlags.NonPublic)!;
        GameSession Role(int id)
        {
            string account="relay"+id+suffix;store.CreateAccount(account,"synthetic-relay-context");var row=store.CreateCharacter(account,"继"+id+suffix,0,0,0)!;
            var player=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",GamePort=10019,Peer=1000+id,RemoteAddress="127.0.0.1"};online.TryAdd(row.Id,player);return player;
        }
        var a=Role(0);var b=Role(1);var c=Role(2);a.PartyId=hub.Join(0,a.Account!,(uint)a.Selected!.Id).PartyId;b.PartyId=hub.Join(a.PartyId,b.Account!,(uint)b.Selected!.Id).PartyId;
        bool May(GameSession from,GameSession to)=>(bool)authorize.Invoke(game,[from,to])!;
        test("native relay accepts only actual same-party owners on the same channel",()=>
        {
            check(May(a,b),"party's original town peer control may connect");check(!May(a,a)&&!May(a,c),"self and nonmember cannot receive another party's relay");
            b.GamePort=20000;check(!May(a,b),"channel change retires an earlier relay relationship");b.GamePort=10019;
        });
        test("native relay does not deliver battle payloads across rooms or into a returned town",()=>
        {
            a.Phase=b.Phase="Dungeon";a.DungeonId=b.DungeonId=3;a.MapId=58551;b.MapId=58552;
            check(!May(a,b),"same dungeon id alone cannot authorize traffic to another active room");
            b.MapId=a.MapId;check(May(a,b),"actual live peers in the same battle room retain relay delivery");
            b.Phase="DungeonSelect";check(May(a,b),"same-room native loading may retain its peer setup frames");
            b.Phase="Town";check(!May(a,b),"a member already returned to town cannot receive remaining battle traffic");
            a.Phase="Town";check(May(a,b),"both returned town clients may resume ordinary peer control");
        });
        test("native relay ownership is retired immediately with its original online session",()=>
        {
            online.TryRemove(b.Selected!.Id,out _);check(!May(a,b),"retired session cannot retain earlier relay rights");online.TryAdd(b.Selected.Id,b);
            b.TransportFailed=true;check(!May(a,b),"a failed native game connection also retires its peer relationship");
        });
        test("native relay receiver failure retires that receiver while source continues to another live member",()=>
        {
            b.TransportFailed=false;a.Phase=b.Phase=c.Phase="Town";a.DungeonId=b.DungeonId=c.DungeonId=0;a.MapId=b.MapId=c.MapId=0;
            c.PartyId=hub.Join(a.PartyId,c.Account!,(uint)c.Selected!.Id).PartyId;
            var clients=typeof(GameServer).GetField("_relayClients",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(game)!;
            var contains=clients.GetType().GetMethod("ContainsKey")!;
            bool Registered(int peer)=>(bool)contains.Invoke(clients,[(uint)peer])!;
            var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();using var stop=new CancellationTokenSource();var server=game.RunRelayAsync(listener,stop.Token);
            using var source=new TcpClient();using var healthy=new TcpClient();using var broken=new TcpClient();
            byte[] Frame(ushort kind,int from,int to,byte[] payload)
            {
                var bytes=new byte[13+payload.Length];BinaryPrimitives.WriteUInt16LittleEndian(bytes,kind);BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2),checked((ushort)bytes.Length));
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4),(uint)from);BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8),(uint)to);payload.CopyTo(bytes,13);return bytes;
            }
            try
            {
                source.Connect((IPEndPoint)listener.LocalEndpoint);healthy.Connect((IPEndPoint)listener.LocalEndpoint);
                source.GetStream().Write(Frame(0,a.Peer,a.Peer,[]));healthy.GetStream().Write(Frame(0,c.Peer,c.Peer,[]));
                check(SpinWait.SpinUntil(()=>Registered(a.Peer)&&Registered(c.Peer),TimeSpan.FromSeconds(2)),"two actual native relay sockets register with their live game identities");
                broken.Dispose();var connection=typeof(GameServer).GetNestedType("RelayConnection",BindingFlags.NonPublic)!;
                using var gate=new SemaphoreSlim(1,1);var value=Activator.CreateInstance(connection,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,[b,broken,gate],null)!;
                check((bool)clients.GetType().GetMethod("TryAdd")!.Invoke(clients,[(uint)b.Peer,value])!,"synthetic disconnected receiver is installed in its own original relay slot");
                source.GetStream().Write(Frame(1,a.Peer,b.Peer,[1,2,3]));var payload=new byte[]{11,22,33,44,55};source.GetStream().Write(Frame(1,a.Peer,c.Peer,payload));
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(3));var received=new byte[18];healthy.GetStream().ReadExactlyAsync(received,deadline.Token).AsTask().GetAwaiter().GetResult();
                check(received.AsSpan(13).SequenceEqual(payload)&&BinaryPrimitives.ReadUInt32LittleEndian(received.AsSpan(4))==a.Peer&&BinaryPrimitives.ReadUInt32LittleEndian(received.AsSpan(8))==c.Peer,"healthy sender forwards its next exact frame after another receiver fails");
                check(Registered(a.Peer)&&Registered(c.Peer)&&!Registered(b.Peer),"failed receiver alone is retired; both working relay connections remain registered");
            }
            finally{source.Dispose();healthy.Dispose();stop.Cancel();server.GetAwaiter().GetResult();listener.Stop();}
        });
        foreach(var player in new[]{a,b,c})online.TryRemove(player.Selected!.Id,out _);
    }
}
