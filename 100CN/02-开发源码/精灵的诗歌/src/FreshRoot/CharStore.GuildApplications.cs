#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    private bool GuildActorCurrent(CharRow row)=>_file.Characters.Any(c=>c.Id==row.Id&&c.AccountId==row.AccountId&&c==row);
    private GuildDirectoryEntry? GuildDirectory(GuildBook book,int id,DateTimeOffset now)
    {
        if(!book.Groups.TryGetValue(id,out var group)||_file.Characters.FirstOrDefault(c=>c.Id==group.Leader) is not {} leader)return null;
        return new(GuildCN.Roll(group,now.ToUnixTimeSeconds()),leader,
            _file.Characters.Count(c=>book.People.GetValueOrDefault(c.Id)?.Guild==id));
    }
    internal GuildDirectoryEntry? FindGuild(string name,DateTimeOffset now)
    {
        lock(_gate) {
            if(_file.Guilds is not {} book)return null;
            var matches=book.Groups.Values.Where(g=>string.Equals(g.Name,name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            return matches.Length==1?GuildDirectory(book,matches[0].Id,now):null;
        }
    }
    internal (int Total,GuildDirectoryEntry[] Rows) SearchGuilds(byte mode,string name,uint tags,byte page,DateTimeOffset now)
    {
        lock(_gate) {
            if(_file.Guilds is not {} book)return (0,[]);
            var rows=book.Groups.Keys.Select(id=>GuildDirectory(book,id,now)).OfType<GuildDirectoryEntry>().Where(row=>mode switch {
                0=>string.Equals(row.Group.Name,name,StringComparison.OrdinalIgnoreCase),
                1=>string.Equals(row.Leader.Name,name,StringComparison.Ordinal),
                2=>tags==0||(row.Group.Tags&tags)!=0,_=>false
            }).OrderBy(row=>row.Group.Id).ToArray();
            return (rows.Length,rows.Skip(page*10).Take(10).ToArray());
        }
    }
    internal GuildDirectoryEntry? PendingGuildApplication(CharRow row,DateTimeOffset now)
    {
        lock(_gate) {
            if(!GuildActorCurrent(row)||_file.Guilds is not {} book)return null;
            foreach(var application in (book.Applications?.Values??Enumerable.Empty<GuildApplication>())
                .Where(a=>a.Character==row.Id&&a.Account==row.AccountId).OrderBy(a=>a.Created).ThenBy(a=>a.Guild))
                if(GuildDirectory(book,application.Guild,now) is {} guild)return guild;
            return null;
        }
    }
    internal (CharRow Row,GuildApplication Application)[]? GuildApplications(CharRow row)
    {
        lock(_gate) {
            if(!GuildActorCurrent(row)||_file.Guilds is not {} book||
                !book.Groups.TryGetValue(book.People.GetValueOrDefault(row.Id)?.Guild??0,out var group)||group.Leader!=row.Id)return null;
            return (book.Applications?.Values??Enumerable.Empty<GuildApplication>()).Where(a=>a.Guild==group.Id)
                .OrderBy(a=>a.Created).ThenBy(a=>a.Character).Select(a=>(Row:_file.Characters.FirstOrDefault(c=>c.Id==a.Character&&c.AccountId==a.Account),Application:a))
                .Where(a=>a.Row!=null).Select(a=>(a.Row!,a.Application)).Take(128).ToArray();
        }
    }
    private bool SaveGuildBook(GuildBook book)
    {
        var next=_file.Stage();next.Guilds=book;
        try {SaveFile(next);return true;}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or MySqlConnector.MySqlException or InvalidOperationException) {
            _log.Write("guild persistence rejected type="+error.GetType().Name);return false;
        }
    }
    private static void RemoveGuildApplications(GuildBook book,int character)
    {
        foreach(var key in book.Applications!.Where(p=>p.Value.Character==character).Select(p=>p.Key).ToArray())book.Applications!.Remove(key);
    }
    internal GuildApplicationReply SubmitGuildApplication(CharRow expected,string name,string message,byte group,DateTimeOffset now)
    {
        lock(_gate) {
            GuildApplicationReply No(string reason)=>new(false,reason);
            if(!GuildActorCurrent(expected))return No("角色资料已更新，请重新操作。");
            if(!GuildCN.ValidName(name)||message.Length>0&&!GuildCN.Line(message,240))return No("公会名或申请留言无效。");
            if(_file.Guilds is not {} current)return No("未找到该公会。");
            var matches=current.Groups.Values.Where(g=>string.Equals(g.Name,name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if(matches.Length!=1||GuildDirectory(current,matches[0].Id,now) is not {} directory)return No("未找到该公会。");
            var member=GuildCN.Roll(current.People.GetValueOrDefault(expected.Id)??new(),now);
            if(member.Guild!=0)return member.Guild==directory.Group.Id?new(true,"已在该公会。",directory,true,expected):No("本角色已加入其他公会。");
            if(member.Left>=GuildCN.Period(now).Day)return No("退出公会后，次日早上 6 点才能重新加入。");
            if(directory.Group.JoinMode>1)return No("该公会暂不接受申请。");
            if(directory.Members>=GuildCN.MemberLimit)return No("公会人数已满。");
            var book=current.Copy();
            if(directory.Group.JoinMode==1) {
                book.People[expected.Id]=member with {Guild=directory.Group.Id,Memo="",SoloGoal=false};
                RemoveGuildApplications(book,expected.Id);
                if(!SaveGuildBook(book))return No("保存失败，本次未加入公会，请稍后重试。");
                return new(true,"已加入公会。",directory with {Members=directory.Members+1},true,expected);
            }
            string key=$"{directory.Group.Id}:{expected.Id}";
            if(book.Applications!.TryGetValue(key,out var existing)) {
                if(existing.Account!=expected.AccountId)return No("申请归属异常。");
                return new(true,"申请已提交，等待会长批准。",directory);
            }
            if(book.Applications.Count(a=>a.Value.Character==expected.Id)>=GuildCN.ApplicationLimit)return No("待处理申请已达到上限。");
            book.Applications[key]=new(directory.Group.Id,expected.Id,expected.AccountId,message,group,now.ToUnixTimeSeconds());
            return SaveGuildBook(book)?new(true,"申请已提交，等待会长批准。",directory):No("保存失败，本次未提交申请，请稍后重试。");
        }
    }
    internal bool CancelGuildApplication(CharRow expected,int guild)
    {
        lock(_gate) {
            if(!GuildActorCurrent(expected)||_file.Guilds is not {} current||
                current.Applications?.GetValueOrDefault($"{guild}:{expected.Id}") is not {} pending||pending.Account!=expected.AccountId)return false;
            var book=current.Copy();book.Applications!.Remove($"{guild}:{expected.Id}");return SaveGuildBook(book);
        }
    }
    internal GuildApplicationReply DecideGuildApplication(CharRow expected,int target,byte group,bool approve,DateTimeOffset now)
    {
        lock(_gate) {
            GuildApplicationReply No(string reason)=>new(false,reason);
            if(!GuildActorCurrent(expected)||_file.Guilds is not {} current||target==expected.Id||
                !current.Groups.TryGetValue(current.People.GetValueOrDefault(expected.Id)?.Guild??0,out var guild)||guild.Leader!=expected.Id)
                return No("只有会长可以处理申请。");
            string key=$"{guild.Id}:{target}";
            if(current.Applications?.GetValueOrDefault(key) is not {} pending||pending.Group!=group||
                _file.Characters.FirstOrDefault(c=>c.Id==target&&c.AccountId==pending.Account) is not {} row)
                return No("未找到该角色的有效申请。");
            var member=GuildCN.Roll(current.People.GetValueOrDefault(target)??new(),now);
            if(approve&&(member.Guild!=0||member.Left>=GuildCN.Period(now).Day))return No("该角色当前不能加入公会。");
            var directory=GuildDirectory(current,guild.Id,now)!;
            if(approve&&directory.Members>=GuildCN.MemberLimit)return No("公会人数已满。");
            var book=current.Copy();
            if(approve) {
                book.People[target]=member with {Guild=guild.Id,Memo="",SoloGoal=false};
                RemoveGuildApplications(book,target);
            }else book.Applications!.Remove(key);
            if(!SaveGuildBook(book))return No("保存失败，本次未处理申请，请稍后重试。");
            return new(true,approve?"已批准加入公会。":"已拒绝该申请。",directory with {Members=directory.Members+(approve?1:0)},approve,row);
        }
    }
    internal GuildApplicationReply JoinGuildInvitation(CharRow inviter,CharRow target,int guild,DateTimeOffset now)
    {
        lock(_gate) {
            GuildApplicationReply No(string reason)=>new(false,reason);
            if(!GuildActorCurrent(inviter)||!GuildActorCurrent(target)||inviter.Id==target.Id||inviter.AccountId==target.AccountId||
                _file.Guilds is not {} current||!current.Groups.TryGetValue(guild,out var group)||group.Leader!=inviter.Id||
                current.People.GetValueOrDefault(inviter.Id)?.Guild!=guild)return No("邀请人会籍或权限已变化。");
            var member=GuildCN.Roll(current.People.GetValueOrDefault(target.Id)??new(),now);
            if(member.Guild!=0||member.Left>=GuildCN.Period(now).Day)return No("该角色当前不能加入公会。");
            if(GuildDirectory(current,guild,now) is not {} directory||directory.Members>=GuildCN.MemberLimit)return No("公会人数已满。");
            var book=current.Copy();book.People[target.Id]=member with {Guild=guild,Memo="",SoloGoal=false};
            RemoveGuildApplications(book,target.Id);
            return SaveGuildBook(book)?new(true,"已加入公会。",directory with {Members=directory.Members+1},true,target):No("保存失败，本次未加入公会。");
        }
    }
}
