#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed record ElfSong
    {
        public long Revision { get; init; }
        public int Day { get; init; } = -1;
        public int Entries { get; init; }
        public int BonusEntries { get; init; }
        public int Research { get; init; }
        public Guid Play { get; init; }
        public int Character { get; init; }
        public int Cleared { get; init; }
        public int Best { get; init; }
        internal ElfSong At(int day) => Day<day ? this with { Day=day,Entries=0,BonusEntries=0,
            Play=Guid.Empty,Character=0,Cleared=0 } : this;
    }

    internal sealed record Ring(int Character,int Set,int[] Gems,int Remaining,long Until,long Revision)
    {
        internal FestivalRules.Effect Effect => FestivalRules.Effects.Single(x=>x.Id==Set);
        internal bool Active(long now) => Effect.Kind=="expire_time" ? now<Until : Remaining>0;
        // The original workshop rule 2 applies to the whole account.
        // Character records the maker only. All four effects expire together.
        internal Ring Advance(uint dungeon,int raid)
        {
            if (Remaining<=0) return this;
            bool spent=Effect.Kind switch
            {
                "dungeon_end"=>Effect.Dungeons.Contains(dungeon),
                "raid_clear"=>raid>0 && Effect.Raids.Contains(raid),
                _=>false
            };
            return spent ? this with {Remaining=Remaining-1,Revision=checked(Revision+1)} : this;
        }
    }

    private sealed partial record Festival
    {
        public ElfSong Song { get; init; } = new();
        public Ring? ActiveRing { get; init; }
        public ulong FoundSets { get; init; }
    }

    private static ElfSong? CountDefenseEntry03(ElfSong song,long revision,int day,int character,Guid play)
    {
        if (song.Revision!=revision || song.Day!=day || song.Play!=Guid.Empty ||
            song.Entries>=(long)FestivalRules.SongDaily+song.BonusEntries) return null;
        return song with {Play=play,Character=character,Entries=song.Entries+1,
            Cleared=0,Revision=checked(song.Revision+1)};
    }

    // 仅用于已确认的精灵战歌开局请求。重新载入同一局不消耗次数，不能把查询当作开始。
    private Task<bool> StartElfSongAsync(Stream stream,GameSession s,long revision,
        Func<Festival,Festival,Purchase?>? prepare=null) =>
        FestivalOperationAsync(stream,s,4180,(row,old,day)=>
        {
            if (!WorldTreeStory.Near(s,WorldTreeStory.Elder) ||
                CountDefenseEntry03(old.Song.At(day),revision,day,row.Id,Guid.NewGuid()) is not {} song)
                return null;
            var facts=old.Tree;
            if (VisibleTogether(4182) && facts.Day<=day)
            {
                facts=facts.At(day);
                facts=facts with {SongDays=facts.SongDays+(facts.SongToday==0 ? 1 : 0),
                    SongToday=facts.SongToday+1};
            }
            var updated=old with {Song=song,Tree=facts};
            return prepare==null ? new(updated,null,[]) : prepare(old,updated);
        },needElfTown:true);

    // 由关卡处理器在校验战果后调用，绝不从客户端直接接收击败数量、奖品 ID 或得分。
    private Task<bool> RecordElfRoundAsync(Stream stream,GameSession s,Guid play,int round,
        bool cleared,bool defeatedBoss,Func<Festival,Festival,Purchase?>? settle=null) =>
        FestivalOperationAsync(stream,s,4180,(row,old,day)=>
        {
            var song=old.Song;
            if (play==Guid.Empty || song.Play!=play || song.Character!=row.Id || song.Day!=day ||
                round!=song.Cleared+1 || round>FestivalRules.SongStages || round<1 ||
                FestivalRules.SongStageValues[round-1][0]!=round) return null;
            bool last=cleared && round==FestivalRules.SongStages;
            int progress=cleared ? round : song.Cleared;
            song=song with {Play=!cleared || last ? Guid.Empty : play,Cleared=progress,
                Best=Math.Max(song.Best,progress),Revision=checked(song.Revision+1)};
            var facts=old.Tree;
            if (VisibleTogether(4182) && facts.Day<=day)
            {
                facts=facts.At(day);
                facts=facts with {Bosses=facts.Bosses+(cleared && defeatedBoss ? 1 : 0),
                    Round30Week=facts.Round30Week+(last ? 1 : 0),Round30All=facts.Round30All+(last ? 1 : 0)};
            }
            var updated=old with {Song=song,Tree=facts};
            return settle==null ? new(updated,null,[]) : settle(old,updated);
        },needElfTown:true);

    // 同为 event action 4180 1。数量和用途取自实际格子，不根据客户端文字区分。
    private Task<bool> ApplyElfSupplyAsync(Stream stream,GameSession s,ushort slot,long expected) =>
        FestivalOperationAsync(stream,s,4180,(row,old,day)=>
        {
            if (row.Level<1 || expected is not (ElfRewards.ResearchItem or 490026072)) return null;
            // 若排队期间正好过了早 6 点，不用道具盖掉尚待寄信的上一局。
            if (old.Song.Play!=Guid.Empty && old.Song.Day<day) return null;
            var song=old.Song.At(day);
            if (song.Day!=day || song.Revision==long.MaxValue ||
                (expected==ElfRewards.ResearchItem ? song.Research : song.BonusEntries)==int.MaxValue) return null;
            var cost=_store.FestivalExchange(row,[(expected,1,slot)]);
            if (cost==null) return null;
            song=song with {Research=checked(song.Research+(expected==490025699 ? 1 : 0)),
                BonusEntries=checked(song.BonusEntries+(expected==490026072 ? 1 : 0)),
                Revision=checked(song.Revision+1)};
            return new(old with {Song=song},cost,[]);
        });

    partial void RefreshSong03(Stream stream,GameSession s,ref Task result);

    private async Task<bool> UseElfSupplyAsync(Stream stream,GameSession s,byte[] body,bool action)
    {
        if (s.Selected==null || (action ? body.Length!=19 : body.Length<15)) return false;
        ushort slot=BitConverter.ToUInt16(body,0);
        long id=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==slot).ItemId;
        if (id is not (490025699 or 490026072)) return false;
        uint value=BitConverter.ToUInt32(body,7);
        bool valid=body[2]==0 && (action ?
            id==490026072 && BitConverter.ToUInt32(body,3)==0 &&
            BitConverter.ToUInt32(body,11)==0 && BitConverter.ToUInt32(body,15)==0 :
            id==ElfRewards.ResearchItem && (value==0 || value==id));
        if (!valid || await SongState03Async(s)==null || !await ApplyElfSupplyAsync(stream,s,slot,id))
        {
            if (action) await SendTicket507FailAsync(stream,s,slot,value);
            else await SendAsync(stream,s,1,44,Packets.Fail(20),"elf-item-denied44");
        }
        else if (action)
        {
            var ack=new byte[8];
            ack[0]=1;
            BitConverter.GetBytes(slot).CopyTo(ack,1);
            BitConverter.GetBytes(value).CopyTo(ack,4);
            await SendAsync(stream,s,1,507,ack,"elf-ticket507");
        }
        else await SendGrowthUseAckAsync(stream,s,slot,id,body);
        Task refresh=Task.CompletedTask;
        RefreshSong03(stream,s,ref refresh);
        await refresh;
        return true;
    }

    // 本版组合 11 到 45 对应图鉴第 0 到 34 位，最后三个组合也要保留。
    private const ulong JewelAlbumMask=(1UL<<35)-1;
    private static ulong JewelAlbum(ulong sets) => sets & JewelAlbumMask;

    // 保留原始 7 个单宝石效果与 35 个组合效果。只有原生 Buff 下发能表示该组合时才允许扣料。
    private Task<bool> SocketElfGemsAsync(Stream stream,GameSession s,int[] gemIds,long revision,
        Func<FestivalRules.Effect[],bool> supportsEffects) =>
        FestivalOperationAsync(stream,s,4181,(row,old,day)=>
        {
            if (!WorldTreeStory.Near(s,WorldTreeStory.Jeweler) || gemIds.Length!=3 ||
                gemIds.Distinct().Count()!=3 || (old.ActiveRing?.Revision??0)!=revision ||
                old.ActiveRing?.Active(DateTimeOffset.UtcNow.ToUnixTimeSeconds())==true) return null;
            var gems=gemIds.Select(id=>FestivalRules.Gems.SingleOrDefault(g=>g.Id==id)).ToArray();
            if (gems.Any(g=>g==null)) return null;
            var key=string.Concat(gems.Select(g=>g!.Name).OrderBy(n=>n,StringComparer.Ordinal));
            int pos=Array.FindIndex(FestivalRules.Sets,v=>v.Key==key);
            if (pos is <0 or >=35 || FestivalRules.Sets[pos].Id!=11+pos) return null;
            var set=FestivalRules.Sets[pos];
            int[] ids=gems.Select(g=>g!.Id).ToArray();
            var effects=ids.Append(set.Id).Select(id=>FestivalRules.Effects.Single(v=>v.Id==id)).ToArray();
            if (!supportsEffects(effects)) return null;
            var cost=_store.FestivalExchange(row,gems.Select(g=>(g!.Item,1,(int?)null)).ToArray());
            if (cost==null) return null;
            var effect=effects[^1];
            long until=effect.Kind=="expire_time" ? DateTimeOffset.UtcNow.ToUnixTimeSeconds()+effect.Limit : 0;
            var ring=new Ring(row.Id,set.Id,ids,until==0 ? effect.Limit : 0,until,checked(revision+1));
            ulong bit=1UL<<pos;
            var tree=old.Tree;
            if (VisibleTogether(4182) && tree.Day<=day)
            {
                tree=tree.At(day);
                tree=tree with {CraftToday=tree.CraftToday+1,CraftWeek=tree.CraftWeek+1,
                    CraftAll=tree.CraftAll+1,Sets=tree.Sets|bit};
            }
            return new(old with {ActiveRing=ring,FoundSets=old.FoundSets|bit,Tree=tree},cost,[]);
        },needElfTown:true);
}
