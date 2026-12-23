using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using MySqlConnector;
using FreshRoot;

internal static class PetMailAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="petmail"+suffix;store.CreateAccount(account,"synthetic-native-pet-mail");var row=store.CreateCharacter(account,"宠"+suffix,0,0,0)!;row=store.SetLevel(account,row.Id,100)!;
        var player=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};online.TryAdd(row.Id,player);
        var forms=(Dictionary<uint,PetProgress.Form>)typeof(PetProgress).GetField("Forms",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
        uint pet=forms.First(pair=>!pair.Value.Egg&&pair.Value.Start>=1&&!ModCatalog.Data.Pets.ContainsKey(pair.Key)).Key;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        test("native mailbox pet grant enters the actual creature container once",()=>
        {
            var before=player.Selected!;var saved=store.ReceiveMail(before,900001,now,now+3600,now,[(0,pet,2,null)],10,0,out _);
            check(saved!=null&&PetInventory.Read(saved).Count(entry=>entry.Item==pet)==2&&!CharStore.GetInventory(saved).Any(entry=>entry.ItemId==pet),"native original pet mail creates two actual creature copies rather than invisible ordinary bag entries");player.Selected=saved!;
            var pets=PetInventory.Read(saved!);check(pets.Select(entry=>entry.Serial).Distinct().Count()==pets.Count&&pets.All(entry=>entry.Level==forms[pet].Start),"fresh native pet instances receive distinct actual serials and original initial levels");
            check(store.ReceiveMail(saved!,900001,now,now+3600,now,[(0,pet,2,null)],10,0,out _)==null&&new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==saved!.StateJson,"mail pet instances and wallet share the same durable no-duplicate receipt");
        });
        test("GM native pet mail extraction refreshes its actual creature panel",()=>
        {
            ulong mail=game.GmSendMailAsync(row.Id,account,pet,1,0,"合成宠物验证","只用于隔离回归").GetAwaiter().GetResult();
            int before=PetInventory.Read(player.Selected!).Count;using var buffer=new MemoryStream();using var writer=new BinaryWriter(buffer);writer.Write(1u);writer.Write(mail);
            ((MemoryStream)player.Stream!).SetLength(0);dispatch(player,95,buffer.ToArray()).GetAwaiter().GetResult();
            check(PetInventory.Read(player.Selected!).Count==before+1&&frames(player).Any(frame=>frame.Class==0&&frame.Op==13&&frame.Body.Length>0&&frame.Body[0]==7),"actual GM mail extraction publishes the changed native pet inventory immediately");
        });
        test("full native creature container preserves mixed mail attachments and wallet",()=>
        {
            var original=player.Selected!;var root=JsonNode.Parse(original.StateJson)!.AsObject();root["pet_inventory"]=JsonSerializer.SerializeToNode(Enumerable.Range(0,160).Select(slot=>PetProgress.New(slot,pet,(uint)(slot+1))));
            var commit=typeof(CharStore).GetMethod("CommitCharacterState",BindingFlags.Instance|BindingFlags.NonPublic,null,[typeof(CharRow),typeof(string)],null)!;
            player.Selected=(CharRow)commit.Invoke(store,[original,root.ToJsonString()])!;var full=player.Selected;
            check(store.ReceiveMail(full,900002,now,now+3600,now,[(0,3300,3,null),(1,pet,1,null)],500,0,out _)==null&&store.FindCharacter(row.Id)!.StateJson==full.StateJson,
                "full native creature tab leaves ordinary material pet gold and mail receipt all unchanged");player.Selected=(CharRow)commit.Invoke(store,[player.Selected,original.StateJson])!;
        });
        test("original pet equipment and food mail use their own native positions and quantities",()=>
        {
            uint artifact=PetArtifacts.Items.Keys.First();var before=player.Selected!;
            var saved=store.ReceiveMail(before,900003,now,now+3600,now,[(0,artifact,2,null),(1,24,3,null)],0,0,out _);
            check(saved!=null&&PetInventory.Read(saved).Count(item=>item.Item==artifact&&PetInventory.IsArtifactSlot(item.Slot))==2,
                "two original pet equipment attachments enter two real native pet-equipment positions");player.Selected=saved!;
            var food=PetInventory.Read(saved!).Single(item=>item.Item==24);check(PetInventory.IsFoodSlot(food.Slot)&&food.Serial==3,
                "actual pet-food serial field carries its original stack quantity in the pet-consumables section");
            saved=store.ReceiveMail(saved!,900004,now,now+3600,now,[(0,24,5,null)],0,0,out _);
            check(saved!=null&&PetInventory.Read(saved).Single(item=>item.Item==24).Serial==8&&!CharStore.GetInventory(saved).Any(item=>item.ItemId==24||item.ItemId==artifact),
                "a second original pet-food mail merges exact quantity only within its actual native pet tab");player.Selected=saved!;
        });
        test("original avatar mail extraction immediately refreshes the actual native closet",()=>
        {
            var style=CashShopCatalog.AvatarOffers.First(pair=>pair.Value.Period==3&&AvatarOptionRules.TryDefinition(pair.Value.Item,out var rule)&&
                AvatarOptionRules.MatchesJob(player.Selected!.Job,rule.Jobs)&&AvatarOptionRules.CanWear(player.Selected,pair.Value.Item,AvatarOptionRules.Default(pair.Value.Item))).Value;
            ulong mail=game.GmSendMailAsync(row.Id,account,style.Item,1,0,"合成装扮验证","只用于隔离回归").GetAwaiter().GetResult();
            int count=CharStore.GetAvatarInventory(player.Selected!).Count;using var buffer=new MemoryStream();using var writer=new BinaryWriter(buffer);writer.Write(1u);writer.Write(mail);
            ((MemoryStream)player.Stream!).SetLength(0);dispatch(player,95,buffer.ToArray()).GetAwaiter().GetResult();
            check(CharStore.GetAvatarInventory(player.Selected!).Count==count+1&&frames(player).Any(frame=>frame.Class==0&&frame.Op==13&&frame.Body.Length>0&&frame.Body[0]==1),
                "actual original avatar attachment becomes visible immediately through the changed native avatar inventory");
        });
        test("original pet mail SQL failure rolls back creature material gold and receipt together",()=>
        {
            var before=player.Selected!;var options=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg));
            void Fault(string sql)
            {
                var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+options.Database})info.ArgumentList.Add(part);
                using var child=Process.Start(info)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
                if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Synthetic pet-mail SQL trigger failed");
            }
            Fault("CREATE TRIGGER audit_pet_mail_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic pet mail failure';");
            try
            {
                check(store.ReceiveMail(before,900005,now,now+3600,now,[(0,3300,2,null),(1,pet,1,null)],500,0,out _)==null&&
                    new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==before.StateJson,"last account-state SQL failure leaves complete mixed native pet mail unchanged");
            }
            finally{Fault("DROP TRIGGER IF EXISTS audit_pet_mail_reject;");}
            var saved=store.ReceiveMail(before,900005,now,now+3600,now,[(0,3300,2,null),(1,pet,1,null)],500,0,out _);
            check(saved!=null&&PetInventory.Read(saved).Count==PetInventory.Read(before).Count+1&&CharStore.GetGold(saved)==CharStore.GetGold(before)+500,
                "the same native pet mail retries one complete reward after SQL recovery");player.Selected=saved!;
        });
        online.TryRemove(row.Id,out _);
    }
}
