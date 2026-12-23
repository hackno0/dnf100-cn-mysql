using System.Collections.Concurrent;
using FreshRoot;

internal static class SessionOwnershipAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,ConcurrentDictionary<int,GameSession> online,
        Action<string,Action> test,Action<bool,string> check,Func<GameSession,ushort,byte[],Task> dispatch,Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8],account="owner"+suffix;store.CreateAccount(account,"synthetic-session-owner");
        var row=store.CreateCharacter(account,"属"+suffix,0,0,0)!;
        GameSession Session()=>new(){Authed=true,Account=account,Selected=row,Roster=store.ListCharacters(account),Stream=new MemoryStream(),Phase="Town",Town=38,Area=1,GamePort=10019};
        var current=Session();var retired=Session();online.TryAdd(row.Id,current);
        void Send(GameSession player,ushort opcode,byte[] body)=>dispatch(player,opcode,body).GetAwaiter().GetResult();
        test("retired native connection cannot rearrange the live character's skill shortcuts",()=>
        {
            var skills=CharStore.GetSkills(row);var source=skills.First(pair=>pair.Value.Slot is >=0 and <100);byte target=Enumerable.Range(0,12).Select(value=>(byte)value).First(slot=>skills.Values.All(skill=>skill.Slot!=slot));
            var move=new byte[]{0,(byte)source.Value.Slot,target,255,255,255,255,0};Send(retired,28,move);
            check(store.FindCharacter(row.Id)!.StateJson==row.StateJson,"a replaced stream cannot persist a native shortcut movement using the same expected row");
            Send(current,28,move);check(CharStore.GetSkills(current.Selected!).GetValueOrDefault(source.Key).Slot==target,"the actual online owner can still move that original skill to the requested shortcut");
        });
        test("retired native state commands cannot set tutorial flags or grant tutorial experience",()=>
        {
            current.Selected=store.FindCharacter(row.Id);retired.Selected=current.Selected;var before=current.Selected!;
            var flag=new byte[6];BitConverter.GetBytes(12u).CopyTo(flag,1);flag[5]=1;Send(retired,143,flag);
            check(store.FindCharacter(row.Id)!.StateJson==before.StateJson,"cutscene state belongs to the actually registered native connection");
            retired.Phase="Dungeon";retired.DungeonId=7115;retired.MapId=53127;Send(retired,475,[]);
            check(store.FindCharacter(row.Id)!.StateJson==before.StateJson,"an old stream cannot turn a fabricated tutorial scene into level-two experience");
            Send(current,143,flag);check(store.FindCharacter(row.Id)!.StateJson!=before.StateJson,"the real owner's original cutscene flag can still persist");current.Selected=store.FindCharacter(row.Id);
        });
        test("retired native commands cannot publish another actor's scene state",()=>
        {
            retired.Selected=current.Selected;((MemoryStream)retired.Stream!).SetLength(0);Send(retired,191,[1,0]);
            check(!frames(retired).Any(frame=>frame.Class==0&&frame.Op is 3 or 170),"stale scene synchronization cannot emit accepted actor initialization");
            var before=current.Selected!;Send(retired,507,new byte[19]);check(store.FindCharacter(row.Id)!.StateJson==before.StateJson,"stale item action has no durable effect even when its original request is malformed");
            check(new CharStore(cfg,log,output).FindCharacter(row.Id)!.StateJson==current.Selected!.StateJson,"current owner remains consistent with an independent MySQL reader");
        });
        online.TryRemove(row.Id,out _);
    }
}
