#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
namespace FreshRoot;

// All times are CN service days. Keep the personal ledger on the character
// through a leave or a change of guild, so a daily/weekly receipt cannot reset.
internal sealed record GuildMember(int Guild=0, int Left=-1, int Login=-1, int Speech=-1,
    int Week=-1, int Points=0, int Month=0, int Monthly=0, int ClaimedMonth=0,
    int Due=0, long LastClear=0, bool SoloGoal=false, string Memo="",
    Dictionary<int,int>? Bought=null, int ScrollDay=-1, int[]? Scrolls=null,
    long ElixirUntil=0, long ElixirNext=0, int HallDay=-1, Dictionary<int,GuildExpiry>? Timed=null,long Total=0);
internal sealed record GuildExpiry(int Week,int Count);
internal sealed record GuildGroup(int Id, string Name, int Leader, int Created, string Notice="",
    int Xp=0, int Funds=0, int Crystals=0, int Tier=1, long Promotion=0, int Wins=0,
    string Introduction="",byte JoinMode=0,uint Tags=0);
internal sealed record GuildApplication(int Guild,int Character,string Account,string Message,byte Group,long Created);
internal sealed record GuildDirectoryEntry(GuildGroup Group,CharRow Leader,int Members);
internal sealed record GuildApplicationReply(bool Ok,string Message,GuildDirectoryEntry? Guild=null,bool Joined=false,CharRow? Target=null);
internal sealed record GuildBook(int Serial,Dictionary<int,GuildGroup> Groups,Dictionary<int,GuildMember> People,
    Dictionary<string,GuildApplication>? Applications=null)
{
    internal static GuildBook Empty()=>new(0,[],[]);
    internal GuildBook Copy()=>new(Serial,new(Groups),new(People),Applications==null?[]:new(Applications));
}
internal sealed record GuildView(int Character,GuildGroup Group, GuildMember Self, CharRow Leader,
    (CharRow Row,GuildMember Member)[] Members, int Coins);
internal enum GuildAction
{
    Check,Create,Join,Leave,Disband,Delegate,Expel,Announce,Memo,Login,Speech,
    Clear,Goal,Claim,Donate,Promote,Visit,Buy,Use,Status
}
internal sealed record GuildReply(bool Ok,string Message,CharRow Row,int Slot=-1,long Count=0,int Reward=0,int Amount=0);
internal sealed record GuildOffer(int Item,int Currency,int Cost,int Limit=0,int Output=0,int Amount=0);
internal static partial class GuildCN
{
    internal const int MemberLimit=300,ApplicationLimit=32;
    internal const int Cost=300000,Coin=490011648,Potion=10153528,Shop=241,Merchant=400001061;
    internal const int MonthlyGoal=1100;
    internal static readonly int Minimum=100;
    internal static readonly int Fame=7743;
    internal static readonly int SoloBonus=0;
    internal static bool Solo=>SoloBonus>0;
    static partial void SoloRules(ref int level,ref int fame,ref int bonus);
    static GuildCN() => SoloRules(ref Minimum,ref Fame,ref SoloBonus);
    static partial void ExtraSoloClear(GameSession run,int level,ref bool valid);
    internal static bool QualifiesForSolo(GameSession run,int level,bool recommended)
    {
        if(!Solo || run.PartyId!=0 || run.SpecialRunKind!=0)return false;
        bool valid=recommended;
        ExtraSoloClear(run,level,ref valid);
        return valid;
    }
    internal static bool Eligible(CharRow row)=>row.Level>=Minimum&&(Fame==0||AradRoster.GrowthFame(row)>=Fame);
    internal static bool ValidName(string text)=>text.Length is >=2 and <=16 && text.All(char.IsLetterOrDigit) &&
        Encoding.GetEncoding(54936).GetByteCount(text)<=16;
    internal static bool Line(string value,int limit)=>!string.IsNullOrWhiteSpace(value)&&
        !value.Any(char.IsControl)&&Encoding.GetEncoding(54936).GetByteCount(value)<=limit;
    // etc/guildreform.etc [guild level exp], 10 levels per class.
    internal static readonly int[] Goals=[
        150000,305250,465934,632241,804370,982523,1166911,1357753,1555274,1759709,
        2394478,3051465,3731446,4435226,5163638,5917545,6697839,7505443,8341313,9206439,
        11892654,14672886,17550427,20528681,23611175,26801556,30103600,33521215,37058447,40719483,
        49139864,57854958,66875081,76210908,85873489,95874260,106225059,116938135,128026169,139502284,
        159298583,179787752,200994042,222942552,245659260,269171053,293505758,318692178,344760123,371740446];
    internal static int Level(GuildGroup group)=>Math.Min(group.Tier*10,1+Goals.Count(t=>group.Xp>=t));
    internal static readonly int[] FundsCap=[0,2000000,3000000,5000000,7000000,10000000];
    internal static readonly int[] CoinCap=[0,10000,12000,15000,20000,25000];
    internal static readonly int[] UpgradeCost=[0,100000,200000,300000,500000];
    internal static readonly int[] CrystalCost=[0,1,15,30,50];
    internal static readonly int[] UpgradeMinutes=[0,5,7,10,15];
    internal static readonly string[] Tiers=["","初级","中级","高级","守护之翼","征服之翼"];
    internal static int Coins(CharRow row)=>(int)Math.Clamp(CharStore.GetInventory(row).Where(i=>i.ItemId==Coin).Sum(i=>i.Count),0,int.MaxValue);
    internal static int Weekly(int points)=>points switch {
        <=0=>0,<=1000=>300,<=3000=>500,<=5000=>700,<=8000=>1000,<=10000=>1500,<=15000=>2000,_=>2500};
    internal static (int Day,int Week,int Month) Period(DateTimeOffset now)
    {
        var cn=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        int day=DateOnly.FromDateTime(cn.Date).DayNumber;
        return (day,(day-new DateOnly(1970,1,1).DayNumber)/7,cn.Year*100+cn.Month);
    }
    internal static GuildMember Roll(GuildMember member,DateTimeOffset now)
    {
        // Older records retained weekly/monthly totals only. Keep their known
        // contribution floor, then preserve the lifetime counter through resets.
        member=member with {Total=Math.Max(member.Total,Math.Max(member.Points,member.Monthly))};
        var (day,week,month)=Period(now);
        if(week>member.Week)
            member=member with {Week=week,Due=checked(member.Due+Weekly(member.Points)),Points=0,Bought=null};
        if(month>member.Month)member=member with {Month=month,Monthly=0};
        if(day>member.ScrollDay)member=member with {ScrollDay=day,Scrolls=null};
        return member;
    }
    internal static GuildGroup Roll(GuildGroup group,long unix)=>group.Promotion>0&&unix>=group.Promotion&&group.Tier<5
        ?group with {Tier=group.Tier+1,Promotion=0}:group;
    internal static GuildMember Earn(GuildMember m,int amount)=>m with {Points=checked(m.Points+amount),Monthly=checked(m.Monthly+amount),Total=checked(m.Total+amount)};
    // NPC 400001061, ItemShop/Agitwar_Reward.shp and the item [need material] rows.
    internal static GuildOffer? Offer(int id)=>id switch {
        490011953=>new(id,Coin,500,3),
        490015906=>new(id,Coin,400,4,10312874,25),
        490015907=>new(id,Coin,200,4,3326,100),
        490001533=>new(id,Coin,60),490001534=>new(id,Coin,90),
        490016163=>new(id,Coin,20,50),490016162=>new(id,Coin,10,50),
        >=10161078 and <=10161083=>new(id,Coin,30,-1),
        >=100380051 and <=100380063=>new(id,Coin,1000),
        490015908=>new(id,Coin,800),
        >=90002 and <=90122 when id%10==2=>new(id,Coin,200),
        490011722=>new(id,10154439,100,0,Coin,50),
        490011723=>new(id,10154439,10,0,Coin,5),
        490011724=>new(id,10160848,10,0,Coin,10),
        490011725=>new(id,10160847,10,0,Coin,5),
        490011833=>new(id,490003262,100,0,Coin,500),
        490011726=>new(id,490003262,10,0,Coin,50),
        _=>null
    };
    internal static bool Box(long item)=>item is 490011953 or 490015906 or 490015907 or 490015908 or >=490011722 and <=490011726 or 490011833;
    internal static bool Timed(long item)=>item is 490015906 or 490015907 or 490015908 or 490016162 or 490016163;
    internal static string Status(GuildView v)
    {
        var m=v.Self;var g=v.Group;
        return $"{g.Name} · {Tiers[g.Tier]} {Level(g)} 级，{v.Members.Length} 人，会长 {v.Leader.Name}。经验 {g.Xp}，资金 {g.Funds}，晶体 {g.Crystals}。本周 {m.Points}，本月 {m.Monthly}/{MonthlyGoal}，待领硬币 {m.Due}，持有 {v.Coins}。";
    }
}


