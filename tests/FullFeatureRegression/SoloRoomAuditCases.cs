using System.Collections.Concurrent;
using FreshRoot;

internal static class SoloRoomAuditCases
{
    internal static void Run(CharStore store,GameServer game,ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="soloroom"+suffix;store.CreateAccount(account,"synthetic-original-solo-room");var row=store.CreateCharacter(account,"门"+suffix,0,0,0)!;
        row=store.SetLevel(account,row.Id,100)!;row=store.SetTutorialFinished(account,row.Id)!;
        var player=new GameSession{Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=38,Area=2,GamePort=10019};online.TryAdd(row.Id,player);
        void Send(ushort op,byte[] body)=>dispatch(player,op,body).GetAwaiter().GetResult();
        byte[] Move(byte x,byte y){var body=new byte[64];body[0]=x;body[1]=y;return body;}
        var select=new byte[25];BitConverter.GetBytes(3u).CopyTo(select,0);
        test("ordinary original dungeon cannot select from an unrelated town without its native gate",()=>
        {
            player.Town=1;player.Area=1;string state=player.Selected!.StateJson;Send(16,select);
            check(player.Phase=="Town"&&player.Selected!.StateJson==state,"a town with no original WDM gate cannot enter the selected ordinary dungeon or spend fatigue");
            player.Town=38;player.Area=2;Send(16,select);check(player.Phase=="DungeonSelect"&&player.DungeonId==3,"the original WDM entry remains available at its actual source gate");Send(37,[]);
        });
        test("original solo ordinary room requires a cleared adjacent doorway",()=>
        {
            uint start=player.MapId;var next=Packets.StartMap(58549,1);Send(45,Move(next[0],next[1]));
            check(player.MapId==start,"an uncleared original solo room cannot be crossed through native C45");
            var boss=Packets.StartMap(58553,1);Send(45,Move(boss[0],boss[1]));check(player.MapId==start,"ordinary solo room cannot jump across disconnected native maze cells");
            foreach(var actor in Packets.BaseRoomMonsters(start).Where(actor=>actor.Item5!=1))
            {var death=new byte[38];BitConverter.GetBytes((uint)actor.Item1).CopyTo(death,0);Send(39,death);}
            Send(45,Move(next[0],next[1]));check(player.MapId==58549,"original adjacent doorway remains available after its actual enemy reports clear the room");
            Send(37,[]);Send(42,[]);
        });
        test("town and loading phases cannot mutate a solo scene through a leftover dungeon id",()=>
        {
            uint map=player.MapId;var target=Packets.StartMap(58550,1);Send(45,Move(target[0],target[1]));
            check(player.Phase=="Town"&&player.MapId==map,"a returned original character cannot change a stale dungeon room from town");
        });
        online.TryRemove(row.Id,out _);
    }
}
