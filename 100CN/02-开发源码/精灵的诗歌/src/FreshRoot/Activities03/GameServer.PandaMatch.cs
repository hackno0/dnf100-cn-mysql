#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public PandaProgress03 Panda03 { get; init; } = new();
    }

    // 只允许开始时的连接和角色完成这一局。下线不恢复机会。
    private sealed class PandaOwner03 { public readonly Guid Token=Guid.NewGuid(); }
    private readonly ConditionalWeakTable<GameSession,PandaOwner03> _pandaOwners03=new();

    private sealed record PandaProgress03
    {
        public int Day { get; init; }
        public int Proper { get; init; }
        public int Character { get; init; }
        public long Entry { get; init; }
        public bool Spent { get; init; }
        public bool Reset { get; init; }
        public PandaRound03? Round { get; init; }
        public int Score { get; init; }

        public PandaProgress03 At(int day) => day>Day ?
            new() {Day=day, Character=Character, Entry=Entry} : this;

        public PandaProgress03 Clear(int character,long entry) =>
            Proper>=5 || Character==character && Entry>=entry ? this :
                this with {Proper=Proper+1,Character=character,Entry=entry};

        public byte[] View()
        {
            // N2166. 头部 14 字节，按三行四列追加 12 份对齐到 12 字节的卡片。
            using var data=new MemoryStream(158);
            using var writer=new BinaryWriter(data);
            writer.Write(Score);
            writer.Write(Round!=null);
            writer.Write(Spent?1:0);
            writer.Write(Proper);
            writer.Write(Reset);
            for (int i=0;i<12;i++)
            {
                writer.Write(Round?.Faces[i]??0);
                writer.Write(Round?.Abilities[i]??0);
                writer.Write(Round!=null && (Round.Matched & (1<<i))!=0 ? 1 : 0);
            }
            return data.ToArray();
        }
    }

    private sealed record PandaRound03(int Owner,Guid Token,long Began,int[] Faces,int[] Abilities,int Matched,int Bonus)
    {
        // 保留六对全中的原窗终局画面，寄信与最后一对一起保存。旧存档没有该字段时仍走正常结算。
        public bool CompletedPaid { get; init; }
        public const int Duration=30_000, ExtraTime=5_000;
        // 原窗开场的 12 次翻牌及收尾，倒计时在动画后开始。
        private const int Reveal=12*440+360;
        public static PandaRound03 Deal(int owner,Guid token,long now)
        {
            int[] pool=[1,2,3,4,5,6,7,8,9,10,11,12,13,14];
            Random.Shared.Shuffle(pool);
            int[] faces=[pool[0],pool[0],pool[1],pool[1],pool[2],pool[2],
                pool[3],pool[3],pool[4],pool[4],pool[5],pool[5]];
            Random.Shared.Shuffle(faces);
            // 原版在第二张匹配时查该对的能力。五种效果由原客户端表现。
            // 保留独立发牌点，原服特殊牌权重未公布，暂每局随机一对带能力。
            int special=pool[Random.Shared.Next(6)], effect=Random.Shared.Next(1,6);
            var abilities=Array.ConvertAll(faces,id=>id==special ? effect : 0);
            return new(owner,token,now,faces,abilities,0,0);
        }

        public bool Owns(CharRow row,Guid token) => Owner==row.Id && Token==token;
        public bool InTime(long now) => now>=Began && now-Began<=Reveal+Duration+Bonus;
        public int Pairs => BitOperations.PopCount((uint)Matched)/2;

        public PandaRound03? Match(byte[] body,long now)
        {
            // C681 的顺序是图案、位置、图案、位置。连锁翻中的对子也逐对上报。
            int a=BitConverter.ToInt32(body,12), b=BitConverter.ToInt32(body,20);
            if (a is <0 or >=12 || b is <0 or >=12 || a==b || Faces.Length!=12 || Abilities.Length!=12 ||
                !InTime(now) ||
                Faces[a]!=Faces[b] || Faces[a]!=BitConverter.ToInt32(body,8) ||
                Faces[b]!=BitConverter.ToInt32(body,16)) return null;
            int pair=(1<<a)|(1<<b);
            if ((Matched & pair)!=0) return null;
            int mask=Matched|pair;
            return this with {Matched=mask, Bonus=Bonus+(Abilities[b]==3 && mask!=4095?ExtraTime:0)};
        }
    }

    partial void RouteActivity03(Stream stream,GameSession s,uint eventId,byte[] body,ref Task<bool> result)
    {
        if (eventId==4182) result=HandleWorldTree03Async(stream,s,body);
        else if (eventId==601) result=HandlePixel03Async(stream,s,681,body);
        else if (eventId==2557) result=HandleSky03Async(stream,s,681,body);
        else if (eventId==WorkshopId03) result=HandleJewel03Async(stream,s,body);
        else if (eventId==2370) result=HandleFlower03Async(stream,s,681,body);
        else if (eventId==2208) result=HandleWeek03Async(stream,s,681,body);
        else if (eventId==PandaEvent03) result=TryHandleActivity03Async(stream,s,eventId,body);
    }

    private async Task<bool> TryHandleActivity03Async(Stream stream,GameSession s,uint eventId,byte[] body)
    {
        if (eventId!=PandaEvent03) return false;
        int action=body.Length>=8 ? BitConverter.ToInt32(body,4) : 0;
        bool valid=action is >=1 and <=5 && body.Length==(action==2?28:12) &&
            BitConverter.ToInt32(body,body.Length-4)==action;
        PandaProgress03? updated=null;
        bool ok=valid && await FestivalOperationAsync(stream,s,PandaEvent03,(row,old,day)=>
        {
            var instant=DateTimeOffset.UtcNow;
            if (row.Level<1 || day<old.Panda03.Day || !TryMayPeriod(PandaEvent03,instant,out _,out _))
                return null;
            long now=instant.ToUnixTimeMilliseconds();
            var token=_pandaOwners03.GetValue(s,_=>new PandaOwner03()).Token;
            // 早六点只重置下一局。原角色可完成跨日的一局，配对仍受开局时刻和加时限制。
            bool continuing=old.Panda03.Day<day && old.Panda03.Round is {} last &&
                last.Owns(row,token) && (action is 2 or 3 or 5 || last.InTime(now));
            var p=continuing ? old.Panda03 : old.Panda03.At(day);
            var round=p.Round;
            var letters=new List<Letter>();
            switch (action)
            {
                case 1 when !p.Spent && round==null:
                    updated=p with {Spent=true,Score=0,Round=PandaRound03.Deal(row.Id,token,now)};
                    break;
                case 2 when round!=null && round.Owns(row,token):
                    var next=round.Match(body,now);
                    if (next==null || round.CompletedPaid) return null;
                    if (next.Pairs==6)
                    {
                        // 六对已全部匹配，没有未翻的牌。此刻断线也不能吞掉奖励。
                        AddPandaPrizes03(letters,next.Pairs);
                        next=next with {CompletedPaid=true};
                    }
                    updated=p with {Round=next,Score=next.Pairs};
                    break;
                case 3 when round!=null && round.Owns(row,token):
                    // 原窗在六对全中或计时结束后主动结束，提前关闭走动作 5。
                    int pairs=round.Pairs;
                    if (pairs<6 && now-round.Began<PandaRound03.Duration+round.Bonus) return null;
                    if (pairs is <0 or >6) return null;
                    if (!round.CompletedPaid) AddPandaPrizes03(letters,pairs);
                    updated=p with {Round=null,Score=pairs};
                    break;
                case 4 when p.Spent && !p.Reset && p.Proper>=5 && round==null:
                    updated=p with {Spent=false,Reset=true,Score=0};
                    break;
                case 5 when round!=null && round.Owns(row,token):
                    updated=p with {Round=null,Score=round.CompletedPaid ? round.Pairs : 0};
                    break;
                default:
                    return null;
            }
            if (updated.Day<day && updated.Round==null)
                updated=updated.At(day) with {Score=updated.Score};
            return new(old with {Panda03=updated},null,letters.ToArray());
        });

        // 原窗口先读最新卡面、成功数和次数，再执行 C681 的动作回调。
        if (ok && updated!=null)
            await SendAsync(stream,s,0,2166,updated.View(),"panda-state2166");
        else if (valid)
            await SyncMayProgress03Async(stream,s,DateTimeOffset.UtcNow,0,null,PandaEvent03);
        byte[] reply=new byte[ok?45:47];
        reply[0]=(byte)(ok?1:0);
        if (!ok) BitConverter.GetBytes((ushort)19).CopyTo(reply,1);
        int offset=ok?1:3;
        BitConverter.GetBytes(eventId).CopyTo(reply,offset);
        if (valid) Buffer.BlockCopy(body,4,reply,offset+4,body.Length-8);
        await SendAsync(stream,s,1,681,reply,ok?"panda-action681":"panda-rejected681");
        if (!ok && valid && CurrentPlayer(s) && s.Phase=="Town" && VisibleTogether(PandaEvent03))
            await ActivityFeedbackAsync(stream,s,action switch
            {
                1=>"萌萌熊猫对对胖 · 请先完成当前牌局或查看今日剩余次数。",
                4=>"萌萌熊猫对对胖 · 用完当天机会、通关5次推荐地下城后可重置一次。",
                _=>"萌萌熊猫对对胖 · 牌局未更新，请查看剩余时间与已配对的牌。"
            });
        return true;
    }

    private static void AddPandaPrizes03(List<Letter> letters,int pairs)
    {
        if (pairs>0) letters.Add(PandaLetter03(PandaCoin03,Math.Min(3,pairs)));
        if (pairs>3) letters.Add(PandaLetter03(BambooCoin03,pairs-3));
    }

    private static Letter PandaLetter03(long item,int quantity) =>
        new("胖萌熊猫侠","萌萌熊猫对对胖","[萌萌熊猫对对胖]活动奖励已送达， 请注意查收。",item,quantity);
}
