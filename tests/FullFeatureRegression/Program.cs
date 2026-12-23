using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FreshRoot;
using MySqlConnector;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
Console.OutputEncoding=new UTF8Encoding(false);
if(args.Contains("--elf-version")||args.Contains("--forest-run")||args.Contains("--defense-run"))SoloLogin.ConfigureRemoteClientDirectory(Path.GetFullPath(
    File.Exists("artifacts/full-audit/resource-profile/applied.json")?"artifacts/full-audit/elf-version-live/客户端":"artifacts/100CN-live/客户端"));
var cfg=new AppConfig();
string connection=MySqlNativeStorage.Connection(cfg);
var db=new MySqlConnectionStringBuilder(connection);
if(db.Server!="127.0.0.1"||db.Port!=33360||!Regex.IsMatch(db.Database,@"^dnf100_audit_\d{8}_\d{6}$"))
    throw new InvalidOperationException("Only fresh local audit schemas are permitted.");
string output=Path.GetFullPath(Path.Combine("artifacts","full-audit","regressions",db.Database));
Directory.CreateDirectory(output);
string resultFile=Path.Combine(output,args.Contains("--ordinary-party")?"ordinary-party-result.json":args.Contains("--maps")?"map-result.json":args.Contains("--inventory")?"inventory-result.json":args.Contains("--npc-favor")?"npc-favor-result.json":args.Contains("--trade")?"trade-result.json":args.Contains("--equipment")?"equipment-result.json":args.Contains("--awakening")?"awakening-result.json":args.Contains("--transport")?"transport-result.json":args.Contains("--channel")?"channel-result.json":args.Contains("--gifts")?"gifts-result.json":args.Contains("--quest-catalog")?"quest-catalog-result.json":args.Contains("--quests")?"quests-result.json":args.Contains("--cargo")?"cargo-result.json":args.Contains("--skills")?"skills-result.json":args.Contains("--auction")?"auction-result.json":args.Contains("--cash-only")?"cash-result.json":args.Contains("--avatar-catalog")?"avatar-result.json":args.Contains("--contracts")?"contract-suite.json":args.Contains("--elf-version")?"elf-version-result.json":"result.json");
if(args.Contains("--avatar-models"))resultFile=Path.Combine(output,"avatar-models-result.json");
else if(args.Contains("--sewing-cart"))resultFile=Path.Combine(output,"sewing-cart-result.json");
else if(args.Contains("--town-interactions"))resultFile=Path.Combine(output,"town-interactions-result.json");
else if(args.Contains("--revival-scenes"))resultFile=Path.Combine(output,"revival-scenes-result.json");
else if(args.Contains("--skin-slots"))resultFile=Path.Combine(output,"skin-slots-result.json");
else if(args.Contains("--gm-projections"))resultFile=Path.Combine(output,"gm-projections-result.json");
else if(args.Contains("--enlightenment-flow"))resultFile=Path.Combine(output,"enlightenment-flow-result.json");
else if(args.Contains("--expert-enchant"))resultFile=Path.Combine(output,"expert-enchant-result.json");
else if(args.Contains("--career-changes"))resultFile=Path.Combine(output,"career-changes-result.json");
else if(args.Contains("--expert-production"))resultFile=Path.Combine(output,"expert-production-result.json");
else if(args.Contains("--early-campaign"))resultFile=Path.Combine(output,"early-campaign-result.json");
else if(args.Contains("--later-campaign"))resultFile=Path.Combine(output,"later-campaign-result.json");
else if(args.Contains("--solo-admission"))resultFile=Path.Combine(output,"solo-admission-result.json");
else if(args.Contains("--avatar-craft"))resultFile=Path.Combine(output,"avatar-craft-result.json");
else if(args.Contains("--avatar-dye"))resultFile=Path.Combine(output,"avatar-dye-result.json");
else if(args.Contains("--pet-beads"))resultFile=Path.Combine(output,"pet-beads-result.json");
else if(args.Contains("--repair-tools"))resultFile=Path.Combine(output,"repair-tools-result.json");
else if(args.Contains("--gold-contracts"))resultFile=Path.Combine(output,"gold-contracts-result.json");
else if(args.Contains("--second-awakening-intros"))resultFile=Path.Combine(output,"second-awakening-intros-result.json");
else if(args.Contains("--second-awakening-chains"))resultFile=Path.Combine(output,"second-awakening-chains-result.json");
else if(args.Contains("--third-awakening-native"))resultFile=Path.Combine(output,"third-awakening-native-result.json");
else if(args.Contains("--first-awakening-stories"))resultFile=Path.Combine(output,"first-awakening-stories-result.json");
else if(args.Contains("--light-upgrades"))resultFile=Path.Combine(output,"light-upgrades-result.json");
else if(args.Contains("--purgatory-flow"))resultFile=Path.Combine(output,"purgatory-flow-result.json");
else if(args.Contains("--purgatory-services"))resultFile=Path.Combine(output,"purgatory-services-result.json");
else if(args.Contains("--danjin-cart"))resultFile=Path.Combine(output,"danjin-cart-result.json");
else if(args.Contains("--king-box"))resultFile=Path.Combine(output,"king-box-result.json");
else if(args.Contains("--account-cargo-upgrades"))resultFile=Path.Combine(output,"account-cargo-upgrades-result.json");
else if(args.Contains("--campaign-supported"))resultFile=Path.Combine(output,"campaign-supported-result.json");
else if(args.Contains("--campaign-cap"))resultFile=Path.Combine(output,"campaign-cap-result.json");
else if(args.Contains("--carving-services"))resultFile=Path.Combine(output,"carving-services-result.json");
else if(args.Contains("--inheritance-services"))resultFile=Path.Combine(output,"inheritance-services-result.json");
else if(args.Contains("--skill-switch"))resultFile=Path.Combine(output,"skill-switch-result.json");
else if(args.Contains("--campaign-endgame"))resultFile=Path.Combine(output,"campaign-endgame-result.json");
else if(args.Contains("--collection-boxes"))resultFile=Path.Combine(output,"collection-boxes-result.json");
else if(args.Contains("--npc-gift-catalog"))resultFile=Path.Combine(output,"npc-gift-catalog-result.json");
else if(args.Contains("--native-options-feedback"))resultFile=Path.Combine(output,"native-options-feedback-result.json");
else if(args.Contains("--social-block-feedback"))resultFile=Path.Combine(output,"social-block-feedback-result.json");
else if(args.Contains("--skin-storage"))resultFile=Path.Combine(output,"skin-storage-result.json");
else if(args.Contains("--skin-services"))resultFile=Path.Combine(output,"skin-services-result.json");
else if(args.Contains("--mailbox-read-recovery"))resultFile=Path.Combine(output,"mailbox-read-recovery-result.json");
else if(args.Contains("--guild-scenes"))resultFile=Path.Combine(output,"guild-scenes-result.json");
else if(args.Contains("--pet-mail"))resultFile=Path.Combine(output,"pet-mail-result.json");
else if(args.Contains("--fusion"))resultFile=Path.Combine(output,"fusion-result.json");
else if(args.Contains("--story-scenes"))resultFile=Path.Combine(output,"story-scenes-result.json");
else if(args.Contains("--skill-prerequisites"))resultFile=Path.Combine(output,"skill-prerequisites-result.json");
else if(args.Contains("--runes"))resultFile=Path.Combine(output,"runes-result.json");
else if(args.Contains("--skill-rank-catalog"))resultFile=Path.Combine(output,"skill-rank-catalog-result.json");
else if(args.Contains("--story-battle-catalog"))resultFile=Path.Combine(output,"story-battle-catalog-result.json");
else if(args.Contains("--story-entry-catalog"))resultFile=Path.Combine(output,"story-entry-catalog-result.json");
else if(args.Contains("--solo-room"))resultFile=Path.Combine(output,"solo-room-result.json");
else if(args.Contains("--elf-jars"))resultFile=Path.Combine(output,"elf-jars-result.json");
else if(args.Contains("--elf-gift-graph"))resultFile=Path.Combine(output,"elf-gift-graph-result.json");
else if(args.Contains("--battlepass-rewards"))resultFile=Path.Combine(output,"battlepass-rewards-result.json");
else if(args.Contains("--battlepass-cart"))resultFile=Path.Combine(output,"battlepass-cart-result.json");
else if(args.Contains("--session-ownership"))resultFile=Path.Combine(output,"session-ownership-result.json");
else if(args.Contains("--tutorial-run"))resultFile=Path.Combine(output,"tutorial-run-result.json");
else if(args.Contains("--level100-party"))resultFile=Path.Combine(output,"level100-party-result.json");
else if(args.Contains("--relay"))resultFile=Path.Combine(output,"relay-result.json");
else if(args.Contains("--defense-run"))resultFile=Path.Combine(output,"defense-run-result.json");
else if(args.Contains("--forest-run"))resultFile=Path.Combine(output,"forest-run-result.json");
else if(args.Contains("--npc-shops")||args.Contains("--npc-shop-catalog"))resultFile=Path.Combine(output,"npc-shop-result.json");
var log=new FileLog(output);
CharStore.InitializeMySql(cfg);
var store=new CharStore(cfg,log,output);
if(store.Counts()==(0,0)) {
    foreach(var (account,name) in new[]{("audit100a","审查甲"),("audit100b","审查乙"),("audit100c","审查丙"),("audit100d","审查丁")}) {
        if(!store.CreateAccount(account,"synthetic-audit-only-password")||store.CreateCharacter(account,name,0,0,1)==null)
            throw new InvalidOperationException("Could not create disposable audit roles.");
    }
}
var game=new GameServer(cfg,store,log);
var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(game)!;
var parties=(PartyHub)typeof(GameServer).GetField("_parties",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(game)!;
var sessions=store.ListAllCharacters().Where(r=>r.AccountId.StartsWith("audit100",StringComparison.Ordinal)).OrderBy(r=>r.Id).Select(row=>new GameSession{
    Authed=true,Account=row.AccountId,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=1,Area=1,GamePort=10019
}).ToArray();
foreach(var session in sessions)online.TryAdd(session.Selected!.Id,session);
int assertions=0;
var results=new List<object>();
void Check(bool condition,string name){assertions++;if(!condition)throw new InvalidOperationException("FAIL "+name);}
void Test(string name,Action test){int before=assertions;var timer=Stopwatch.StartNew();test();results.Add(new{name,assertions=assertions-before,milliseconds=timer.ElapsedMilliseconds});Console.WriteLine("PASS "+name);}
async Task Dispatch(GameSession session,ushort opcode,byte[] body) {
    try {await (Task)typeof(GameServer).GetMethod("DispatchCoreAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(game,[session.Stream,session,"synthetic-audit",opcode,body,null,null])!;}
    catch(TargetInvocationException e)when(e.InnerException!=null){ExceptionDispatchInfo.Capture(e.InnerException).Throw();}
}
byte[] Chat(byte mode,string text,string? target=null) {
    using var memory=new MemoryStream();using var writer=new BinaryWriter(memory);
    writer.Write(mode);writer.Write(new byte[6]);
    NativeSocialText.Write(writer,text,255);
    if(target!=null){NativeSocialText.Write(writer,target,30);writer.Write((byte)0);}
    return memory.ToArray();
}
List<(byte Class,ushort Op,byte[] Body)> Frames(GameSession session) {
    var memory=(MemoryStream)session.Stream!;memory.Position=0;
    var frames=new List<(byte,ushort,byte[])>();
    while(memory.Position<memory.Length){var raw=Wire.ReadServerFrameAsync(memory,CancellationToken.None).GetAwaiter().GetResult();frames.Add((raw[0],BitConverter.ToUInt16(raw,1),raw[16..]));}
    return frames;
}
void Clear(){foreach(var s in sessions){((MemoryStream)s.Stream!).SetLength(0);s.LastChatTick=0;}}
void Send(GameSession s,byte mode,string text,string? target=null)=>Dispatch(s,17,Chat(mode,text,target)).GetAwaiter().GetResult();
var a=sessions[0];var b=sessions[1];var c=sessions[2];var d=sessions[3];
try {
    if(args.Length==2&&args[0]=="--soak") {
        SoakAuditCases.Run(cfg,store,log,output,double.Parse(args[1],System.Globalization.CultureInfo.InvariantCulture));return 0;
    }
    if(!args.Any(argument=>argument.StartsWith("--",StringComparison.Ordinal))) {
    Test("native ordinary Chinese chat reaches only the same public scene",()=>{
        Clear();c.Area=2;d.GamePort=20000;
        Send(a,3,"你好，普通聊天验证");
        Check(Frames(a).Any(f=>f.Op==12),"sender receives one native echo");
        Check(Frames(b).Any(f=>f.Op==12),"same-scene player receives chat");
        Check(!Frames(c).Any(f=>f.Op==12)&&!Frames(d).Any(f=>f.Op==12),"different area/channel do not receive it");
        var body=Frames(b).Single(f=>f.Op==12).Body;
        Check(BitConverter.ToUInt16(body,1)==a.Selected!.Id,"sender actor bound to current role");
        int at=4;Check(NativeSocialText.Read(body,ref at,255,out var text)&&text=="你好，普通聊天验证","Chinese text round trips");
    });
    Test("party chat crosses scenes without reaching nonmembers",()=>{
        Clear();var party=parties.Join(0,a.Account!,(uint)a.Selected!.Id);a.PartyId=party.PartyId;
        parties.Join(party.PartyId,c.Account!,(uint)c.Selected!.Id);c.PartyId=party.PartyId;c.Phase="Dungeon";
        Send(a,2,"队伍频道验证");
        Check(Frames(a).Count(f=>f.Op==12)==1&&Frames(c).Count(f=>f.Op==12)==1,"both real party members receive the line");
        Check(!Frames(b).Any(f=>f.Op==12)&&!Frames(d).Any(f=>f.Op==12),"party line not leaked");
    });
    Test("character whisper reaches its named recipient across channels",()=>{
        Clear();Send(a,1,"私聊中文测试",d.Selected!.Name);
        Check(Frames(d).Count(f=>f.Op==65)==1,"target receives native private notice");
        Check(Frames(a).Count(f=>f.Op==12)==1,"sender receives private-only echo");
        Check(!Frames(b).Any(f=>f.Op is 12 or 65)&&!Frames(c).Any(f=>f.Op is 12 or 65),"private text not broadcast");
    });
    Test("one-to-one conversation uses native peer field",()=>{
        Clear();Send(a,38,"对话窗口测试",b.Selected!.Name);
        var reply=Frames(a).Single(f=>f.Op==65).Body;int at=2;
        Check(NativeSocialText.Read(reply,ref at,30,out var origin)&&origin==a.Selected!.Name,"sender name correct");at++;
        Check(NativeSocialText.Read(reply,ref at,255,out var line)&&line=="对话窗口测试","conversation text correct");
        Check(NativeSocialText.Read(reply,ref at,16,out _)&&NativeSocialText.Read(reply,ref at,30,out var peer)&&peer==b.Selected.Name,"conversation partner is recipient");
    });
    Test("offline private recipient produces native failure without a fake success",()=>{
        Clear();Send(a,1,"离线测试","不存在的角色");
        var reply=Frames(a).Single(f=>f.Op==65).Body;
        Check(reply[1]==21,"native unavailable status returned");
        Check(sessions.Skip(1).All(s=>!Frames(s).Any(f=>f.Op is 12 or 65)),"no other player receives failed private message");
    });
    Test("native role friend add and remove persist in MySQL without trusting request actor",()=>{
        byte[] Request(ushort op,string name) {
            using var buffer=new MemoryStream();using var writer=new BinaryWriter(buffer);
            if(op==290)writer.Write((ushort)65500);
            writer.Write((byte)0);NativeSocialText.Write(writer,name,30);return buffer.ToArray();
        }
        Clear();Dispatch(a,290,Request(290,b.Selected!.Name)).GetAwaiter().GetResult();
        Check(Frames(a).Single(f=>f.Class==1&&f.Op==290).Body[0]==1,"native add succeeds");
        Check(store.RoleFriends(a.Selected!).Single().Id==b.Selected.Id,"friend belongs to authenticated actor");
        var reload=new CharStore(cfg,log,output);
        Check(reload.RoleFriends(reload.FindCharacter(a.Selected!.Id)!).Single().Id==b.Selected.Id,"friend survives reopening MySQL state");
        var list=Frames(a).Single(f=>f.Op==273).Body;
        Check(BitConverter.ToInt32(list,4)==1&&BitConverter.ToUInt16(list,9)>0,"list includes online presence and exactly one entry");
        Clear();Dispatch(a,290,Request(290,b.Selected.Name)).GetAwaiter().GetResult();
        Check(store.RoleFriends(a.Selected!).Length==1,"duplicate add never duplicates relation");
        Clear();Dispatch(a,291,Request(291,b.Selected.Name)).GetAwaiter().GetResult();
        Check(Frames(a).Single(f=>f.Class==1&&f.Op==291).Body[0]==1&&store.RoleFriends(a.Selected!).Length==0,"delete removes only selected relation");
        Clear();Dispatch(a,290,Request(290,a.Selected!.Name)).GetAwaiter().GetResult();
        Check(Frames(a).Single(f=>f.Class==1&&f.Op==290).Body[0]==0,"self friendship refused");
    });
    Test("chat rejects malformed targets and stale sender identities",()=>{
        Clear();var stale=new GameSession{Authed=true,Account=a.Account,Selected=a.Selected,Stream=new MemoryStream(),Phase="Town",Town=1,Area=1,GamePort=10019};
        Dispatch(stale,17,Chat(3,"旧连接不能发言")).GetAwaiter().GetResult();
        Check(sessions.All(s=>!Frames(s).Any(f=>f.Op is 12 or 65)),"replaced connection cannot impersonate live role");
        var invalid=Chat(1,"错误目标",b.Selected!.Name);invalid[^1]=200;
        Dispatch(a,17,invalid).GetAwaiter().GetResult();
        Check(!Frames(b).Any(f=>f.Op==65)&&Frames(a).Any(f=>f.Op==65&&f.Body[1]==21),"foreign group target refused");
        Clear();var broken=Chat(3,"畸形消息");broken[7]=255;Dispatch(a,17,broken).GetAwaiter().GetResult();
        Check(sessions.All(s=>!Frames(s).Any(f=>f.Op is 12 or 65)),"oversized length rejected without partial delivery");
    });
    Test("native role friend presence follows return to character selection and reconnect",()=>{
        byte[] Friend(ushort opcode) {
            using var bytes=new MemoryStream();using var writer=new BinaryWriter(bytes);
            if(opcode==290)writer.Write((ushort)0);writer.Write((byte)0);NativeSocialText.Write(writer,b.Selected!.Name,30);return bytes.ToArray();
        }
        Clear();Dispatch(a,290,Friend(290)).GetAwaiter().GetResult();int actor=b.Selected!.Id;
        b.Roster=store.ListCharacters(b.Account!);Dispatch(b,7,[]).GetAwaiter().GetResult();
        var offline=Frames(a).Last(frame=>frame.Op==273).Body;
        Check(BitConverter.ToInt32(offline,4)==1&&BitConverter.ToUInt16(offline,9)==0,"friend is announced offline immediately after native return-selection");
        Clear();b.Selected=store.FindCharacter(actor);b.Phase="Town";online.TryAdd(actor,b);
        var refresh=(Task)typeof(GameServer).GetMethod("RefreshFriendPresenceAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(game,[actor])!;
        refresh.GetAwaiter().GetResult();
        Check(BitConverter.ToUInt16(Frames(a).Single(frame=>frame.Op==273).Body,9)>0,"friend presence returns only after a new actual online role binding");
        Clear();Dispatch(a,291,Friend(291)).GetAwaiter().GetResult();
    });
    Test("account blacklist suppresses public and private delivery",()=>{
        store.SetAdventureGroup(a.Account!,"审查冒险甲");store.SetAdventureGroup(b.Account!,"审查冒险乙");
        string reason;var blocked=store.UpdateBlockList(b.Selected!,118,a.Selected!.Name,0,"","",out reason);
        if(blocked==null&&!store.BlocksSpeaker(b.Selected!,a.Selected))throw new InvalidOperationException(reason);
        Clear();Send(a,3,"屏蔽公开测试");Check(!Frames(b).Any(f=>f.Op==12),"blacklist suppresses ordinary message");
        Clear();Send(a,1,"屏蔽私聊测试",b.Selected!.Name);Check(!Frames(b).Any(f=>f.Op==65),"blacklist suppresses named message");
        Check(Frames(a).Single(f=>f.Op==65).Body[1]==21,"blocked recipient gives no identity-leaking distinction");
        store.UpdateBlockList(b.Selected!,119,a.Selected.Name,0,"","",out _);
    });
    Test("adventure whisper resolves current role and truncates only the display label",()=>{
        Clear();store.SetAdventureGroup(a.Account!,"审查冒险团名称过长测试");
        Send(a,68,"冒险团私聊", "审查冒险乙");
        Check(Frames(b).Count(f=>f.Op==65)==1,"account name resolves to current online character");
        var body=Frames(b).Single(f=>f.Op==65).Body;int at=2;
        NativeSocialText.Read(body,ref at,30,out _);at++;NativeSocialText.Read(body,ref at,255,out _);
        Check(NativeSocialText.Read(body,ref at,16,out var display)&&display.Length>0,"native fixed-size adventure field bounded");
    });
    Test("native guild details returns a defined failure for a missing guild",()=>{
        Clear();using var request=new MemoryStream();using var writer=new BinaryWriter(request);
        NativeSocialText.Write(writer,"全检不存在公会",49);
        Dispatch(a,737,request.ToArray()).GetAwaiter().GetResult();
        Check(Frames(a).SingleOrDefault(f=>f.Class==1&&f.Op==737).Body is {Length:>=1},"details request always produces its native reply");
    });
    GuildAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    }
    if(args.Contains("--author-update"))AuthorUpdateAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--avatar-models"))AvatarModelAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--pet-mail"))PetMailAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--fusion"))FusionAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--story-scenes"))StoryEntryAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames,true,true);
    else if(args.Contains("--skill-prerequisites"))SkillPrerequisiteAuditCases.Run(store,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--runes"))RuneAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--skill-rank-catalog"))SkillRankCatalogAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--story-battle-catalog"))StoryEntryAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames,true);
    else if(args.Contains("--story-entry-catalog"))StoryEntryAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--solo-room"))SoloRoomAuditCases.Run(store,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--elf-jars"))ElfJarAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--elf-gift-graph"))ElfGiftGraphAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--battlepass-rewards"))BattlePassRewardAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--battlepass-cart"))BattlePassCartAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--session-ownership"))SessionOwnershipAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--tutorial-run"))TutorialRunAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--level100-party"))Level100PartyAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--relay"))RelayAuditCases.Run(store,game,online,Test,Check);
    else if(args.Contains("--defense-run"))DefenseRunAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--forest-run"))ForestRunAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--npc-shops")||args.Contains("--npc-shop-catalog"))NpcShopAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames,args.Contains("--npc-shop-catalog"));
    else if(args.Contains("--ordinary-party"))OrdinaryPartyAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--maps"))MapWireAuditCases.Run(output,Test,Check);
    else if(args.Contains("--inventory"))InventoryAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--npc-favor"))NpcFavorAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--trade"))PlayerTradeAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--equipment"))EquipmentAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--awakening"))AwakeningAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--transport"))TransportAuditCases.Run(cfg,game,Test,Check);
    else if(args.Contains("--channel"))ChannelAuditCases.Run(cfg,store,log,Test,Check);
    else if(args.Contains("--gifts"))GiftAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--quest-catalog"))QuestRewardCatalogCases.Run(cfg,store,log,output,Test,Check);
    else if(args.Contains("--quests"))QuestAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--cargo"))CargoAuditCases.Run(cfg,store,log,output,Test,Check);
    else if(args.Contains("--skills"))SkillAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--auction"))AuctionAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--elf-version"))ElfVersionAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--contracts"))ContractAuditCases.Run(cfg,store,log,output,game,online,Test,Check);
    else if(args.Contains("--avatar-catalog"))CashAvatarCatalogCases.Run(cfg,store,log,output,Test,Check);
    else if(args.Contains("--sewing-cart"))SewingCartAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--town-interactions"))TownInteractionAuditCases.Run(store,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--revival-scenes"))RevivalSceneAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--skin-slots"))SkinSlotAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--gm-projections"))GmProjectionAuditCases.Run(cfg,store,log,output,game,Test,Check);
    else if(args.Contains("--enlightenment-flow"))EnlightenmentFlowAuditCases.Run(cfg,store,log,output,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--expert-enchant"))ExpertEnchantAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--career-changes"))CareerChangeAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--expert-production"))ExpertProductionAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--early-campaign"))EarlyCampaignAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--later-campaign"))EarlyCampaignAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames,later:true);
    else if(args.Contains("--solo-admission"))SoloAdmissionAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--avatar-craft"))AvatarCraftAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--avatar-dye"))AvatarDyeAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--pet-beads"))PetBeadAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--repair-tools"))RepairToolAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--gold-contracts"))GoldContractAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--second-awakening-intros"))SecondAwakeningIntroAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--second-awakening-chains"))SecondAwakeningChainAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--third-awakening-native"))ThirdAwakeningTrialAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--first-awakening-stories"))FirstAwakeningStoryAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--light-upgrades"))LightUpgradeAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--purgatory-flow"))PurgatoryFlowAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--purgatory-services"))PurgatoryFlowAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames,services:true);
    else if(args.Contains("--danjin-cart"))DanjinCartAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--king-box"))KingBoxAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--account-cargo-upgrades"))AccountCargoUpgradeAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--campaign-supported"))EarlyCampaignAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames,later:true,fatigueSupport:true);
    else if(args.Contains("--campaign-cap"))EarlyCampaignAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames,later:true,fatigueSupport:true,toCap:true);
    else if(args.Contains("--carving-services"))CarvingAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--inheritance-services"))InheritanceAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--skill-switch"))SkillSwitchAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--campaign-endgame"))EarlyCampaignAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames,later:true,fatigueSupport:true,toCap:true,endgame:true);
    else if(args.Contains("--collection-boxes"))CollectBoxAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--npc-gift-catalog"))NpcGiftCatalogAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--native-options-feedback"))NativeSaveFeedbackAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--social-block-feedback"))NativeSaveFeedbackAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames,blocks:true);
    else if(args.Contains("--skin-storage"))SkinStorageAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--skin-services"))SkinStorageAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames,catalog:false);
    else if(args.Contains("--mailbox-read-recovery"))MailboxReadAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else if(args.Contains("--guild-scenes"))GuildSceneAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    else CashCartAuditCases.Run(cfg,store,log,output,game,online,Test,Check,Dispatch,Frames);
    File.WriteAllText(resultFile,JsonSerializer.Serialize(new{passed=true,assertions,tests=results},new JsonSerializerOptions{WriteIndented=true}));
    Console.WriteLine($"PASS full audit suite: {results.Count} groups, {assertions} assertions");return 0;
}
catch(Exception error) {
    File.WriteAllText(resultFile,JsonSerializer.Serialize(new{passed=false,assertions,tests=results,error=error.Message},new JsonSerializerOptions{WriteIndented=true}));
    Console.Error.WriteLine(error);return 1;
}
