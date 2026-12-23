using System.Collections.Concurrent;
using System.Reflection;
using System.Net;
using FreshRoot;

internal static class ChannelAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,Action<string,Action> test,Action<bool,string> check)
    {
        test("channel directory counts authenticated native roles on their real endpoint",()=>{
            var table=ChannelTable.Load(Path.GetFullPath("tests/fixtures/channel_info.etc"),log,false);
            var server=new GameServer(cfg,store,log,null,table);
            var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(server)!;
            var first=table.Endpoints[0];var second=table.Endpoints.First(row=>row.Port!=first.Port);
            var roles=store.ListAllCharacters().Where(row=>row.AccountId.StartsWith("audit100",StringComparison.Ordinal)).Take(4).ToArray();
            var people=roles.Select((row,index)=>new GameSession{Authed=true,Account=row.AccountId,Selected=row,Stream=new MemoryStream(),Phase=index==0?"Dungeon":"Town",GamePort=index==2?second.Port:first.Port}).ToArray();
            foreach(var session in people)online.TryAdd(session.Selected!.Id,session);
            people[3].Authed=false;
            check(server.ChannelOnline(first.Def)==2&&server.ChannelOnline(second.Def)==1,"directory reports two and one real players instead of hardcoded zero");
            people[1].GamePort=second.Port;
            check(server.ChannelOnline(first.Def)==1&&server.ChannelOnline(second.Def)==2,"channel switch updates both endpoint counts");
            online.TryRemove(people[0].Selected!.Id,out _);
            check(server.ChannelOnline(first.Def)==0,"disconnected role no longer inflates directory presence");
            people[1].Stream=null;
            check(server.ChannelOnline(second.Def)==1,"retired stream and unconfirmed role are excluded");
        });
        test("local authentication respects isolated loopback binding and rejects public binding",()=>{
            bool rejected=false;
            try{_=new AuthHttpHost(store,log,new AuthPending(),IPAddress.Any);}catch(InvalidDataException){rejected=true;}
            check(rejected,"unencrypted local-auth listener cannot be configured on a public address");
            // 127.0.0.2 belongs to the live GUI audit fixture. Keep this
            // short native listener on its own labelled loopback address.
            var address=IPAddress.Parse("127.0.0.4");
            var local=new AuthHttpHost(store,log,new AuthPending(),address);
            using var cancel=new CancellationTokenSource();var task=local.RunAsync(cancel.Token);
            try {
                using var socket=new System.Net.Sockets.TcpClient();socket.Connect(address,AuthHttpHost.Port);
                check(socket.Connected,"auth listener binds the same independent address as its native service");
            }finally{cancel.Cancel();local.Stop();try{task.GetAwaiter().GetResult();}catch(OperationCanceledException){}}
        });
    }
}
