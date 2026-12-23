using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

internal static class SkillPrerequisiteAuditCases
{
    internal static void Run(CharStore store,GameServer game,ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="prereq"+suffix;store.CreateAccount(account,"synthetic-native-skill-prerequisite");var row=store.CreateCharacter(account,"前"+suffix,0,2,2)!;row=store.SetLevel(account,row.Id,100)!;
        var player=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};online.TryAdd(row.Id,player);
        void Send(int id,bool refund=false)
        {
            var body=new byte[7];body[1]=1;BitConverter.GetBytes((ushort)id).CopyTo(body,2);body[4]=(byte)(refund?1:0);body[5]=1;((MemoryStream)player.Stream!).SetLength(0);dispatch(player,29,body).GetAwaiter().GetResult();
        }
        bool Ack()=>frames(player).Last(frame=>frame.Class==1&&frame.Op==29).Body[0]==1;
        test("original free branch skill does not trap an optional paid prerequisite after refund",()=>
        {
            check(CharStore.GetSkills(player.Selected!).GetValueOrDefault(18).Level==1,"original Ghostblade branch CHR supplies its free level-one dependent skill");
            Send(25);check(Ack(),"actual native initial prerequisite rank may be learned");Send(41);check(Ack(),"optional original prerequisite skill can be bought");
            long spent=CharStore.GetSpSpent(player.Selected!);Send(41,true);
            check(Ack()&&CharStore.GetSkills(player.Selected!).GetValueOrDefault(41).Level==0&&CharStore.GetSpSpent(player.Selected!)==spent-50,
                "original free dependent remains free while optional fifty-SP prerequisite can return to its original absent state");
            check(CharStore.GetSkills(player.Selected!).GetValueOrDefault(18).Level==1,"refund preserves the original granted dependent rank");
        });
        test("actual purchased dependent ranks continue to require their original prerequisite",()=>
        {
            Send(41);check(Ack(),"real parent may be bought again for testing its paid dependent");Send(36);check(Ack(),"actual dependent requiring native parent is learned");
            var before=player.Selected!;Send(41,true);check(!Ack()&&store.FindCharacter(row.Id)!.StateJson==before.StateJson,"parent refund remains blocked while an actual purchased child rank still requires it");
            Send(36,true);check(Ack(),"paid dependent may be refunded first");Send(41,true);check(Ack(),"parent may then refund while the original free branch grant remains");
        });
        online.TryRemove(row.Id,out _);
    }
}
