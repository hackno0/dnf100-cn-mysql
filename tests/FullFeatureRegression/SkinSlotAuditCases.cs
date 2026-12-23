using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using MySqlConnector;

internal static class SkinSlotAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="skinslot"+suffix;
        store.CreateAccount(account,"synthetic-skin-slots-only");var role=store.CreateCharacter(account,"幻"+suffix,0,0,0)!;
        var player=new GameSession{Authed=true,Account=account,Selected=role,Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};
        online.TryAdd(role.Id,player);
        var activity=store.ActivitySwitches;var old=activity.Read();activity.Update(old.Revision,true,[new(601,"像素勇士大创造",true),new(2557,"大飞空时代",true)]);
        var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(CharRow),typeof(string)],null)!;
        void Seed(Action<JsonObject> edit){var state=JsonNode.Parse(player.Selected!.StateJson)!.AsObject();edit(state);player.Selected=(CharRow)commit.Invoke(store,[player.Selected,state.ToJsonString()])!;}
        long Held(long item)=>CharStore.GetInventory(player.Selected!).Where(entry=>entry.ItemId==item).Sum(entry=>entry.Count);
        CharRow Reopen()=>new CharStore(cfg,log,output).FindCharacter(role.Id)!;
        int Add(long item,int count=1){var result=store.AddInventoryItem(account,role.Id,item,count);player.Selected=result.Row!;return result.Slot;}
        void Send(ushort op,byte[] body){((MemoryStream)player.Stream!).SetLength(0);dispatch(player,op,body).GetAwaiter().GetResult();}
        static byte[] Direct(int slot,ushort target)=>[..BitConverter.GetBytes((ushort)slot),..BitConverter.GetBytes(target)];
        static byte[] Action(int slot){var body=new byte[19];BitConverter.GetBytes((ushort)slot).CopyTo(body,0);BitConverter.GetBytes(230u).CopyTo(body,7);return body;}
        void Rejected(ushort op,byte[] body,string name){var before=player.Selected!;Send(op,body);
            check(frames(player).Single(frame=>frame.Class==1&&frame.Op==op).Body[0]==0,name+" gives a native rejection");
            check(player.Selected!.StateJson==before.StateJson&&Reopen().StateJson==before.StateJson,name+" preserves the complete durable character");}
        void Clean(){Seed(state=>{state["ex_equip_slot_stat"]=19;state["inventory"]=new JsonArray();state.Remove("sort_lock");});}
        void Fault(string sql){var database=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg)).Database;
            var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+database})start.ArgumentList.Add(part);
            using var child=Process.Start(start)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
            if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Owned skin-slot fault setup failed");}
        try
        {
            test("a source position outside its original consumable tab cannot unlock a cosmetic slot",()=>{
                Clean();const long item=490703887;var range=CharStore.BagRange(player.Selected!,item);int wrong=range.Start==121?65:121;
                Seed(state=>state["inventory"]=JsonSerializer.SerializeToNode(new[]{new long[]{wrong,item,1}}));
                Rejected(857,Direct(wrong,33),"original pet expansion coupon in the wrong inventory tab");
            });
            test("a duplicate source position is rejected without terminating the native use request",()=>{
                Clean();int slot=CharStore.BagRange(player.Selected!,490703887).Start;
                Seed(state=>state["inventory"]=JsonSerializer.SerializeToNode(new[]{new long[]{slot,490703887,1},new long[]{slot,490703887,1}}));
                Rejected(857,Direct(slot,33),"duplicate original coupon position");
            });
            test("all four original expansion coupons consume one real copy and keep other equipment slots",()=>{
                foreach(var (item,target) in new (long,ushort)[]{(490700411,11),(490703887,33),(490020769,33),(490022060,33)}) {
                    Clean();int slot=Add(item,2);long before=Held(item);Send(857,Direct(slot,target));int bit=target==11?8:32;
                    check(frames(player).Single(frame=>frame.Class==1&&frame.Op==857).Body[0]==1&&Held(item)==before-1,
                        $"original coupon {item} accepts its actual target {target} and consumes one copy");
                    check(CharStore.GetEquipSlotStat(player.Selected)==(19|bit)&&Reopen().StateJson==player.Selected!.StateJson,
                        $"original coupon {item} preserves the other three equipment slots after reopen");
                    Rejected(857,Direct(slot,target),$"repeated use of already open target {target}");
                }
            });
            test("the native action callback and rejected source edits keep one exact coupon receipt",()=>{
                Clean();int slot=Add(490703887,2);Seed(state=>state["sort_lock"]=new JsonObject{[slot.ToString()]=true});
                Rejected(507,Action(slot),"locked original expansion coupon");Seed(state=>state.Remove("sort_lock"));
                Rejected(507,Action(slot)[..^1],"truncated original action");
                var forged=Action(slot);forged[3]=1;Rejected(507,forged,"nonzero instance metadata on the native action");
                Send(507,Action(slot));check(frames(player).Single(frame=>frame.Class==1&&frame.Op==507).Body[0]==1&&Held(490703887)==1&&
                    (CharStore.GetEquipSlotStat(player.Selected)&32)!=0,"actual C507 action opens the pet cosmetic slot once");
            });
            test("competing original coupon plans cannot consume two copies for one unlock",()=>{
                Clean();int slot=Add(490703887,2);var before=player.Selected!;
                using var start=new ManualResetEventSlim(false);
                var pending=Enumerable.Range(0,2).Select(ordinal=>Task.Run(()=>{start.Wait();return store.UnlockPetSkin(before,slot);})).ToArray();
                start.Set();var results=Task.WhenAll(pending).GetAwaiter().GetResult();
                check(results.Count(value=>value!=null)==1,"only one stale competing skin-slot snapshot commits");player.Selected=store.FindCharacter(role.Id)!;
                check(Held(490703887)==1&&(CharStore.GetEquipSlotStat(player.Selected)&32)!=0&&Reopen().StateJson==player.Selected.StateJson,
                    "one exact coupon debit and unlock survive MySQL reopen");
            });
            test("event coupon eligibility and the native target keep rejected uses intact",()=>{
                Clean();int slot=Add(490020769);var current=activity.Read();activity.Update(current.Revision,true,[new(601,"像素勇士大创造",false)]);
                Rejected(857,Direct(slot,33),"closed original event coupon");
                current=activity.Read();activity.Update(current.Revision,true,[new(601,"像素勇士大创造",true)]);
                Rejected(857,Direct(slot,11),"pet coupon selected for the aura slot");
                Rejected(857,Direct(slot,33)[..^1],"truncated native target");
                player.Phase="Dungeon";try{Rejected(857,Direct(slot,33),"coupon use inside a dungeon");}finally{player.Phase="Town";}
            });
            test("SQL failure preserves both the unlock flag and coupon for the same recovered retry",()=>{
                Clean();int slot=Add(490703887,2);Fault("CREATE TRIGGER audit_skin_slot_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic cosmetic unlock failure';");
                try{Rejected(857,Direct(slot,33),"SQL rejected cosmetic unlock");}finally{Fault("DROP TRIGGER IF EXISTS audit_skin_slot_reject;");}
                Send(857,Direct(slot,33));check(Held(490703887)==1&&(CharStore.GetEquipSlotStat(player.Selected)&32)!=0,
                    "recovered native use consumes one original coupon and opens its slot");
            });
        }
        finally{online.TryRemove(role.Id,out _);activity.Update(activity.Read().Revision,old.MasterEnabled,old.Events);}
    }
}
