using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class BattlePassRewardAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        var activities=store.ActivitySwitches;var settings=activities.Read();activities.Update(settings.Revision,true,settings.Events.Select(entry=>entry.Id==2520?entry with{Enabled=true}:entry).ToArray());
        string suffix=Guid.NewGuid().ToString("N")[..8],account="passreward"+suffix;store.CreateAccount(account,"synthetic-original-pass-rewards");var row=store.CreateCharacter(account,"奖"+suffix,0,0,0)!;
        row=store.SetLevel(account,row.Id,100)!;
        var player=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};online.TryAdd(row.Id,player);
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
        byte[] Claim(byte mode,byte track,int level){var body=new byte[19];body[13]=mode;body[14]=track;BitConverter.GetBytes(level).CopyTo(body,15);return body;}
        void Send(byte mode,byte track,int level){((MemoryStream)player.Stream!).SetLength(0);dispatch(player,1768,Claim(mode,track,level)).GetAwaiter().GetResult();}
        bool Accepted()=>frames(player).Last(frame=>frame.Class==1&&frame.Op==1768).Body[0]==1;
        static long Held(CharRow role,long item)=>CharStore.GetInventory(role).Where(entry=>entry.ItemId==item).Sum(entry=>entry.Count);
        void EmptySyntheticRewards()
        {
            var root=JsonNode.Parse(player.Selected!.StateJson)!.AsObject();root["inventory"]=new JsonArray();
            player.Selected=(CharRow)commit.Invoke(store,[player.Selected,root.ToJsonString()])!;
        }
        void Pass(Action<CharStore.BattlePassState> change)
        {
            var pass=store.GetBattlePass(account);GameServer.PlanBattlePassPurchase(pass,false);change(pass);
            player.Selected=store.SaveBattlePass(player.Selected!,pass)!;
        }
        test("all original level-one through level-one-hundred free and paid rewards are claimable once",()=>
        {
            Pass(pass=>{pass.Level=100;pass.Experience=0;pass.Premium=true;pass.LuxuryPurchased=true;});var claimed=new List<object>();
            for(int level=1;level<=100;level++)foreach(byte track in new byte[]{0,1})
            {
                var expected=BattlePassCatalog.RewardsForLevel(level).Where(reward=>reward.Track==track).GroupBy(reward=>reward.Item).ToDictionary(group=>group.Key,group=>group.Sum(reward=>(long)reward.Count));
                var before=player.Selected!;Send(0,track,level);
                check(Accepted()==(expected.Count>0),"original pass level "+level+" track "+track+" follows its actual reward table");
                if(expected.Count==0)continue;
                check(expected.All(item=>Held(player.Selected!,item.Key)-Held(before,item.Key)==item.Value),"every original reward item and quantity appears exactly in the receiver's bag");
                var pass=store.GetBattlePass(account);int pos=track*14+(level-1)/8;int bit=1<<((level-1)%8);
                check((pass.Claimed[pos]&bit)!=0,"native level and track claim bit is durable with its actual inventory");
                string state=player.Selected!.StateJson;long revision=pass.Revision;Send(0,track,level);
                check(!Accepted()&&store.FindCharacter(row.Id)!.StateJson==state&&store.GetBattlePass(account).Revision==revision,"same native reward cannot be granted or marked a second time");
                claimed.Add(new{level,track,rewards=expected});EmptySyntheticRewards();
            }
            File.WriteAllText(Path.Combine(output,"battlepass-original-rewards.json"),JsonSerializer.Serialize(new{passed=true,claimed},new JsonSerializerOptions{WriteIndented=true}));
            var reload=new CharStore(cfg,log,output);check(reload.GetBattlePass(account).Claimed.SequenceEqual(store.GetBattlePass(account).Claimed),"all original account reward bits survive an independent MySQL reader");
        });
        test("original repeatable full-level reward consumes exact experience with its native click deadline",()=>
        {
            Pass(pass=>{pass.Level=100;pass.Experience=20000;});long before=Held(player.Selected!,490710351);Send(2,0,100);
            check(Accepted()&&store.GetBattlePass(account).Experience==10000&&Held(player.Selected!,490710351)==before+1,"one actual max-level surprise box consumes exactly ten-thousand account EXP");
            Send(2,0,100);check(!Accepted()&&store.GetBattlePass(account).Experience==10000&&Held(player.Selected!,490710351)==before+1,"immediate duplicate native bonus request preserves the second paid allowance");
            Task.Delay(1510).GetAwaiter().GetResult();Send(2,0,100);
            check(Accepted()&&store.GetBattlePass(account).Experience==0&&Held(player.Selected!,490710351)==before+2,"next deliberate native bonus claim consumes its own remaining ten-thousand EXP");
            Send(2,0,100);check(!Accepted()&&store.GetBattlePass(account).Experience==0,"no remaining original bonus experience cannot create another reward");
        });
        test("premium and level gates preserve ordinary native reward state",()=>
        {
            EmptySyntheticRewards();Pass(pass=>{pass.Level=1;pass.Premium=false;pass.LuxuryPurchased=false;pass.Claimed=new byte[28];});string state=player.Selected!.StateJson;
            Send(0,1,1);check(!Accepted()&&store.FindCharacter(row.Id)!.StateJson==state&&store.GetBattlePass(account).Claimed.All(value=>value==0),"original paid track remains unavailable without an actual premium account contract");
            Send(0,0,100);check(!Accepted()&&store.FindCharacter(row.Id)!.StateJson==state,"native request cannot claim a level beyond the actual account level");
            Send(1,0,100);check(!Accepted()&&store.FindCharacter(row.Id)!.StateJson==state,"claim-all cannot submit a fabricated maximum level");
        });
        online.TryRemove(row.Id,out _);
    }
}
