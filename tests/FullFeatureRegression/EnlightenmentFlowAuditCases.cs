using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class EnlightenmentFlowAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,
        Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];var created=new List<GameSession>();
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        GameSession Role(string label) {
            string account="scroll"+label+suffix;store.CreateAccount(account,"synthetic-enlightenment-flow-only");
            var row=store.CreateCharacter(account,"卷"+label+suffix,0,0,1)!;row=store.SetLevel(account,row.Id,100)!;
            var state=JsonNode.Parse(row.StateJson)!.AsObject();state["grow_type"]=33;state["completed_quests"]=new JsonArray(12301);state["accepted_quests"]=new JsonArray(12313);
            row=(CharRow)commit.Invoke(store,[row,state.ToJsonString()])!;
            var player=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=38,Area=0,GamePort=10019};
            player.AcceptedQuests.Add(12313);online.TryAdd(row.Id,player);created.Add(player);return player;
        }
        static byte[] Meet()=>[33,0,..BitConverter.GetBytes((ushort)12313),0,0];
        static byte[] Finish()=>[34,0,..BitConverter.GetBytes((ushort)12313),255,255,1,0,255,255];
        void Send(GameSession player,ushort op,byte[] body){((MemoryStream)player.Stream!).SetLength(0);dispatch(player,op,body).GetAwaiter().GetResult();}
        bool Ack(GameSession player,ushort op)=>frames(player).Last(frame=>frame.Class==1&&frame.Op==op).Body[0]==1;
        long Scrolls(CharRow row)=>CharStore.GetInventory(row).Where(item=>item.ItemId==CharStore.EnlightenmentItem).Sum(item=>item.Count);
        void Scene(GameSession player) {player.Phase="Dungeon";player.DungeonId=EnlightenmentScene.Dungeon;player.MapId=EnlightenmentScene.Map;player.Op31Sent=false;player.SettlementStarted=false;}
        static byte[] Terminal(){var body=new byte[74];BitConverter.GetBytes(402u).CopyTo(body,0);body[4]=body[5]=255;body[68]=7;return body;}
        void CompleteScene(GameSession player) {
            Scene(player);Send(player,39,Terminal());
            check(CharStore.EnlightenmentReady(player.Selected!)&&frames(player).Any(frame=>frame.Class==0&&frame.Op==31),
                "the original memory-scene terminal records the real ready receipt and completion notice");
        }
        var database=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;
        void Fault(string sql){var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+database})start.ArgumentList.Add(part);
            using var child=Process.Start(start)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
            if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned enlightenment-flow fault setup failed");}
        try
        {
            test("an unrelated town conversation cannot replace the actual enlightenment memory scene",()=>{
                var player=Role("a");var before=player.Selected!;Send(player,33,Meet());
                check(!Ack(player,33)&&!CharStore.EnlightenmentReady(player.Selected!),"Elvengard has no memory-scene NPC and cannot manufacture its ready receipt");
                check(store.FindCharacter(before.Id)!.StateJson==before.StateJson,"unvisited scene keeps the exact accepted quest and original SP ledger");
                Send(player,34,Finish());check(!Ack(player,34)&&Scrolls(player.Selected!)==0&&!CharStore.GetCompletedQuests(player.Selected!).Contains(6413u),
                    "unvisited scene grants neither a scroll nor the legacy awakening discount flag");
            });
            test("the original memory-scene terminal permits one correct scroll hand-in",()=>{
                var player=Role("b");Scene(player);Send(player,33,Meet());check(!Ack(player,33),"being in the room before its terminal cannot precomplete the conversation");
                CompleteScene(player);Send(player,33,Meet());check(Ack(player,33),"actual completed scene permits the native NPC confirmation");
                Send(player,34,Finish());var saved=player.Selected!;
                check(Ack(player,34)&&Scrolls(saved)==1&&new uint[]{12313,6413}.All(CharStore.GetCompletedQuests(saved).Contains),
                    "one actual hand-in grants one original quest-bag scroll and both native completion flags");
                check(!CharStore.GetAcceptedQuests(saved).Contains(12313u)&&new CharStore(cfg,log,output).FindCharacter(saved.Id)!.StateJson==saved.StateJson,
                    "completed memory quest leaves the active list and persists its exact reward once");
                Send(player,34,Finish());check(!Ack(player,34)&&store.FindCharacter(saved.Id)!.StateJson==saved.StateJson,"repeated hand-in cannot grant another scroll or reprice SP twice");
            });
            test("a persisted actual memory receipt remains claimable after returning to town and reconnecting",()=>{
                var player=Role("c");CompleteScene(player);var saved=new CharStore(cfg,log,output).FindCharacter(player.Selected!.Id)!;
                var restored=new GameSession{Authed=true,Account=player.Account,Selected=saved,Stream=new MemoryStream(),Phase="Town",Town=11,Area=0,GamePort=10019};
                restored.AcceptedQuests.Add(12313);online[saved.Id]=restored;created.Add(restored);
                Send(restored,33,Meet());check(Ack(restored,33),"the real saved receipt supports a native town retry after reconnection");
                Send(restored,34,Finish());check(Ack(restored,34)&&Scrolls(restored.Selected!)==1,"the restored native receipt gives its one original scroll");
            });
            test("failed scroll persistence retains the actual scene receipt for a single recovered retry",()=>{
                var player=Role("d");CompleteScene(player);player.Phase="Town";var before=player.Selected!;
                Fault("CREATE TRIGGER audit_scroll_flow_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic memory scroll failure';");
                try{Send(player,34,Finish());check(!Ack(player,34)&&store.FindCharacter(before.Id)!.StateJson==before.StateJson&&CharStore.EnlightenmentReady(player.Selected!),
                    "SQL rejection keeps the real scene receipt quest scroll and SP state unchanged");}
                finally{Fault("DROP TRIGGER IF EXISTS audit_scroll_flow_reject;");}
                Send(player,34,Finish());check(Ack(player,34)&&Scrolls(player.Selected!)==1,"the same real scene retries exactly one scroll after SQL recovery");
            });
            test("failed memory-terminal persistence remains unacknowledged until its original report can retry",()=>{
                var player=Role("e");Scene(player);var before=player.Selected!;
                Fault("CREATE TRIGGER audit_scroll_terminal_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic memory terminal failure';");
                try {
                    Send(player,39,Terminal());
                    check(!CharStore.EnlightenmentReady(player.Selected!)&&!player.Op31Sent&&store.FindCharacter(before.Id)!.StateJson==before.StateJson,
                        "failed original terminal does not publish a ready flag or consume the accepted quest");
                    check(!frames(player).Any(frame=>frame.Class==0&&frame.Op is 31 or 38),"failed terminal sends no success or scene-clear acknowledgement");
                }finally{Fault("DROP TRIGGER IF EXISTS audit_scroll_terminal_reject;");}
                Send(player,39,Terminal());
                check(CharStore.EnlightenmentReady(player.Selected!)&&frames(player).Count(frame=>frame.Class==0&&frame.Op==31)==1,
                    "the unchanged original terminal report retries one durable scene receipt after recovery");
                Send(player,34,Finish());check(Ack(player,34)&&Scrolls(player.Selected!)==1,
                    "the recovered real terminal remains sufficient for its one original scroll");
            });
        }
        finally{foreach(var player in created)online.TryRemove(player.Selected!.Id,out _);}
    }
}
