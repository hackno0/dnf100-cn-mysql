using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using FreshRoot;
using MySqlConnector;

internal static class GuildAuditCases
{
    internal static void Run(AppConfig cfg,CharStore store,FileLog log,string output,GameServer game,
        ConcurrentDictionary<int,GameSession> online,Action<string,Action> test,Action<bool,string> check,
        Func<GameSession,ushort,byte[],Task> dispatch,
        Func<GameSession,List<(byte Class,ushort Op,byte[] Body)>> frames)
    {
        string suffix=Guid.NewGuid().ToString("N")[..8];
        var sessions=new List<GameSession>();
        foreach(var letter in new[]{"a","b","c","d"}) {
            string account="guild"+letter+suffix,name="会"+letter+suffix;
            if(!store.CreateAccount(account,"synthetic-guild-only")||store.CreateCharacter(account,name,0,0,1)==null)throw new InvalidOperationException("Guild fixture failed");
            var row=store.ListCharacters(account).Single();store.SetLevel(account,row.Id,10);row=store.SetGold(account,row.Id,500000)!;
            var session=new GameSession{Authed=true,Account=account,Selected=row,Stream=new MemoryStream(),Phase="Town",Town=1,Area=1,GamePort=10019};
            online.TryAdd(row.Id,session);sessions.Add(session);
        }
        var a=sessions[0];var b=sessions[1];var c=sessions[2];var d=sessions[3];
        string guildName="审会"+suffix;
        byte group=((byte[])typeof(GameServer).GetMethod("ChannelOp1For",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(game,[a])!)[7];
        byte[] Text(string value,int prefix=-1,string? second=null) {
            using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);
            if(prefix>=0)writer.Write((byte)prefix);NativeSocialText.Write(writer,value,240);
            if(second!=null)NativeSocialText.Write(writer,second,240);return stream.ToArray();
        }
        byte[] Decision(GameSession target,bool approve=true) {
            using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);
            writer.Write(target.Selected!.Id);if(approve)writer.Write(group);else writer.Write((uint)group);return stream.ToArray();
        }
        void Clear(){foreach(var s in sessions){((MemoryStream)s.Stream!).SetLength(0);s.LastChatTick=0;}}
        void Send(GameSession s,ushort op,byte[] body)=>dispatch(s,op,body).GetAwaiter().GetResult();
        byte[] Reply(GameSession s,ushort op)=>frames(s).Last(f=>f.Class==1&&f.Op==op).Body;
        CharStore Reload()=>new(cfg,log,output);
        test("native guild creation verifies confirmation and charges once",()=>{
            Clear();Send(a,156,Text(guildName));check(Reply(a,156)[0]==1,"guild name check accepts eligible fixture");
            Send(a,733,Text(guildName,0));Send(a,68,BitConverter.GetBytes(1));
            check(Reply(a,68)[0]==1&&store.GuildFor(a.Selected,DateTimeOffset.UtcNow)?.Group.Name==guildName,"native guild is created");
            check(CharStore.GetGold(a.Selected!)==200000,"exact creation fee deducted");
            Send(a,68,BitConverter.GetBytes(1));check(Reply(a,68)[0]==0&&CharStore.GetGold(a.Selected!)==200000,"confirmation cannot debit twice");
            check(Reload().GuildFor(a.Selected,DateTimeOffset.UtcNow)?.Group.Leader==a.Selected!.Id,"guild and wallet durable together");
        });
        test("cross-account guild application is durable and requires approval",()=>{
            Clear();Send(b,348,Text(guildName,second:"希望加入测试"));
            check(Reply(b,348)[0]==1,"another account can submit application");
            check(store.GuildFor(b.Selected,DateTimeOffset.UtcNow)==null,"pending applicant is not a member");
            check(Reload().GuildApplications(a.Selected!)?.Single().Row.Id==b.Selected!.Id,"pending application survives reopening MySQL");
            Send(b,348,Text(guildName,second:"重复提交"));check(store.GuildApplications(a.Selected!)!.Length==1,"duplicate request keeps one original application");
            Send(c,350,Decision(b));check(Reply(c,350)[0]==0&&store.GuildFor(b.Selected,DateTimeOffset.UtcNow)==null,"outsider cannot approve another player");
            Send(a,350,Decision(b));check(Reply(a,350)[0]==1,"leader approves cross-account member");
            check(store.GuildFor(b.Selected,DateTimeOffset.UtcNow)?.Group.Name==guildName&&frames(b).Any(f=>f.Op==58),"new member receives native joined notice");
            check(store.GuildApplications(a.Selected!)!.Length==0&&Reload().GuildFor(b.Selected,DateTimeOffset.UtcNow)!=null,"approval atomically consumes application and persists membership");
            Send(a,350,Decision(b));check(Reply(a,350)[0]==0&&store.GuildFor(a.Selected,DateTimeOffset.UtcNow)!.Members.Length==2,"duplicate approval adds no member or reward");
        });
        test("native guild search and member lists use real online state",()=>{
            Clear();Send(c,1445,Text(guildName,0));check(Reply(c,1445)[0]==1&&BitConverter.ToUInt32(Reply(c,1445),1)==1,"exact guild search finds one result");
            Send(c,737,Text(guildName));check(Reply(c,737)[0]==1,"public guild detail works without membership");
            b.GamePort=20000;Send(a,140,BitConverter.GetBytes(0x12345678u));
            using var memory=new MemoryStream(Reply(a,140));using var reader=new BinaryReader(memory);
            string Read()=>Encoding.GetEncoding(54936).GetString(reader.ReadBytes(reader.ReadInt32()));
            check(reader.ReadByte()==1&&reader.ReadInt32()==store.GuildFor(a.Selected,DateTimeOffset.UtcNow)!.Group.Id,"member page identity");
            check(Read()==guildName&&reader.ReadUInt16()==2&&reader.ReadUInt16()==2,"native page total and row count");
            var channels=new Dictionary<int,byte>();
            for(int i=0;i<2;i++) {
                int actor=reader.ReadInt32();Read();Read();check(reader.ReadUInt16()==10,"member level is not actor identifier");
                reader.ReadByte();reader.ReadByte();reader.ReadByte();reader.ReadByte();channels[actor]=reader.ReadByte();
                reader.ReadByte();reader.ReadByte();reader.ReadByte();reader.ReadUInt32();reader.ReadUInt32();reader.ReadByte();Read();
                reader.ReadByte();reader.ReadByte();reader.ReadUInt16();reader.ReadUInt32();reader.ReadUInt32();reader.ReadUInt32();reader.ReadUInt16();
            }
            check(channels.Count==2&&channels.Values.All(v=>v!=255),"both online accounts are represented as online");
            check(reader.ReadUInt32()==0x12345678&&memory.Position==memory.Length,"native member reference and exact field layout");
            online.TryRemove(b.Selected!.Id,out _);Clear();Send(a,140,BitConverter.GetBytes(0u));
            var view=store.GuildFor(a.Selected,DateTimeOffset.UtcNow)!;
            var page=Packets.GuildMemberPages(view,0,group,id=>id==a.Selected!.Id?(group,(byte)1):null).Single().Body;
            check(page.AsSpan().IndexOf(Encoding.GetEncoding(54936).GetBytes(b.Selected.Name))>=0,"offline member remains in roster");
            online.TryAdd(b.Selected.Id,b);
        });
        test("guild chat crosses channels and never reaches nonmembers",()=>{
            Clear();using var body=new MemoryStream();using var writer=new BinaryWriter(body);
            writer.Write((byte)6);writer.Write(new byte[6]);NativeSocialText.Write(writer,"跨频道公会中文",255);
            Send(a,17,body.ToArray());
            check(frames(a).Count(f=>f.Op==12&&f.Body[0]==6)==1&&frames(b).Count(f=>f.Op==12&&f.Body[0]==6)==1,"both real members receive one guild line");
            check(!frames(c).Any(f=>f.Op==12&&f.Body[0]==6)&&!frames(d).Any(f=>f.Op==12&&f.Body[0]==6),"guild text not broadcast to outsiders");
            int earned=store.GuildFor(a.Selected,DateTimeOffset.UtcNow)!.Self.Points;
            Clear();Send(a,17,body.ToArray());check(store.GuildFor(a.Selected,DateTimeOffset.UtcNow)!.Self.Points==earned,"daily speech contribution credited once");
        });
        test("guild membership management honors current leader across accounts",()=>{
            Clear();Send(b,153,Text(a.Selected!.Name,group));check(Reply(b,153)[0]==0,"ordinary member cannot expel leader");
            Send(a,155,Text(b.Selected!.Name,0));check(Reply(a,155)[0]==1&&store.GuildFor(b.Selected,DateTimeOffset.UtcNow)!.Group.Leader==b.Selected.Id,"leadership transfer works across accounts");
            check(frames(b).Any(f=>f.Op==127&&f.Body.SequenceEqual(new byte[]{1})),"new leader receives real rank update");
            Send(a,154,Text("越权公告"));check(Reply(a,154)[0]==0,"former leader cannot change announcement");
            Send(b,153,Text(a.Selected!.Name,group));check(Reply(b,153)[0]==1&&store.GuildFor(a.Selected,DateTimeOffset.UtcNow)==null,"new leader can expel former leader");
            var departure=Reply(b,153);int at=2;
            check(departure[1]==group&&NativeSocialText.Read(departure,ref at,30,out var departedGuild)&&departedGuild==guildName&&departure[at++]==0&&
                NativeSocialText.Read(departure,ref at,30,out var departedRole)&&departedRole==a.Selected.Name&&at==departure.Length,"departure uses origin region, guild name and target name in the native order");
            check(frames(a).Any(f=>f.Op==151),"expelled online member receives native exit");
            Send(a,348,Text(guildName));check(Reply(a,348)[0]==1,"expulsion does not invent a voluntary-leave cooldown");
            Send(a,349,BitConverter.GetBytes(store.GuildFor(b.Selected,DateTimeOffset.UtcNow)!.Group.Id));
        });
        test("cancel and deny native guild applications clear pending state",()=>{
            Clear();Send(c,348,Text(guildName,second:"取消测试"));
            int id=store.GuildFor(b.Selected,DateTimeOffset.UtcNow)!.Group.Id;
            Send(c,349,BitConverter.GetBytes(id));check(Reply(c,349)[0]==1&&store.PendingGuildApplication(c.Selected!,DateTimeOffset.UtcNow)==null,"applicant can cancel own pending application");
            Send(c,348,Text(guildName,second:"拒绝测试"));Send(b,351,Decision(c,false));
            check(Reply(b,351)[0]==1&&store.GuildFor(c.Selected,DateTimeOffset.UtcNow)==null,"denial does not grant membership");
            check(Reload().PendingGuildApplication(c.Selected!,DateTimeOffset.UtcNow)==null,"denied pending state durably removed");
        });
        test("native guild invitation decline never reports a successful join",()=>{
            Clear();c.GamePort=b.GamePort;Send(b,151,Text(c.Selected!.Name,group));
            check(Reply(b,151)[0]==1&&frames(c).Count(f=>f.Op==147)==1,"leader sends one native invitation");
            using(var memory=new MemoryStream(frames(c).Single(f=>f.Op==147).Body))using(var reader=new BinaryReader(memory)) {
                string Read()=>Encoding.GetEncoding(54936).GetString(reader.ReadBytes(reader.ReadInt32()));
                check(Read()==guildName&&Read()==b.Selected!.Name,"invitation identifies real guild and inviter");Read();
                check(reader.ReadUInt32()==0&&reader.ReadUInt16()==1,"invitation attendance is zero rather than guild level");
            }
            Send(c,152,[0]);
            check(!frames(c).Any(f=>f.Class==1&&f.Op==152)&&frames(b).Any(f=>f.Op==148&&f.Body[0]==0),"decline has no false-success join confirmation");
            check(store.GuildFor(c.Selected,DateTimeOffset.UtcNow)==null,"decline does not write membership");
        });
        test("guild invitations are invalid after leaving character selection",()=>{
            Clear();Send(b,151,Text(c.Selected!.Name,group));
            int actor=c.Selected!.Id;Send(c,7,[]);
            c.Selected=store.FindCharacter(actor);c.Phase="Town";online.TryAdd(actor,c);Clear();Send(c,152,[1]);
            check(Reply(c,152)[0]==0&&store.GuildFor(c.Selected,DateTimeOffset.UtcNow)==null,"selection lifecycle invalidates old invitation");
        });
        test("guild invitation expiry and acceptance commit exactly once",()=>{
            Clear();Send(b,151,Text(c.Selected!.Name,group));
            Thread.Sleep(15100);Send(c,152,[1]);check(Reply(c,152)[0]==0&&store.GuildFor(c.Selected,DateTimeOffset.UtcNow)==null,"expired invitation cannot grant membership");
            Clear();Send(b,151,Text(c.Selected!.Name,group));Send(c,152,[1]);
            check(Reply(c,152)[0]==1&&frames(b).Any(f=>f.Op==148&&f.Body[0]==1),"accepted invitation reports success to both real participants");
            check(Reload().GuildFor(c.Selected,DateTimeOffset.UtcNow)?.Group.Name==guildName,"invited membership is durable");
            Send(c,152,[1]);check(Reply(c,152)[0]==0&&store.GuildFor(b.Selected,DateTimeOffset.UtcNow)!.Members.Length==2,"repeated answer cannot add another member");
        });
        test("MySQL failure leaves guild application and membership unchanged",()=>{
            Clear();Send(d,348,Text(guildName,second:"事务失败测试"));
            var options=new MySqlConnectionStringBuilder(MySqlNativeStorage.Connection(cfg));
            void Fault(string sql) {
                var info=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(string part in new[]{"exec","-i","dnf100-stage1-mysql","sh","-c","MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" exec mysql -uroot "+options.Database})info.ArgumentList.Add(part);
                using var child=Process.Start(info)!;child.StandardInput.WriteLine(sql);child.StandardInput.Close();child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
                if(!child.WaitForExit(20000)||child.ExitCode!=0)throw new InvalidOperationException("Synthetic guild trigger setup failed");
            }
            Fault("CREATE TRIGGER audit_guild_reject BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic guild failure';");
            try {
                Send(b,350,Decision(d));check(Reply(b,350)[0]==0,"native approval reports persistence rejection");
                check(store.GuildFor(d.Selected,DateTimeOffset.UtcNow)==null&&Reload().GuildFor(d.Selected,DateTimeOffset.UtcNow)==null,"neither memory nor MySQL gains partial membership");
                check(Reload().GuildApplications(b.Selected!)!.Single().Row.Id==d.Selected!.Id,"application remains available after failed approval");
            }finally{Fault("DROP TRIGGER IF EXISTS audit_guild_reject;");}
            Clear();Send(b,350,Decision(d));check(Reply(b,350)[0]==1&&Reload().GuildFor(d.Selected,DateTimeOffset.UtcNow)!=null,"same application succeeds once after storage recovers");
        });
        test("voluntary guild leave preserves next-day cooldown in MySQL",()=>{
            Clear();Send(d,153,Text("",0));check(Reply(d,153)[0]==1&&store.GuildFor(d.Selected,DateTimeOffset.UtcNow)==null,"member voluntarily leaves");
            Send(d,348,Text(guildName));check(Reply(d,348)[0]==0,"same-day voluntary rejoin refused");
            check(!Reload().SubmitGuildApplication(d.Selected!,guildName,"",group,DateTimeOffset.UtcNow).Ok,"voluntary cooldown survives reopening MySQL");
        });
        test("guild lifetime contribution is independent from monthly reset",()=>{
            var now=DateTimeOffset.UtcNow;
            var progress=GuildCN.Earn(GuildCN.Roll(new GuildMember(),now),100);
            var next=GuildCN.Roll(progress,now.AddMonths(1));
            check(next.Monthly==0&&next.Total==100,"monthly reset preserves earned lifetime contribution");
            var legacy=GuildCN.Roll(new GuildMember(Points:200,Monthly:500),now);
            check(legacy.Total==500,"legacy records retain the known contribution floor without creating extra currency");
        });
        foreach(var session in sessions)online.TryRemove(session.Selected!.Id,out _);
    }
}
