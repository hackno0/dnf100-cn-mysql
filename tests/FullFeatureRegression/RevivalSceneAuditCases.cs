using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using FreshRoot;
using MySqlConnector;

internal static class RevivalSceneAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];var players=new List<GameSession>();
        var parties=(PartyHub)typeof(GameServer).GetField("_parties",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(game)!;
        uint party=0;
        for(int n=0;n<2;n++) {
            string account="revscene"+n+suffix;store.CreateAccount(account,"synthetic-revival-scene-only");
            var role=store.CreateCharacter(account,"复"+n+suffix,0,0,0)!;role=store.AddInventoryItem(account,role.Id,1,10).Row!;
            party=parties.Join(party,account,(uint)role.Id).PartyId;
            var player=new GameSession{Authed=true,Account=account,Selected=role,Stream=new MemoryStream(),Phase="Dungeon",PartyId=party,
                GamePort=10019,DungeonId=3,MapId=76121,Room=0,DungeonEnteredAt=DateTimeOffset.UtcNow};
            players.Add(player);online.TryAdd(role.Id,player);
        }
        var payer=players[0];var target=players[1];
        long Coins()=>CharStore.GetInventory(payer.Selected!).Where(item=>item.ItemId==1).Sum(item=>item.Count);
        CharRow Reopen()=>new CharStore(cfg,log,output).FindCharacter(payer.Selected!.Id)!;
        void Clear(){foreach(var player in players)((MemoryStream)player.Stream!).SetLength(0);}
        Task Rescue(GameSession rescued)=>dispatch(payer,41,BitConverter.GetBytes((ushort)rescued.Selected!.Id));
        var database=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;
        void Fault(string sql) {
            var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+database})start.ArgumentList.Add(part);
            using var child=Process.Start(start)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
            if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned revival-scene SQL fault setup failed");
        }
        try
        {
            test("native rescue cannot debit a coin for a teammate in another instance room of the same map",()=>{
                target.PlayerDead=true;target.Room=1;var before=payer.Selected!;long coins=Coins();Clear();Rescue(target).GetAwaiter().GetResult();
                check(frames(payer).Single(frame=>frame.Class==1&&frame.Op==41).Body[0]==0,
                    "same map template does not authorize a rescue across different actual rooms");
                check(target.PlayerDead&&Coins()==coins&&Reopen().StateJson==before.StateJson,
                    "invisible-room rescue preserves the fallen state and durable payer assets");
                check(players.All(player=>!frames(player).Any(frame=>frame.Class==0&&frame.Op==32)),"denied rescue publishes no restored player life");
            });
            test("one real same-room rescue debits once and repeated or competing clicks do not",()=>{
                target.Room=payer.Room;target.PlayerDead=true;long coins=Coins();Clear();
                using var start=new ManualResetEventSlim(false);
                var pending=Enumerable.Range(0,2).Select(ordinal=>Task.Run(async()=>{start.Wait();await Rescue(target);})).ToArray();
                start.Set();Task.WhenAll(pending).GetAwaiter().GetResult();
                var replies=frames(payer).Where(frame=>frame.Class==1&&frame.Op==41).ToArray();
                check(replies.Count(frame=>frame.Body[0]==1)==1&&replies.Count(frame=>frame.Body[0]==0)==1,
                    "only one competing click rescues the same fallen player");
                check(!target.PlayerDead&&Coins()==coins-1&&Reopen().StateJson==payer.Selected!.StateJson,
                    "one exact coin debit and rescue are retained after MySQL reopen");
                Clear();Rescue(target).GetAwaiter().GetResult();
                check(Coins()==coins-1&&frames(payer).Single(frame=>frame.Class==1&&frame.Op==41).Body[0]==0,
                    "a repeated click on an already living teammate spends no coin");
            });
            test("failed rescue persistence preserves death and the coin until one recovered retry",()=>{
                target.PlayerDead=true;var before=payer.Selected!;long coins=Coins();Clear();
                Fault("CREATE TRIGGER audit_revival_scene_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic rescue failure';");
                try {
                    Rescue(target).GetAwaiter().GetResult();
                    check(target.PlayerDead&&Coins()==coins&&Reopen().StateJson==before.StateJson,
                        "SQL failure preserves both the fallen teammate and every payer asset");
                    check(frames(payer).Single(frame=>frame.Class==1&&frame.Op==41).Body[0]==0,"SQL-rejected rescue returns native failure");
                }finally{Fault("DROP TRIGGER IF EXISTS audit_revival_scene_reject;");}
                Clear();Rescue(target).GetAwaiter().GetResult();
                check(!target.PlayerDead&&Coins()==coins-1,"same valid rescue retries one charge after persistence recovers");
            });
            test("the scene gate preserves a player's normal self-revival",()=>{
                payer.PlayerDead=true;payer.Room=7;long coins=Coins();Clear();Rescue(payer).GetAwaiter().GetResult();
                check(!payer.PlayerDead&&Coins()==coins-1&&frames(payer).Single(frame=>frame.Class==1&&frame.Op==41).Body[0]==1,
                    "a fallen player can still spend its own coin in its actual current room");
            });
        }
        finally{foreach(var player in players){online.TryRemove(player.Selected!.Id,out _);parties.Leave(party,player.Account!);}}
    }
}
