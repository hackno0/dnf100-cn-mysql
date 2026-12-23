#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // event/specevent.evt, 本版 SpecEventVer2/210930 界面使用的是 220526 的 4 个任务。
    // 推荐图中收集的 40 个碎片另走真实掉落和拾取，不占以下任务的奖励额度。
    private sealed record JarProgress03
    {
        public int Day { get; init; }
        public int Today { get; init; }
        public int ThisWeek { get; init; }
        public int FatigueWeek { get; init; }
        public int Fatigue { get; init; }
        public int Total { get; init; }
        public int Claimed { get; init; }
        public int[]? Recipients { get; init; }
        public long Entry { get; init; }
        public int Character { get; init; }

        public JarProgress03 At(int day)
        {
            if (day<=Day) return this;
            bool thursday=(Day-3)/7!=(day-3)/7;
            return this with
            {
                Day=day, Today=0, ThisWeek=thursday?0:ThisWeek, FatigueWeek=thursday?0:FatigueWeek,
                Claimed=Claimed & (thursday?12:14)
            };
        }

        public JarProgress03 Clear(int character,long entry,int earnedDay)
        {
            if (Character==character && Entry>=entry) return this;
            return this with
            {
                Character=character, Entry=entry, Today=Day==earnedDay ? Math.Min(3,Today+1) : Today,
                ThisWeek=(Day-3)/7==(earnedDay-3)/7 ? Math.Min(20,ThisWeek+1) : ThisWeek,
                Total=Math.Min(100,Total+1)
            };
        }

        public JarProgress03 Spend(int used)
        {
            int value=Math.Min(used,Math.Min(500-FatigueWeek,1000-Fatigue));
            return value<=0 ? this : this with {Fatigue=Fatigue+value,FatigueWeek=FatigueWeek+value};
        }

        public int Progress(int id) => id switch {1=>Today,2=>ThisWeek,3=>Fatigue,4=>Total,_=>0};
        public int Reward(int id)
        {
            if (id is <1 or >4 || (Claimed & (1<<(id-1)))!=0) return 0;
            return id switch
            {
                1 when Today>=3=>20, 2 when ThisWeek>=20=>50,
                3 when Fatigue>=1000=>200, 4 when Total>=100=>200, _=>0
            };
        }

        public byte[] View()
        {
            // N538: 行数，然后每项为编号、进度、待领取标记、本周限额计数。
            using var data=new MemoryStream(41);
            using var writer=new BinaryWriter(data);
            writer.Write((byte)4);
            for (byte id=1;id<=4;id++)
            {
                writer.Write(id);
                writer.Write(Progress(id));
                writer.Write((byte)(Reward(id)>0?1:0));
                writer.Write(id==3?FatigueWeek:0);
            }
            return data.ToArray();
        }
    }

    private sealed partial record Festival
    {
        public JarProgress03 Jar03 { get; init; } = new();
    }

    partial void ClaimActivity03(Stream stream,GameSession s,ushort op,byte[] body,ref Task<bool> result)
    {
        // 当期窗的 recvBtn 只发送 C614 和一个任务号。旧窗 C613 发送选项，不作为领取依据。
        if (op==614) result=ClaimJar03Async(stream,s,body);
    }

    private async Task<bool> ClaimJar03Async(Stream stream,GameSession s,byte[] body)
    {
        int id=body.Length==1 ? body[0] : 0;
        int quantity=0;
        string reason=s.Phase!="Town" ? "请在城镇领取。" : "请重新打开任务窗口后再领取。";
        JarProgress03? updated=null;
        bool ok=id is >=1 and <=4 && await FestivalOperationAsync(stream,s,JarEvent03,(row,old,day)=>
        {
            if (row.Level<1 || day<old.Jar03.Day ||
                !TryMayPeriod(JarEvent03,DateTimeOffset.UtcNow,out _,out _)) return null;
            var p=old.Jar03.At(day);
            quantity=p.Reward(id);
            if (quantity==0)
            {
                reason=(p.Claimed & (1<<(id-1)))!=0 ? $"这项奖励已寄至{OnlineMailbox(s,p.Recipients,id-1)}。" : id switch
                {
                    1=>$"今天通关推荐地下城 {p.Today}/3 次。",
                    2=>$"本周通关推荐地下城 {p.ThisWeek}/20 次。",
                    3=>$"累计消耗疲劳值 {p.Fatigue}/1000 点，本周已计 {p.FatigueWeek}/500 点。",
                    _=>$"累计通关推荐地下城 {p.Total}/100 次。"
                };
                return null;
            }
            reason="邮件未保存，领取次数已保留，请稍后重试。";
            updated=p with {Claimed=p.Claimed | (1<<(id-1)),
                Recipients=RememberOnlineDelivery(p.Recipients,id-1,row.Id)};
            return new(old with {Jar03=updated},null,
                [new("遗迹调查团员美罐","袖珍罐碎片不要扔",
                    "[袖珍罐碎片不要扔]活动奖励已送达。 请注意查收。",JarPiece03,quantity)]);
        });
        if (!ok || updated==null)
        {
            await SendAsync(stream,s,1,614,Packets.Fail(1),"jar-claim-rejected614");
            if (!Activities.Enabled(JarEvent03)) reason="活动当前未开启。";
            await ActivityFeedbackAsync(stream,s,"袖珍罐碎片不要扔 · "+reason);
            await SyncMayProgress03Async(stream,s,DateTimeOffset.UtcNow,0,null,JarEvent03);
            return true;
        }
        var ack=new byte[7];
        ack[0]=1;
        BitConverter.GetBytes(JarPiece03).CopyTo(ack,1);
        BitConverter.GetBytes((ushort)quantity).CopyTo(ack,5);
        await SendAsync(stream,s,1,614,ack,"jar-claim614");
        await SendAsync(stream,s,0,538,updated.View(),"jar-claimed538");
        return true;
    }
}
