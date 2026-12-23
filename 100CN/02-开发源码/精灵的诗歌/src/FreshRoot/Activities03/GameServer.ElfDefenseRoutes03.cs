#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    partial void RefreshSong03(Stream stream,GameSession s,ref Task result) =>
        result=PublishSong03Async(stream,s);

    // 每天每一关只寄一片。整局正常结束与隔日取回存档时，共用同一个已寄上限。
    private static Purchase CloseDefense03(Festival before,Festival next,int cleared)
    {
        int day=before.Song.Day;
        int paid=before.LeafDay03==day ? before.LeafThrough03 : 0;
        int high=Math.Max(paid,cleared);
        Letter[] letters=high<=paid ? [] :
            [new("伽拉德","精灵战歌","[精灵战歌]活动奖励已送达。\n该奖励每天只能领取1次。",
                 WorldTreeStory.Reward,high-paid)];
        return new(next with {Defense=null,LeafDay03=day,LeafThrough03=high},null,letters);
    }

    // N2149 can restore a roster and the best score. The next wave number
    // is local to the running window. Keep a live window authoritative.
    private bool LiveDefense03(ElfSong song) =>
        _online.TryGetValue(song.Character,out var owner) && CurrentPlayer(owner) &&
        owner.ElfDefensePlay==song.Play;

    // 持账号账本锁。换日或原窗口已经丢失时，只结算实际已保存的波次。
    private Festival? RollDefense03(AuctionState state,string account,Festival old,int day,
        out int recipient,out int recovered,out int leaves)
    {
        recipient=0;
        recovered=-1;
        leaves=0;
        var song=old.Song;
        if (song.Day>day || old.LeafDay03>day) return null;
        var next=old with {Song=song.At(day)};
        if (song.Play==Guid.Empty) return next;
        bool sameDay=song.Day==day;
        if (sameDay && LiveDefense03(song)) return next;
        if (song.Cleared<0 || song.Cleared>=FestivalRules.SongStages) return null;
        if (sameDay && song.Cleared==0)
        {
            // No wave was completed. The original owner may reopen this
            // paid entry, even if it was the last one of the day.
            if (old.Defense is not {} first || first.Play!=song.Play ||
                first.Cleared!=0 || song.Character<=0) return null;
            recovered=0;
            return next;
        }
        if (song.Revision==long.MaxValue) return null;
        var settings=Activities.Read();
        var entry=settings.Events.FirstOrDefault(e=>e.Id==4180);
        if (!settings.MasterEnabled || entry is not {Enabled:true}) return null;
        next=next with {Song=next.Song with {Revision=song.Revision+1,
            Play=Guid.Empty,Character=0,Cleared=0},Defense=null};
        var change=BeginAuctionChange(state);
        // 只有能与保存局、结算位置核对的实际已过关卡才寄信。
        if (song.Cleared>0)
        {
            if (song.Day<0 || song.Character<=0 || song.Cleared>=FestivalRules.SongStages ||
                old.Defense is not {} saved || saved.Play!=song.Play || saved.Cleared!=song.Cleared ||
                old.LeafDay03>song.Day || old.LeafThrough03<0 || old.LeafThrough03>FestivalRules.SongStages)
                return null;
            var closed=CloseDefense03(old,next,song.Cleared);
            next=closed.State;
            foreach (var letter in closed.Letters)
            {
                var mail=QueueAuctionMail(change.Added,song.Character,account,letter.Sender,
                    letter.Title,letter.Body,0,0,[(letter.Item,(long)letter.Count)]);
                if (!LimitActivityMail03(settings,4180,letter.Item,mail)) return null;
                recipient=song.Character;
                leaves+=letter.Count;
            }
        }
        change.Added.Festivals[account]=next;
        if (!VisibleTogether(4180) || Activities.Read().Revision!=settings.Revision ||
            !CommitAuctionChange(state,change)) return null;
        recovered=song.Cleared;
        return next;
    }

    private async Task<Festival?> SongState03Async(GameSession s)
    {
        if (s.Phase!="Town" || !CurrentPlayer(s) || s.Selected is not {} row ||
            row.AccountId!=s.Account || _store.PostgresUp || !VisibleTogether(4180)) return null;
        var state=await EnsureAuctionStateAsync();
        int recipient,recovered,leaves,character;
        Guid original;
        Festival? saved;
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected!=row || s.Phase!="Town" || !VisibleTogether(4180)) return null;
            var old=ReadFestival(state,row.AccountId);
            character=old.Song.Character;
            original=old.Song.Play;
            saved=RollDefense03(state,row.AccountId,old,FestivalDay(DateTimeOffset.UtcNow),
                out recipient,out recovered,out leaves);
        }
        finally { _auctionLock.Release(); }
        if (saved==null) return null;
        if (recipient>0) await AlarmMailboxAsync(recipient);
        if (recovered>=0 && s.Stream!=null && s.Selected==row && CurrentPlayer(s) &&
            original!=s.ElfDefenseNotice && (recovered>0 || original==saved.Song.Play))
        {
            s.ElfDefenseNotice=original;
            var message=recovered==0
                ? character==row.Id ? "上次第一波未结束，回到伽拉德处继续，不再扣次数。"
                    : "同一账号另有未完成的第一波，请用原角色回到伽拉德处继续。"
                : $"上次已过{recovered}波，未完成的波次不计入。" +
                    (leaves>0 ? $"世界树之叶 ×{leaves} 已寄至原角色邮箱。" : "已领过的叶子不重复发放。");
            await ActivityFeedbackAsync(s.Stream,s,"精灵战歌 · "+message);
        }
        return CurrentPlayer(s) && s.Selected==row && s.Phase=="Town" && VisibleTogether(4180) ? saved : null;
    }

    private async Task PublishSong03Async(Stream stream,GameSession s)
    {
        if (await SongState03Async(s) is not {} old) return;
        var song=old.Song;
        var run=song.Play!=Guid.Empty && song.Character==s.Selected?.Id &&
            old.Defense is {} saved && saved.Play==song.Play
            ? saved.Credit(song.Research) : Defense03.Begin(song);
        var view=run.Projection(song);
        if (song.Play!=Guid.Empty && song.Cleared==0 && song.Character==s.Selected?.Id &&
            song.Play!=s.ElfDefensePlay && view[4]==0) view[4]=1;
        await SendAsync(stream,s,0,2149,view,"elf-defense2149");
    }

    private static Purchase? BeginDefense03(Festival before,Festival next)
    {
        if (before.Song.Play!=Guid.Empty || before.Song.Research<0 || before.Song.Research>int.MaxValue-25 ||
            before.LeafDay03>next.Song.Day) return null;
        return new(next with {Defense=Defense03.Begin(next.Song),Song=next.Song with {Research=0}},null,[]);
    }

    // CN100 38.9.12.0: the lobby requests 2 and enters placement only
    // after a successful reply. The placement controls request 0 to start a wave.
    private const int PrepareDefenseAction03=2, StartDefenseWaveAction03=0;
    private enum DefensePreparation03 { Reject, First, Reopen, AlreadyBound }

    private static DefensePreparation03 ClassifyDefensePreparation03(ElfSong song,Defense03? defense,int character,Guid bound)
    {
        if (song.Play==Guid.Empty) return DefensePreparation03.First;
        if (song.Character!=character || defense?.Play!=song.Play || defense.Cleared!=song.Cleared)
            return DefensePreparation03.Reject;
        if (bound==song.Play) return DefensePreparation03.AlreadyBound;
        return song.Cleared==0 ? DefensePreparation03.Reopen : DefensePreparation03.Reject;
    }

    private static Defense03? BeginDefenseWave03(Defense03 defense,long now) =>
        defense.Started==0 ? defense with {Started=now} : null;

    private async Task<bool> HandleSong03Async(Stream stream,GameSession s,ushort op,byte[] body)
    {
        int size=op switch {1953=>30,1954=>15,1955=>261,_=>-1};
        bool ok=false;
        byte[] reply=Packets.Fail(1);
        int closedWithoutMail=-1;
        int action=op==1955 && body.Length==size ? BitConverter.ToInt32(body,13) : -1;
        if (size==body.Length && WorldTreeStory.Near(s,WorldTreeStory.Elder) &&
            await SongState03Async(s) is {} old && s.Selected is {} row)
        {
            var song=old.Song;
            if (op==1955 && action==PrepareDefenseAction03)
            {
                switch (ClassifyDefensePreparation03(song,old.Defense,row.Id,s.ElfDefensePlay))
                {
                    case DefensePreparation03.First:
                        ok=await StartElfSongAsync(stream,s,song.Revision,BeginDefense03);
                        break;
                    case DefensePreparation03.AlreadyBound:
                        // The native successful action-2 callback advances its placement UI.
                        // Do not send another success for the same bound run.
                        await SendAsync(stream,s,1,op,Packets.Fail(1),"elf-defense-no-change");
                        return true;
                    case DefensePreparation03.Reopen:
                        ok=await FestivalOperationAsync(stream,s,4180,(_,actual,day)=>
                        {
                            if (actual.Song!=song || song.Day!=day || song.Revision==long.MaxValue ||
                                actual.Defense is not {} first || first.Play!=song.Play ||
                                first.Cleared!=0 || LiveDefense03(song) ||
                                !WorldTreeStory.Near(s,WorldTreeStory.Elder))return null;
                            // Keep the paid entry, learned research, troops,
                            // buildings and costs. Discard only combat in flight.
                            var resume=Guid.NewGuid();
                            return new(actual with
                            {
                                Song=song with {Play=resume,Revision=song.Revision+1},
                                Defense=first with {Play=resume,Started=0}
                            },null,[]);
                        },needElfTown:true);
                        break;
                }
            }
            else if (song.Play!=Guid.Empty && song.Play==s.ElfDefensePlay &&
                song.Character==row.Id && old.Defense is {} played &&
                played.Play==song.Play && played.Cleared==song.Cleared &&
                song.Cleared is >=0 and <FestivalRules.SongStages)
            {
                int round=song.Cleared+1;
                var stage=ElfDefenseTable.Stages.Single(st=>st.Round==round);
                var defense=played.Credit(song.Research);
                bool StillCurrent(Festival actual) =>
                    actual.Song==song && actual.Defense==played && WorldTreeStory.Near(s,WorldTreeStory.Elder);
                if (op==1955 && action is 1 or 3 or 4)
                {
                    bool cleared=action!=3;
                    // 1 为中间胜利，4 为最终胜利，3 是失败或退出。由服务端逐轮累计。
                    int count=BitConverter.ToInt32(body,257);
                    int total=stage.Entries.Sum(w=>w.Count);
                    Defense03? won=null;
                    if (cleared && played.Started>0 && count==total &&
                        (action==4)==(round==FestivalRules.SongStages))
                        won=defense.Win(body,round);
                    if (!cleared || won!=null)
                    {
                        bool boss=cleared && stage.Entries.Any(w=>w.Tag is 18 or 19 or 20);
                        ok=await RecordElfRoundAsync(stream,s,song.Play,round,cleared,boss,(actual,next)=>
                        {
                            if (!StillCurrent(actual) || actual.LeafDay03>song.Day) return null;
                            if (next.Song.Play!=Guid.Empty)
                                return new(next with {Defense=won,Song=next.Song with {Research=0}},null,[]);
                            var end=CloseDefense03(actual,next,next.Song.Cleared);
                            if (end.Letters.Length==0) closedWithoutMail=next.Song.Cleared;
                            return end;
                        });
                    }
                }
                else if (played.Started==0)
                {
                    int node=op==1954 ? BitConverter.ToInt16(body,13) : -1;
                    Defense03? changed=op switch
                    {
                        1953=>defense.Place(BitConverter.ToInt32(body,13),BitConverter.ToInt32(body,17),body[21]),
                        1954=>defense.Study(node),
                        1955 when action==StartDefenseWaveAction03=>BeginDefenseWave03(defense,DateTimeOffset.UtcNow.UtcTicks),
                        _=>null
                    };
                    if (changed!=null)
                    {
                        ok=await FestivalOperationAsync(stream,s,4180,(_,actual,day)=>
                        {
                            if (!StillCurrent(actual) || song.Day!=day) return null;
                            return new(actual with {Defense=changed,Song=song with {Research=0,
                                Revision=checked(song.Revision+1)}},null,[]);
                        },needElfTown:true);
                        if (ok && op==1953)
                        {
                            reply=new byte[22];
                            reply[0]=1;
                            Buffer.BlockCopy(body,13,reply,1,17);
                        }
                        if (ok && op==1954)
                        {
                            int index=Array.FindIndex(FestivalRules.Research,n=>n[0]==node);
                            reply=new byte[8];
                            reply[0]=1;
                            Buffer.BlockCopy(changed.Projection(song),7+7*index,reply,1,7);
                        }
                    }
                }
            }
            if (ok && op==1955)
            {
                reply=new byte[9];
                reply[0]=1;
                BitConverter.GetBytes(action).CopyTo(reply,1);
            }
        }
        await PublishSong03Async(stream,s);
        await SendAsync(stream,s,1,op,reply,ok?"elf-defense-ok":"elf-defense-denied");
        if (!ok && CurrentPlayer(s) && s.Phase=="Town")
            await ActivityFeedbackAsync(stream,s,op switch
            {
                1953=>"精灵战歌 · 请检查可用资源、人口上限和研究条件，未重复扣除。",
                1954=>"精灵战歌 · 请检查前置研究、已选分支和所需资源。",
                _ when action==PrepareDefenseAction03=>"精灵战歌 · 请检查剩余次数，未结束的第一波需要原角色继续。",
                _=>"精灵战歌 · 本波状态已变化，未重复计算进度。请以刷新后的窗口为准。"
            });
        if (ok && closedWithoutMail>=0 && CurrentPlayer(s) && s.Phase=="Town")
            await ActivityFeedbackAsync(stream,s,closedWithoutMail==0
                ? "精灵战歌 · 本局未守住第一波，无通关奖励。"
                : $"精灵战歌 · 本局已通过{closedWithoutMail}波，今天这些关卡的叶子已经寄过了。");
        if (ok && op==1955 && action!=StartDefenseWaveAction03) await PublishWorldTree03Async(stream,s);
        return true;
    }
}
