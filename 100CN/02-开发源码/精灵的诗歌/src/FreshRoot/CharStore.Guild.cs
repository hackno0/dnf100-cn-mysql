#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal GuildView? GuildFor(CharRow? row,DateTimeOffset now)
    {
        lock(_gate)
        {
            if(row==null||_file.Guilds is not {} b||!b.People.TryGetValue(row.Id,out var m)||
                !b.Groups.TryGetValue(m.Guild,out var group))return null;
            var roster=_file.Characters.Where(r=>b.People.GetValueOrDefault(r.Id)?.Guild==group.Id).ToArray();
            var leader=roster.FirstOrDefault(c=>c.Id==group.Leader);
            var me=roster.FirstOrDefault(c=>c.Id==row.Id&&c.AccountId==row.AccountId);
            if(me==null||leader==null)return null;
            return new(row.Id,GuildCN.Roll(group,now.ToUnixTimeSeconds()),GuildCN.Roll(m,now),leader,
                roster.OrderByDescending(c=>c.Id==group.Leader).ThenBy(c=>c.Slot)
                    .Select(c=>(c,GuildCN.Roll(b.People[c.Id],now))).ToArray(),GuildCN.Coins(me));
        }
    }

    private static bool GuildDeletionBlocked(FileDb db,int id)=>db.Guilds?.People.GetValueOrDefault(id)?.Guild>0;
    private static void DropGuildLedger(FileDb db,int id)
    {
        if(db.Guilds is not {} book)return;
        db.Guilds=book.Copy();db.Guilds.People.Remove(id);
        foreach(var key in db.Guilds.Applications!.Where(p=>p.Value.Character==id).Select(p=>p.Key).ToArray())
            db.Guilds.Applications!.Remove(key);
    }
    private static CharRow? GuildTake(CharRow row,int item,int amount,int position=-1)
    {
        var parts=new List<(uint,int,long,long)>();
        foreach(var stack in GetInventory(row).Where(x=>x.ItemId==item&&x.Count>0&&
            (position<0||x.Slot==position)&&!LockedInBag(row,x.Slot)).OrderBy(x=>x.Slot))
        {
            int n=(int)Math.Min(amount,stack.Count);
            parts.Add((0,stack.Slot,item,n));
            amount-=n;if(amount==0)break;
        }
        if(amount!=0||PrepareBagRemoval(row,parts,out var bag) is not {} data)return null;
        return row with {StateJson=WithInventory(data.ToJsonString(),bag)};
    }
    private static CharRow? GuildGive(CharRow row,int item,int amount,out int slot,out long total)
    {
        slot=-1; total=0;
        if(MedalDaphne.Dedicated(item))
        {
            var plan=PlanMedal(row,item,amount);
            if(plan.State==null)return null;
            slot=plan.Slot;total=plan.NewCount;
            return row with {StateJson=plan.State};
        }
        var bag=GetInventory(row);
        if(!PlaceInBag(row,bag,item,amount,out var grant) || LockedInBag(row,grant.Slot)||
            WriteReceivedItems(row,row.StateJson,bag) is not {} state)return null;
        slot=grant.Slot;total=grant.Count;
        return row with {StateJson=state};
    }
    // Every accepted action stages character and guild in one MySQL transaction.
    // There is no balance in session memory to write back on logout.
    internal GuildReply GuildDo(CharRow expected,GuildAction op,DateTimeOffset now,
        string text="",int value=0,int quantity=1,int position=-1,GameSession? run=null,uint experience=0)
    {
        GuildReply No(string reason)=>new(false,reason,expected);
        lock(_gate)
        {
            if(PostgresUp)return No("单机存储未就绪。");
            int who=expected.Id;
            int index=_file.Characters.FindIndex(c=>c.Id==who&&c.AccountId==expected.AccountId);
            if(index<0||_file.Characters[index]!=expected)return No("角色资料已更新，请重新操作。");
            var current=_file.Guilds;
            if((op==GuildAction.Login||op==GuildAction.Clear||op==GuildAction.Visit)&&
                !(current?.People.GetValueOrDefault(who)?.Guild>0))return No("");
            var b=current?.Copy()??GuildBook.Empty();
            var (today,week,month)=GuildCN.Period(now);
            long unix=now.ToUnixTimeSeconds();
            var m=GuildCN.Roll(b.People.GetValueOrDefault(who)??new(),now);
            if(m.Week>week||m.Month>month||m.Login>today||m.Speech>today)return No("请检查本机日期。");
            var row=expected;
            int slot=-1,reward=0,received=0; long count=0;
            GuildReply Save(string message)
            {
                b.People[who]=m;
                var next=_file.StageRoster();
                next.Guilds=b; next.Characters[index]=row;
                try {SaveFile(next);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or MySqlConnector.MySqlException or InvalidOperationException)
                {return No("存档写入失败，未扣费或发放奖励，请稍后重试。");}
                return new(true,message,row,slot,count,reward,received);
            }
            // Only remove expired guild grants. Never touch unrelated equipment or locked stacks.
            if(op is GuildAction.Login or GuildAction.Buy or GuildAction.Claim)
            {
                bool Expire(int code,int number)
                {
                    int held=(int)Math.Min(number,GetInventory(row).Where(i=>i.ItemId==code).Sum(i=>i.Count));
                    if(held<1)return true;
                    if(GuildTake(row,code,held) is not {} clean)return false;
                    row=clean;
                    return true;
                }
                if(m.ElixirUntil>0&&m.ElixirUntil<=unix&&Expire(GuildCN.Potion,1))
                    m=m with {ElixirUntil=0,ElixirNext=0};
                if(m.Timed!=null)
                {
                    var kept=new Dictionary<int,GuildExpiry>(m.Timed);
                    foreach(var (code,expiry) in m.Timed)
                        if(expiry.Week<week&&Expire(code,expiry.Count))kept.Remove(code);
                    m=m with {Timed=kept};
                }
            }
            if(op is GuildAction.Check or GuildAction.Create or GuildAction.Join)
            {
                if(m.Guild!=0)return No("本角色已加入公会。");
                if(m.Left>=today)return No("退出公会后，次日早上 6 点才能重新加入或创建。");
                if(!GuildCN.ValidName(text))return No("名称请用 2 至 8 个汉字或 2 至 16 个字母、数字。");
                var found=b.Groups.Values.FirstOrDefault(g=>string.Equals(g.Name,text,StringComparison.OrdinalIgnoreCase));
                if(op==GuildAction.Join)
                {
                    if(found==null||!_file.Characters.Any(c=>c.AccountId==row.AccountId&&c.Id==found.Leader))
                        return No("跨账号加入请先在公会界面申请，等待会长批准。");
                    if(b.People.Count(p=>p.Value.Guild==found.Id)>=GuildCN.MemberLimit)return No("公会人数已满。");
                    m=m with {Guild=found.Id,Memo="",SoloGoal=false};
                    foreach(var key in b.Applications!.Where(p=>p.Value.Character==who).Select(p=>p.Key).ToArray())b.Applications!.Remove(key);
                    return Save($"已加入 {found.Name}。");
                }
                if(!GuildCN.Eligible(row))return No(GuildCN.Solo?"角色满 10 级后才能建会。":"需要 100 级并达到 7743 名望。");
                if(found!=null)return No("公会名称已使用。");
                if(GetGold(row)<GuildCN.Cost)return No("建会需要 30 万金币，余额不足。");
                if(op==GuildAction.Check)return new(true,"名称可用。",row);
                int id=checked(b.Serial+1);
                b=b with {Serial=id};
                b.Groups.Add(id,new(id,text,who,checked((int)unix)));
                m=m with {Guild=id,Memo="",SoloGoal=false};
                row=row with {StateJson=WithGold(row.StateJson,GetGold(row)-GuildCN.Cost)};
                if(GetGold(row)!=GetGold(expected)-GuildCN.Cost)return No("扣费失败。");
                return Save($"已创建 {text}，扣除 30 万金币。输入“公会帮助”查看操作。");
            }
            if(!b.Groups.TryGetValue(m.Guild,out var stored))return No("请先加入公会。");
            var g=GuildCN.Roll(stored,unix);
            bool owner=g.Leader==who;
            GuildReply Commit(string message){b.Groups[g.Id]=g;return Save(message);}
            var people=b.People.Where(p=>p.Value.Guild==g.Id).Select(p=>p.Key).ToArray();
            GuildMember Exit(GuildMember member,bool voluntary=true)=>member with {Guild=0,Left=voluntary?today:member.Left,SoloGoal=false,Memo=""};
            switch(op)
            {
                case GuildAction.Status:
                    return new(true,GuildCN.Status(GuildFor(row,now)!),row);
                case GuildAction.Leave:
                case GuildAction.Disband:
                    if(op==GuildAction.Disband&&!owner)return No("只有会长可以解散。");
                    if(owner&&people.Length!=1)return No("请先转让会长或移除其他角色。");
                    if(owner&&op==GuildAction.Leave)return No("会长请转让职位，或输入“解散公会 公会名”。");
                    if(owner) {
                        b.Groups.Remove(g.Id);
                        foreach(var key in b.Applications!.Where(p=>p.Value.Guild==g.Id).Select(p=>p.Key).ToArray())b.Applications!.Remove(key);
                    }
                    m=Exit(m);
                    return Save(owner?"公会已解散，次日早上 6 点后可以重新建会。":"已退出公会，次日早上 6 点后可重新加入。");
                case GuildAction.Delegate:
                case GuildAction.Expel:
                    if(!owner)return No("仅会长可操作。");
                    var target=_file.Characters.FirstOrDefault(c=>people.Contains(c.Id)&&c.Id!=who&&
                        c.Name==text);
                    if(target==null)return No("请选择本公会的另一名角色。");
                    if(op==GuildAction.Delegate)g=g with {Leader=target.Id};
                    else b.People[target.Id]=Exit(GuildCN.Roll(b.People[target.Id],now),false);
                    return Commit(op==GuildAction.Delegate?$"已转让给 {text}。":$"已移除 {text}。");
                case GuildAction.Announce:
                    if(!owner||!GuildCN.Line(text,160))return No("只有会长可以发布公告，最多 80 个汉字。");
                    g=g with {Notice=text};return Commit("公会公告已更新。");
                case GuildAction.Memo:
                    if(!GuildCN.Line(text,28))return No("留言请控制在 14 个汉字内。");
                    m=m with {Memo=text};return Commit("个人留言已更新。");
                case GuildAction.Login:
                    if(m.Login>=today)return row!=expected?Commit("已清理过期公会物品。"):No("");
                    m=GuildCN.Earn(m with {Login=today},100);return Commit("今日首次登录，贡献度 +100。");
                case GuildAction.Speech:
                    if(!GuildCN.Line(text,255))return No("请填写要说的话。");
                    if(m.Speech>=today)return No("今日发言贡献已获得。");
                    m=GuildCN.Earn(m with {Speech=today},50);return Commit("今日首次公会发言，贡献度 +50。");
                case GuildAction.Goal:
                    if(!GuildCN.Solo||m.SoloGoal)return No("协作目标不可重复接取。");
                    m=m with {SoloGoal=true};
                    return Commit(row.Level<25?"已接协作目标。10 至 24 级可单人通关一次主线地下城，获得 15 点。":"已接协作目标。单人通关一次推荐地下城，按双人组队计 15 点。");
                case GuildAction.Clear:
                    if(run==null||run.Selected?.Id!=who||run.Account!=row.AccountId||run.Phase!="Dungeon"||
                        !run.SettlementStarted||!run.SettlementPublished||run.DungeonEnteredAt==default||
                        run.DungeonEnteredAt.UtcTicks<=m.LastClear||run.DungeonEnteredAt>now)return No("");
                    bool raid=EpicQuests.RaidResult.From(run).Raid>0 ||
                        run.SpecialRunKind==9&&PreyRun.IsSkyNest(run.DungeonId)&&run.Prey is {Finished:true,Failed:false,RaidComplete:true} bird&&bird.Credited(run.DungeonId,(uint)who)||
                        run.SpecialRunKind==12&&CosmoFiendWarRun.IsClassicRaid(run.DungeonId)&&run.CosmoFiend?.CompletedAt(run.DungeonId)==true&&run.CosmoFiend.Credited(run.DungeonId,(uint)who);
                    bool special=run.SpecialRunKind is 6 or 7 && UsesSavedRaidCard(run);
                    int level=value>0?value:row.Level;
                    bool proper=run.SpecialRunKind==0&&AdventureRules.RecommendedDungeon(run.DungeonId,level);
                    bool solo=m.SoloGoal&&GuildCN.QualifiesForSolo(run,level,proper);
                    if(!proper&&!raid&&!special&&!solo)return No("");
                    int gain=raid?250:special?50:10+(solo?GuildCN.SoloBonus:0);
                    m=GuildCN.Earn(m with {LastClear=run.DungeonEnteredAt.UtcTicks,SoloGoal=m.SoloGoal&&!solo},gain);
                    int xp=(int)Math.Min(GuildCN.Goals[^1],(long)g.Xp+experience);
                    g=g with {Xp=xp,Wins=checked(g.Wins+1),Crystals=Math.Min(5000,g.Crystals+1)};
                    return Commit($"{(solo?"协作目标完成，":"")}公会贡献 +{gain}，本周 {m.Points}，本月 {m.Monthly}。");
                case GuildAction.Donate:
                    if(value<=0||GetGold(row)<value||value>GuildCN.FundsCap[g.Tier]-g.Funds)
                        return No("请核对捐款金额、金币余额和公会资金上限。");
                    row=row with {StateJson=WithGold(row.StateJson,GetGold(row)-value)};
                    if(GetGold(row)!=GetGold(expected)-value)return No("未扣款。");
                    g=g with {Funds=g.Funds+value};return Commit($"捐款 {value} 金币，公会资金 {g.Funds}。");
                case GuildAction.Promote:
                    if(!owner||g.Tier>=5||g.Promotion>0)return No("需要会长操作，晋阶中或已满级不能重复申请。");
                    int price=GuildCN.UpgradeCost[g.Tier],need=GuildCN.CrystalCost[g.Tier];
                    if(g.Xp<GuildCN.Goals[g.Tier*10-1]||g.Funds<price||g.Crystals<need)
                        return No($"本阶经验需满，还需公会资金 {price}、晶体 {need}。");
                    g=g with {Funds=g.Funds-price,Crystals=g.Crystals-need,Promotion=unix+60*GuildCN.UpgradeMinutes[g.Tier]};
                    return Commit($"守护石开始晋阶，需要 {GuildCN.UpgradeMinutes[g.Tier]} 分钟。");
                case GuildAction.Visit:
                    if(g.Promotion==0||m.HallDay>=today)return No("");
                    m=m with {HallDay=today};
                    g=GuildCN.Roll(g with {Promotion=g.Promotion-60},unix);
                    return Commit("今日首次到访公会大厅，晋阶时间缩短 1 分钟。");
                case GuildAction.Claim:
                    bool monthly=m.Monthly>=GuildCN.MonthlyGoal&&m.ClaimedMonth<month;
                    if(monthly&&m.ElixirUntil>0)return No(m.ElixirUntil>unix?"上一瓶药剂尚未过期。":"请先解锁过期药剂。");
                    int coins=Math.Min(m.Due,Math.Max(0,GuildCN.CoinCap[g.Tier]-GuildCN.Coins(row)));
                    if(coins==0&&!monthly)return No(m.Due>0?"硬币已满，消费后仍可领取。":"没有可领取的奖励。每周四 6 点结算硬币，每月贡献 1100 点可领取药剂。");
                    if(coins>0)
                    {
                        var changed=GuildGive(row,GuildCN.Coin,coins,out _,out _);
                        if(changed==null)return No("请清理任务栏后重试。");
                        row=changed;m=m with {Due=m.Due-coins};
                    }
                    if(monthly)
                    {
                        var changed=GuildGive(row,GuildCN.Potion,1,out _,out _);
                        if(changed==null)return No("请清理消耗品栏后重试，奖励仍可领取。");
                        row=changed;m=m with {ClaimedMonth=month,ElixirUntil=unix+7*86400,ElixirNext=0};
                    }
                    return Commit($"已领取{(coins>0?$"公会硬币 ×{coins}":"")}{(monthly?" 公会能量药剂 ×1（7天）":"")}。");
                case GuildAction.Buy:
                    if(GuildCN.Offer(value) is not {} offer||quantity is <1 or >100)return No("请核对商品和数量。");
                    if(m.Timed?.GetValueOrDefault(value) is {} past&&past.Week!=week)return No("请先解锁过期物品。");
                    int already=m.Bought?.GetValueOrDefault(value)??0;
                    if(offer.Limit>0&&quantity>offer.Limit-already)return No($"该商品本周限购 {offer.Limit} 件。");
                    if(offer.Limit<0&&(quantity!=1||m.Scrolls?.Contains(value)==true))return No("每种净化卷轴每天限购一次。");
                    int cost=checked(offer.Cost*quantity);
                    var paid=GuildTake(row,offer.Currency,cost);
                    if(paid==null)return No($"材料不足或已锁定，需要 {cost} 个{(offer.Currency==GuildCN.Coin?"公会硬币":"兑换材料")}。");
                    var bought=GuildGive(paid,value,quantity,out slot,out count);
                    if(bought==null)return No("请清理对应背包，材料未扣。");
                    row=bought;
                    if(offer.Limit>0)m=m with {Bought=new Dictionary<int,int>(m.Bought??[]){[value]=already+quantity}};
                    if(offer.Limit<0)m=m with {Scrolls=[..m.Scrolls??[],value]};
                    if(GuildCN.Timed(value))
                    {
                        int previous=m.Timed?.GetValueOrDefault(value)?.Count??0;
                        m=m with {Timed=new Dictionary<int,GuildExpiry>(m.Timed??[]){[value]=new(week,previous+quantity)}};
                    }
                    return Commit($"兑换成功，已扣 {cost} 个{(offer.Currency==GuildCN.Coin?"硬币":"材料")}。");
                case GuildAction.Use:
                    if(!GetInventory(row).Any(x=>x.ItemId==value&&x.Slot==position&&x.Count>0)||LockedInBag(row,position))
                        return No("物品已移动或被锁定。");
                    if(value==GuildCN.Potion)
                    {
                        if(m.ElixirUntil<=unix||m.ElixirNext>unix)return No("药剂已过期或冷却中。");
                        m=m with {ElixirNext=unix+180};
                        return Commit("使用公会能量药剂，持续 180 秒，使用期间不消耗。");
                    }
                    if(!GuildCN.Box(value)||GuildCN.Offer(value) is not {} box)return No("未找到该礼盒。");
                    if(GuildCN.Timed(value))
                    {
                        if(m.Timed?.GetValueOrDefault(value) is not {} grant||grant.Week!=week||grant.Count<1)return No("礼盒已过期。");
                        m=m with {Timed=new Dictionary<int,GuildExpiry>(m.Timed){[value]=grant with {Count=grant.Count-1}}};
                    }
                    if(value==490011953&&(row.Level<85||quantity is not (10154434 or 10154436)))return No("请在 85 级后选择一张卡片。");
                    reward=value switch {490011953=>quantity,490015908=>90003+10*System.Security.Cryptography.RandomNumberGenerator.GetInt32(13),_=>box.Output};
                    received=value is 490011953 or 490015908?1:box.Amount;
                    if(reward==GuildCN.Coin&&GuildCN.Coins(row)>GuildCN.CoinCap[g.Tier]-received)return No("请先使用部分公会硬币。");
                    var opened=GuildTake(row,value,1,position);
                    if(opened==null||GuildGive(opened,reward,received,out slot,out count) is not {} obtained)return No("请整理背包后再开启。");
                    row=obtained;return Commit($"已开启公会礼盒，获得 {received} 件奖励。");
                default:return No("未识别的公会操作。");
            }
        }
    }
}

