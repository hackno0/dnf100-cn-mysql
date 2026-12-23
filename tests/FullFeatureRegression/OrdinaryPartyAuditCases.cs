using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using FreshRoot;
using MySqlConnector;

internal static class OrdinaryPartyAuditCases
{
    private sealed class BrokenOutput:MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken cancellationToken=default)=>
            ValueTask.FromException(new IOException("synthetic disconnected party member"));
    }
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];
        var parties=(PartyHub)typeof(GameServer).GetField("_parties",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(game)!;
        int ordinal=0;
        GameSession Role(string label) {
            label+=++ordinal;
            string account="ord"+label+suffix;store.CreateAccount(account,"synthetic-ordinary-party");var row=store.CreateCharacter(account,"普"+label+suffix,0,0,0)!;
            row=store.SetLevel(account,row.Id,100)!;row=store.SetTutorialFinished(account,row.Id)!;
            var player=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=38,Area=2,GamePort=10019};
            online.TryAdd(row.Id,player);return player;
        }
        var created=new List<GameSession>();
        GameSession[] Party(int count) {
            var people=Enumerable.Range(0,count).Select(_=>Role("p")).ToArray();uint id=0;
            foreach(var player in people){id=parties.Join(id,player.Account!,(uint)player.Selected!.Id).PartyId;player.PartyId=id;created.Add(player);}
            return people;
        }
        void Send(GameSession player,ushort op,byte[] body)=>dispatch(player,op,body).GetAwaiter().GetResult();
        void Clear(GameSession[] members){foreach(var player in members)((MemoryStream)player.Stream!).SetLength(0);}
        byte[] Selection(uint dungeon,byte difficulty=0){var body=new byte[25];BitConverter.GetBytes(dungeon).CopyTo(body,0);body[4]=difficulty;return body;}
        var people=Party(4);
        var leader=people[0];
        test("native ordinary four-player entry changes the complete ready party",()=>{
            var before=people.Select(player=>CharStore.GetFatigue(player.Selected!)).ToArray();
            Send(leader,16,Selection(3));
            check(people.All(player=>player.Phase=="DungeonSelect"&&player.DungeonId==3&&player.MapId==leader.MapId),"one leader selection enters all four native party members into the same original room");
            check(people.All(player=>frames(player).Any(frame=>frame.Class==1&&frame.Op==16&&frame.Body[0]==1)),"every actual party client receives its own accepted selection response");
            check(people.Select((player,index)=>CharStore.GetFatigue(player.Selected!)==before[index]-1).All(value=>value),"the original one-point entry cost is saved once for all four members");
            var paid=people.Select(player=>player.Selected!.StateJson).ToArray();
            Send(leader,16,Selection(3));Send(people[1],16,Selection(3));
            check(people.Select((player,index)=>player.Selected!.StateJson==paid[index]).All(value=>value),"leader and follower native selection retries never pay again");
            foreach(var player in people)Send(player,37,[]);
            check(people.All(player=>player.Phase=="Dungeon"&&player.SpecialPeerActorsInitialized),"all four loaded clients initialize the actual native peer actors");
            check(people.All(player=>frames(player).Count(frame=>frame.Class==0&&frame.Op==2)>=6),"each viewer receives summary and full actor details for its three real peers");
        });
        test("ordinary shared deaths and moves keep four players in one original dungeon",()=>{
            uint first=leader.MapId;Clear(people);var move=new byte[64];move[0]=1;
            Send(leader,45,move);
            check(people.All(player=>player.MapId==first),"uncleared ordinary room cannot be skipped by the leader");
            int rooms=0,kills=0;
            while(!leader.SettlementStarted && ++rooms<=20)
            {
                foreach(var monster in Packets.BaseRoomMonsters(leader.MapId).Where(monster=>monster.Item5!=1 && !Packets.IsExtendedFriend(leader.MapId,monster.Item1)))
                {
                    var death=new byte[38];BitConverter.GetBytes((uint)monster.Item1).CopyTo(death,0);
                    Send(people[kills++%people.Length],39,death);
                    check(people.All(player=>player.KilledByMap.TryGetValue(player.MapId,out var dead)&&dead.Contains(monster.Item1)),"one authenticated death synchronizes all four native kill sets");
                    var states=people.Select(player=>player.Selected!.StateJson).ToArray();var counts=people.Select(player=>player.GroundDrops.Count).ToArray();
                    Send(people[(kills+1)%people.Length],39,death);
                    check(people.Select((player,index)=>player.Selected!.StateJson==states[index]&&player.GroundDrops.Count==counts[index]).All(value=>value),"another member's duplicate death cannot multiply EXP or personal drops");
                }
                if(leader.SettlementStarted)break;
                var candidates=Packets.DungeonRooms(3).Select(map=>(Map:map,Body:Packets.StartMap(map,1))).OrderBy(cell=>cell.Body[0]).ToArray();
                var parents=new Dictionary<uint,uint>();var queue=new Queue<uint>();queue.Enqueue(leader.MapId);parents[leader.MapId]=0;
                uint boss=candidates.First(cell=>Packets.IsBossRoom(cell.Map)).Map;
                while(queue.Count>0 && !parents.ContainsKey(boss))
                {
                    uint here=queue.Dequeue();var origin=candidates.First(cell=>cell.Map==here);
                    foreach(var adjacent in candidates.Where(cell=>Math.Abs(cell.Body[0]-origin.Body[0])+Math.Abs(cell.Body[1]-origin.Body[1])==1 && !parents.ContainsKey(cell.Map)))
                    {parents[adjacent.Map]=here;queue.Enqueue(adjacent.Map);}
                }
                uint nextMap=boss;while(parents[nextMap]!=leader.MapId)nextMap=parents[nextMap];
                var next=candidates.First(cell=>cell.Map==nextMap);
                move[0]=next.Body[0];move[1]=next.Body[1];
                Send(leader,45,move);
                check(people.All(player=>player.MapId==next.Map),"leader's valid native door move transitions every party member");
                foreach(var player in people)Send(player,37,[]);
            }
            check(leader.SettlementStarted&&people.All(player=>player.SettlementStarted)&&rooms>1&&kills>0,"clearing the actual ordinary boss enables settlement for the entire four-person party");
            check(people.All(player=>frames(player).Any(frame=>frame.Class==0&&frame.Op==31)),"every member receives native boss-clear notification");
        });
        test("personal ordinary loot cannot be duplicated by party command fan-out",()=>{
            for(int i=0;i<people.Length;i++)
            {
                var player=people[i];long before=CharStore.GetInventory(player.Selected!).Where(row=>row.ItemId==3300).Sum(row=>row.Count);
                player.GroundDrops[90001]=new(90001,501,3300,2+i,player.MapId);
                Send(player,43,BitConverter.GetBytes(90001u));Send(player,43,BitConverter.GetBytes(90001u));
                check(CharStore.GetInventory(player.Selected!).Where(row=>row.ItemId==3300).Sum(row=>row.Count)==before+2+i,"identical scene drop keys remain personal and each pickup receipt pays only once");
            }
        });
        test("ordinary four-player settlement and native return survive MySQL reopening",()=>{
            Send(leader,46,new byte[16]);
            check(people.All(player=>player.SettlementPublished&&frames(player).Any(frame=>frame.Class==0&&frame.Op==34)),"one native result report publishes each party member's own saved result");
            var before=people.Select(player=>player.Selected!.StateJson).ToArray();Send(people[2],46,new byte[16]);
            check(people.Select((player,index)=>player.Selected!.StateJson==before[index]).All(value=>value),"duplicate result from another member does not award another clear");
            Send(leader,42,[]);
            check(people.All(player=>player.Phase=="Town"&&player.OrdinaryRun==null&&player.Town==38&&player.Area==2),"leader's native return finishes all four scenes at their actual original town");
            var reload=new CharStore(cfg,log,output);
            check(people.All(player=>reload.FindCharacter(player.Selected!.Id)!.StateJson==player.Selected.StateJson),"each full character and its individual loot survives a fresh MySQL reader");
        });
        test("ordinary party eligibility rejects a missing or exhausted member before any debit",()=>{
            var pair=Party(2);pair[1].Selected=store.SetFatigue(pair[1].Account!,pair[1].Selected!.Id,0)!;
            var before=pair.Select(player=>player.Selected!.StateJson).ToArray();Send(pair[0],16,Selection(3));
            check(pair.All(player=>player.Phase=="Town")&&pair.Select((player,index)=>store.FindCharacter(player.Selected!.Id)!.StateJson==before[index]).All(value=>value),"zero fatigue on the second role prevents the complete admission with no first-role charge");
            pair[1].Selected=store.SetFatigue(pair[1].Account!,pair[1].Selected!.Id,156)!;pair[1].Area=1;Clear(pair);
            before=pair.Select(player=>player.Selected!.StateJson).ToArray();Send(pair[0],16,Selection(3));
            check(pair.All(player=>player.Phase=="Town")&&pair.Select((player,index)=>player.Selected!.StateJson==before[index]).All(value=>value),"a party member in another town area cannot be silently entered or charged");
            pair[1].Area=2;online.TryRemove(pair[1].Selected!.Id,out _);Send(pair[0],16,Selection(3));
            check(pair[0].Phase=="Town"&&pair[0].Selected!.StateJson==before[0],"an offline member makes admission fail before charging the online leader");online.TryAdd(pair[1].Selected!.Id,pair[1]);
        });
        test("last-role SQL failure atomically rolls back ordinary admission",()=>{
            var pair=Party(2);var before=pair.Select(player=>player.Selected!).ToArray();
            var options=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg));
            void Fault(string sql)
            {
                var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+options.Database})info.ArgumentList.Add(part);
                using var process=Process.Start(info)!;process.StandardInput.WriteLine("DELIMITER $$");process.StandardInput.WriteLine(sql+"$$");process.StandardInput.Close();process.StandardOutput.ReadToEnd();string error=process.StandardError.ReadToEnd();
                if(!process.WaitForExit(20000)||process.ExitCode!=0)throw new InvalidOperationException("Synthetic ordinary-party trigger failed: "+error);
            }
            Fault($"CREATE TRIGGER audit_ordinary_reject BEFORE UPDATE ON cn100_characters FOR EACH ROW BEGIN IF NEW.character_id={before[1].Id} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic ordinary admission failure'; END IF; END");
            try
            {
                Send(pair[0],16,Selection(3));var reload=new CharStore(cfg,log,output);
                check(pair.All(player=>player.Phase=="Town"&&player.OrdinaryRun==null)&&before.All(row=>reload.FindCharacter(row.Id)!.StateJson==row.StateJson),"second-role persistence failure leaves both fatigue balances and phases unchanged");
                check(pair.All(player=>!frames(player).Any(frame=>frame.Class==0&&frame.Op==28)),"no dungeon scene is published before the whole party transaction succeeds");
            }
            finally{Fault("DROP TRIGGER IF EXISTS audit_ordinary_reject");}
            Clear(pair);Send(pair[0],16,Selection(3));
            check(pair.All(player=>player.Phase=="DungeonSelect"&&CharStore.GetFatigue(player.Selected!)==155),"same native request succeeds once for both after SQL recovery");
            foreach(var player in pair)Send(player,37,[]);
            Send(pair[1],42,[]);
            check(pair[1].Phase=="Town"&&pair[1].PartyId==0&&pair[0].Phase=="Dungeon","a follower may leave the ordinary run without taking the leader out or retaining the old party binding");
            Send(pair[0],42,[]);
        });
        test("one disconnected native output cannot strand the other paid ordinary members",()=>{
            for(int failed=0;failed<4;failed++)
            {
                var party=Party(4);party[failed].Stream=new BrokenOutput();
                Send(party[0],16,Selection(3));var healthy=party.Where(player=>player!=party[failed]).ToArray();
                check(healthy.All(player=>player.Phase=="DungeonSelect"&&player.MapId==healthy[0].MapId),"three healthy native players finish paid admission after disconnect in any original party slot");
                check(party[failed].TransportFailed&&party[failed].PartyId==0,"broken native peer is retired from the live party roster");
                check(healthy.All(player=>CharStore.GetFatigue(player.Selected!)==155),"healthy party members each preserve exactly one admission charge");
                Send(healthy[0],42,[]);
            }
        });
        test("a death reporter losing its own output does not roll back other party kill states",()=>{
            for(int failed=0;failed<4;failed++)
            {
            var party=Party(4);Send(party[0],16,Selection(3));foreach(var player in party)Send(player,37,[]);
            var actor=Packets.BaseRoomMonsters(party[0].MapId).First(monster=>monster.Item5!=1).Item1;
            party[failed].Stream=new BrokenOutput();var death=new byte[38];BitConverter.GetBytes((uint)actor).CopyTo(death,0);Send(party[failed],39,death);
            var healthy=party.Where(player=>player!=party[failed]).ToArray();
            check(healthy.All(player=>player.KilledByMap.TryGetValue(player.MapId,out var dead)&&dead.Contains(actor)),"all surviving members retain the confirmed kill when its original reporter disconnects");
            check(party[failed].TransportFailed&&party[failed].PartyId==0&&healthy[0].OrdinaryRun!.Members.Count==3,"lost reporter is removed and the native surviving roster has three real members");
            Send(healthy[0],42,[]);
            }
        });
        foreach(var player in created)online.TryRemove(player.Selected!.Id,out _);
    }
}
