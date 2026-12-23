#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 2018 消暑果汁机开放期间按账号累计四档材料。沿用原有邮件和进度，不另开计时窗口。
// 另一套 event 322 使用不同的水果及配方，不向它写入旧道具。
internal static class OnlineWelfare03
{
    internal const ushort Id=2347;
    internal const int Seconds=1800;
    internal const long Step=Seconds*1000L;
    internal static readonly string[] Names=["突变草莓礼盒","金苹果礼盒","甜瓜礼盒","卡妮娜的水果包裹"];
    internal static readonly int[] Boxes=[490008930,490008931,490008932,490008933];
    internal static readonly TimeSpan China=TimeSpan.FromHours(8);

    // The launcher installs the 2018 machine only without an independent 322.
    // Keep existing fruit/box usability governed by Period, not by the machine.
    internal static bool MachineAvailable(ActivityControl.Snapshot settings,DateTimeOffset now) =>
        !settings.Events.Any(e=>e.Id==322 && e.Enabled) && Period(settings,now,out _,out _);

    internal static bool Period(ActivityControl.Snapshot settings,DateTimeOffset now,
        out DateTimeOffset start,out DateTimeOffset end)
    {
        start=end=default;
        if (!settings.MasterEnabled || settings.Events.FirstOrDefault(e=>e.Id==Id) is not
            {Enabled:true} || !Boxes.All(id=>GiftCatalog.Contains(id))) return false;
        start=DateTimeOffset.UnixEpoch;
        end=DateTimeOffset.MaxValue;
        return true;
    }


}

public sealed partial class GameServer
{
    private sealed partial record Festival
    {
        public WelfareBook03 FruitTime03 { get; init; }=new();
    }

    // Retain old recipient IDs so already delivered mail still resolves correctly.
    private static int[] RememberOnlineDelivery(int[]? previous,int slot,int character,int slots=4)
    {
        int[] result=previous?.Length==slots ? [..previous] : new int[slots];
        result[slot]=character;
        return result;
    }

    private static string OnlineMailbox(GameSession s,int[]? recipients,int slot)
    {
        return OnlineMailbox(s,recipients!=null && (uint)slot<recipients.Length ? recipients[slot] : 0);
    }

    private static string OnlineMailbox(GameSession s,int recipient)
    {
        if (recipient>0 && s.Roster.FirstOrDefault(c=>c.Id==recipient && c.AccountId==s.Account) is {} owner)
            return $"「{owner.Name}」的邮箱";
        return "当时角色的邮箱";
    }

    private sealed record WelfareBook03(int Day=-1,long Elapsed=0,int Sent=0,int[]? Recipients=null)
    {
        internal WelfareBook03 At(int day) => day>Day ? new(day) : this;

        internal WelfareBook03 Credit(int day,long duration,AuctionState draft,CharRow row,
            out bool mailed)
        {
            mailed=false;
            if (day<Day || duration<=0) return this;
            var book=At(day);
            long cap=OnlineWelfare03.Boxes.Length*OnlineWelfare03.Step;
            if (book.Sent<0 || book.Sent>OnlineWelfare03.Boxes.Length || book.Elapsed<0 || book.Elapsed>cap) return this;
            long total=Math.Min(cap,book.Elapsed+duration);
            int due=(int)(total/OnlineWelfare03.Step);
            for (int n=book.Sent;n<due;n++)
            {
                int minutes=(n+1)*OnlineWelfare03.Seconds/60;
                var letter=QueueAuctionMail(draft,row.Id,row.AccountId,"卡妮娜",$"在线福利 · {minutes}分钟",
                    $"消暑果汁机 · 今天已累计在线 {minutes} 分钟，附件为{OnlineWelfare03.Names[n]} ×1。请收取后在消耗品栏打开。",0,0,
                    [(OnlineWelfare03.Boxes[n],1L)]);
                int box=OnlineWelfare03.Boxes[n];
                letter.FruitBox=box;
                StampOnlineReward(letter,OnlineWelfare03.Id);
                book=book with {Recipients=RememberOnlineDelivery(book.Recipients,n,row.Id)};
                mailed=true;
            }
            return book with {Day=day,Elapsed=total,Sent=Math.Max(book.Sent,due)};
        }
    }

    // Store the delivery alongside its progress change. A title or a read flag alone
    // is never a grant. Recheck the original recipient and the reward table on repair.
    private sealed record OnlineDelivery(ushort Event,ulong MailId,long Created,int Character,
        string Account,long Item,long Quantity);

    private static void StampOnlineReward(AuctionMail mail,ushort eventId)
    {
        var item=mail.Items.Single();
        mail.OnlineProof=new(eventId,mail.Id,mail.CreatedAt,mail.ToCharId,mail.ToAccount,item.ItemId,item.Count);
        item.RawItem=BuildFreshMailRow153(item.ItemId,item.Count);
    }

    private static bool IsOnlinePrize(AuctionMail m,ushort id,long item,long count)
    {
        if (id==OnlineWelfare03.Id)
        {
            int k=Array.IndexOf(OnlineWelfare03.Boxes,m.FruitBox);
            return k>=0 && item==m.FruitBox && count==1 && m.Sender=="卡妮娜" &&
                m.Title==$"在线福利 · {(k+1)*30}分钟";
        }
        if (id==GoldenDust.Event)
            return m.Sender=="探险迷妹" && m.Title=="黄金之沙 神秘之瞳" && count==1 &&
                GoldenDust.Steps.Any(s=>s.Reward==item);
        if (id!=HoneyTimeCN.Id || m.Sender!="累积在线得好礼") return false;
        for(int k=0;k<4;k++)
        {
            if (m.Title==$"在线 {(k+1)*30} 分钟" && item==HoneyTimeCN.Daily[k] && count==1) return true;
            var gift=HoneyTimeCN.Period[k];
            if (m.Title==$"累积在线 {(k+1)*5} 天" && item==gift.Item && count==gift.Count) return true;
        }
        return false;
    }

    private static int AlignOnlineLetters(AuctionState state,CharRow row,long now)
    {
        int repaired=0;
        foreach(var m in state.Mails)
        {
            if (m.Claimed || m.Gold!=0 || m.Cera!=0 || m.ToAccount!=row.AccountId ||
                !IsRecipient(m,row.Id,row.AccountId,now)) continue;
            long item,count;
            if (m.OnlineProof is {} proof)
            {
                if (proof.MailId!=m.Id || proof.Created!=m.CreatedAt || proof.Character!=row.Id ||
                    proof.Account!=row.AccountId || !IsOnlinePrize(m,proof.Event,proof.Item,proof.Quantity)) continue;
                item=proof.Item;count=proof.Quantity;
            }
            else
            {
                // The 328 timer already recorded the actual box on its original letter.
                if (m.FruitBox==0 || !IsOnlinePrize(m,OnlineWelfare03.Id,m.FruitBox,1)) continue;
                item=m.FruitBox;count=1;
            }
            if (m.Items is null or {Count:0})
            {
                m.Items=[new AuctionMailItem {ItemId=item, Count=count, RawItem=BuildFreshMailRow153(item,count)}];
                repaired++;
            }
            else if (m.Items is [{Claimed:false,GmGear:null} only] && only.ItemId==item && only.Count==count &&
                (only.RawItem is not {Length:153} raw || BitConverter.ToUInt32(raw,2)!=item ||
                 BitConverter.ToUInt32(raw,6)!=count))
            {
                only.RawItem=BuildFreshMailRow153(item,count);
                repaired++;
            }
        }
        return repaired;
    }

    private static string OnlineMailBody(AuctionMail m)
    {
        if (m.OnlineProof==null && m.FruitBox==0 && m.Sender!="累积在线得好礼" &&
            !(m.Sender=="探险迷妹" && m.Title=="黄金之沙 神秘之瞳") &&
            !(m.Sender=="卡妮娜" && m.Title.StartsWith("在线福利 · ",StringComparison.Ordinal)))
            return m.Body;
        if (m.Claimed || m.Items.Count>0 && m.Items.All(i=>i.Claimed)) return "【附件已领取】"+m.Body;
        return m.Items.Count==0 ? "【当前没有可领取的附件】"+m.Body : m.Body;
    }

    // 调用方持有账号账本锁。邮件、领取次数、去重时间戳在同一次提交中保存。
    private bool DeliverJuiceMaterials03(AuctionState draft,CharRow row,PlayTime prior,long from,
        DateTimeOffset now,long revision)
    {
        var settings=Activities.Read();
        if (settings.Revision!=revision ||
            !OnlineWelfare03.MachineAvailable(settings,now) ||
            !draft.Festivals.TryGetValue(row.AccountId,out var progress)) return false;
        long until=now.ToUnixTimeMilliseconds();
        long first=Math.Max(prior.Through,from);
        if (first>=until) return false;
        var book=progress.FruitTime03;
        bool mailed=false;
        // 正常样本约一分钟。跨六点时先结清旧日最后一段，再累计新日。
        while (first<until)
        {
            var local=DateTimeOffset.FromUnixTimeMilliseconds(first).ToOffset(OnlineWelfare03.China);
            var boundary=new DateTimeOffset(local.AddHours(-6).Date.AddDays(1).AddHours(6),local.Offset);
            long last=Math.Min(boundary.ToUnixTimeMilliseconds(),until);
            book=book.Credit(FestivalDay(local),last-first,draft,row,out bool sent);
            mailed|=sent;
            first=last;
        }
        draft.Festivals[row.AccountId]=progress with {FruitTime03=book};
        return mailed;
    }
}
