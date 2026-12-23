using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class NpcFavorAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="favor"+suffix;
        store.CreateAccount(account,"synthetic-npc-favor");var row=store.CreateCharacter(account,"礼"+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;
        row=store.AddInventoryItem(account,row.Id,10157249,1000).Row!;
        var session=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=39,Area=0,GamePort=10019};online.TryAdd(row.Id,session);
        var leaders=(Dictionary<int,NpcFavorCN.Leader>)typeof(NpcFavorCN).GetField("Leaders",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
        int slot=CharStore.GetInventory(row).Single(item=>item.ItemId==10157249).Slot;
        byte[] Gift(int npc){var body=new byte[8];body[0]=2;BitConverter.GetBytes(npc).CopyTo(body,1);BitConverter.GetBytes((ushort)slot).CopyTo(body,6);return body;}
        void Send(int npc){((MemoryStream)session.Stream!).SetLength(0);dispatch(session,806,Gift(npc)).GetAwaiter().GetResult();}
        bool Ack()=>frames(session).Last(frame=>frame.Class==1&&frame.Op==806).Body[0]==1;
        long Held()=>CharStore.GetInventory(session.Selected!).Where(item=>item.ItemId==10157249).Sum(item=>item.Count);
        test("every original NPC favor owner accepts exact-slot native gifts at its real town",()=>{
            int count=0;
            foreach(var (npc,rule) in leaders) {
                if(NpcFavorCN.Banned(session.Selected!,npc))continue;
                var location=rule.Locations[0];session.Town=location.Town;session.Area=location.Area;
                long held=Held();Send(npc);
                check(Ack(),$"NPC {npc} native gift request succeeds at original town {session.Town}/{session.Area}");
                var relation=CharStore.NpcRelationships(session.Selected!).Single(relation=>relation.Npc==npc);
                check(relation.Points==100&&relation.Sent==1&&Held()==held-1,$"NPC {npc} exact 100-point reward and one selected gift cost");count++;
            }
            File.WriteAllText(Path.Combine(output,"npc-favor-coverage.json"),JsonSerializer.Serialize(new{declaredOwners=leaders.Count,acceptedOwners=count,gift=10157249},new JsonSerializerOptions{WriteIndented=true}));
        });
        test("NPC favor daily limit and wrong town preserve gift inventory",()=>{
            session.Town=38;session.Area=0;
            for(int index=1;index<5;index++){Send(1);check(Ack(),"Seria? original owner one remaining gift "+index);}
            long held=Held();string state=session.Selected!.StateJson;Send(1);
            check(!Ack()&&Held()==held&&store.FindCharacter(row.Id)!.StateJson==state,"sixth daily gift pays neither points nor material");
            session.Town=1;session.Area=1;Send(2);check(!Ack()&&Held()==held,"wrong native owner location refuses gift");
            session.Town=38;session.Area=1;
            var before=CharStore.NpcRelationships(session.Selected!).Single(relation=>relation.Npc==2);
            Send(2);check(Ack()&&CharStore.NpcRelationships(session.Selected!).Single(relation=>relation.Npc==2).Points==before.Points+100,"separate actual owner retains independent daily use count");
            check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==session.Selected!.StateJson,"all NPC relationships and gift debits survive MySQL reopen");
        });
        test("NPC favor day rollover preserves relationship points and clears only use count",()=>{
            var root=JsonNode.Parse(session.Selected!.StateJson)!.AsObject();var record=root["npc_favor_cn"]!["1"]!;
            int points=record["points"]!.GetValue<int>();record["day"]=record["day"]!.GetValue<int>()-1;
            var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
            session.Selected=(CharRow)commit.Invoke(store,[session.Selected,root.ToJsonString()])!;session.Town=38;session.Area=0;Send(1);
            var relationship=CharStore.NpcRelationships(session.Selected!).Single(relation=>relation.Npc==1);
            check(Ack()&&relationship.Points==points+100&&relationship.Sent==1,"next day gift retains accumulated points while using fresh first charge");
        });
        test("NPC appearance requires intimacy and updates only requested palette positions",()=>{
            var root=JsonNode.Parse(session.Selected!.StateJson)!.AsObject();root["npc_favor_cn"]!["1"]!["points"]=30000;
            var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
            session.Selected=(CharRow)commit.Invoke(store,[session.Selected,root.ToJsonString()])!;
            byte[] request=[1,1,0,0,0,2,0,7,3,12];dispatch(session,806,request).GetAwaiter().GetResult();
            var relation=CharStore.NpcRelationships(session.Selected!).Single(row=>row.Npc==1);
            check(relation.Colors.SequenceEqual(new byte[]{7,0,0,12}),"native palette partial update keeps untouched colors");
            string before=session.Selected!.StateJson;dispatch(session,806,[1,1,0,0,0,2,0,7,0,8]).GetAwaiter().GetResult();
            check(store.FindCharacter(row.Id)!.StateJson==before,"duplicate palette slots rejected without partial update");
        });
        online.TryRemove(row.Id,out _);
    }
}
