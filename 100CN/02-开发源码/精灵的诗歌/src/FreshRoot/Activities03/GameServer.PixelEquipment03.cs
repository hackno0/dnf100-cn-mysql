#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static FestivalRules.Recipe? PixelRecipe03(int product) =>
        FestivalRules.Products.SingleOrDefault(r=>r.Item==product) ??
        FestivalRules.PixelRecipes03.SingleOrDefault(r=>r.Item==product);

    private static bool MoveGear03(Dictionary<int,int> bag,int item,int amount)
    {
        if (!FestivalRules.PixelGear03.TryGetValue(item,out var spec)) return false;
        long after=(long)bag.GetValueOrDefault(item)+amount;
        if (after<0 || after>spec.Limit) return false;
        if (after==0) bag.Remove(item);
        else bag[item]=(int)after;
        return true;
    }

    // deleteequipwindow.xui confirms one C681 per checked rarity. The town cargo
    // filter only changes the display. No item selection or reward comes from it.
    private async Task<bool> DeletePixelGear03Async(Stream stream,GameSession s,long rev,
        byte[] body,int grade,ActivityClock03 clock)
    {
        string label=grade switch {0=>"普通",1=>"高级",2=>"稀有",3=>"神器",6=>"传说",4=>"史诗",_=>""};
        int removed=0;
        long protectedUnits=0;
        string reason="请重新打开像素仓库，核对勾选的品级。";
        var last=clock.PixelDisplayedGear;
        bool ok=label.Length>0 && last!=null && await InPixelTownAsync(stream,s,rev,(town,log,day)=>
        {
            // Compare this rarity alone. The same confirmation may have sent
            // another grade immediately beforehand. Never delete unseen additions.
            var entries=town.Bag.Where(i=>FestivalRules.PixelRarity(i.Key)==grade)
                .OrderBy(i=>i.Key).Select(i=>(Item:i.Key,Count:i.Value)).ToArray();
            if (entries.Length==0)
            {
                reason="仓库中没有可删除的"+label+"装备。";
                return null;
            }
            if (!entries.SequenceEqual(last.Where(i=>FestivalRules.PixelRarity(i.Item)==grade)))
            {
                reason="仓库内装备已变化，请核对后重新选择。";
                return null;
            }
            // A default normal grade is not proof of a visible name in the delete window.
            // Keep those old records, even when other normal gear is explicitly confirmed.
            protectedUnits=entries.Where(i=>FestivalRules.PixelDefaultGrade03(i.Item)).Sum(i=>(long)i.Count);
            entries=entries.Where(i=>!FestivalRules.PixelDefaultGrade03(i.Item)).ToArray();
            if (entries.Length==0)
            {
                reason="现有普通装备仅含原表没有名称的旧装备，已全部保留。";
                return null;
            }
            var bag=new Dictionary<int,int>(town.Bag);
            foreach (var (item,count) in entries)
            {
                if (!FestivalRules.PixelGear03.TryGetValue(item,out var def) ||
                    count<=0 || count>def.Limit || !bag.Remove(item)) return null;
                removed=checked(removed+count);
            }
            reason="未保存删除操作，请重新打开仓库。";
            return new(town with {Bag=bag},log,[]);
        });
        await PublishPixel03Async(stream,s);
        await ReplyActivity03Async(stream,s,601,body,ok,"pixel-delete");
        if (CurrentPlayer(s) && s.Selected?.Id==clock.Character)
            await ActivityFeedbackAsync(stream,s,ok
                ? $"像素仓库 · 已删除 {removed} 件未穿戴的{label}装备。"+
                    (protectedUnits>0 ? $"另有 {protectedUnits} 件原表没有名称的普通装备已保留。" : "")
                : "像素仓库 · 本次未删除装备。"+reason);
        return true;
    }

    private Task<bool> ChangePixelHero03Async(Stream stream,GameSession s,long rev,int action,
        int who,int arg=0,int amount=0) =>
        InPixelTownAsync(stream,s,rev,(town,log,day)=>
        {
            if (!town.Unlocked(who) || s.Selected is not {} row) return null;
            var hero=town.Hero(who,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (hero.Owner!=0 && hero.Owner!=row.Id) return null;
            var bag=new Dictionary<int,int>(town.Bag);
            switch (action)
            {
                case 5:
                {
                    // 两个字段分别是装备编号和部位。只能穿背包中真实存在且与部位相符的装备。
                    int slot=arg is >=0 and <4 ? arg:amount;
                    int item=arg is >=0 and <4 ? amount:arg;
                    if ((uint)slot>=4 || !FestivalRules.PixelGear03.TryGetValue(item,out var info) ||
                        info.Slot!=slot || hero.Gear[slot]==item || !MoveGear03(bag,item,-1)) return null;
                    int old=hero.Gear[slot];
                    if (old!=0 && !MoveGear03(bag,old,1)) return null;
                    var gear=(int[])hero.Gear.Clone();
                    gear[slot]=item;
                    hero=hero with {Gear=gear};
                    break;
                }
                case 9:
                {
                    // 每升一级得到一点，四项依次是攻击、防御、生命和暴击。
                    if ((uint)arg>=4 || amount!=1 || hero.Points.Sum()>=hero.Level-1) return null;
                    var points=(int[])hero.Points.Clone();
                    points[arg]++;
                    hero=hero with {Points=points};
                    break;
                }
                case 17:
                {
                    // 本版 character status reset gold 为首价 500、每级再加 500。
                    if (hero.Level<=1 || hero.Points.Sum()==0) return null;
                    int cost=500+(hero.Level-2)*500;
                    if (cost>log.PixelCoins) return null;
                    log=log with {PixelCoins=log.PixelCoins-cost};
                    hero=hero with {Points=new int[4]};
                    break;
                }
                case 16:
                {
                    if (arg is <50 or >53 || amount!=1 || bag.GetValueOrDefault(arg)<=0 ||
                        !hero.Ready || hero.Life>=hero.MaxLife) return null;
                    if (--bag[arg]==0) bag.Remove(arg);
                    hero=hero with {Life=Math.Min(hero.MaxLife,hero.Life+FestivalRules.PixelHeal03[arg-50])};
                    break;
                }
                case 12:
                    // 击败怪物前原窗先报当前生命。这里只接受出征者减少的部分，治疗另走药剂或休息。
                    if (hero.Owner!=row.Id || hero.Trip<=0 || hero.Route<=0 || !hero.Ready ||
                        arg<=0 || arg>=hero.Life) return null;
                    hero=hero with {Life=arg};
                    break;
                default:
                    return null;
            }
            if (hero.Life>hero.MaxLife) hero=hero with {Life=hero.MaxLife};
            return new(town with {Bag=bag,Roster=new(town.Roster){[who]=hero}},log,[]);
        });

    // 15 号动作是玩家在土罐店开罐。只花像素城镇的金币。结果写进像素背包后再通知原动画。
    private async Task<bool> DrawPixelJar03Async(Stream stream,GameSession s,long rev,int building,int kind,int qty)
    {
        if (PixelBuildingScript03(building)!=20005 || (uint)kind>=(uint)FestivalRules.PixelJars03.Length ||
            qty is not (1 or 10)) return false;
        var jar=FestivalRules.PixelJars03[kind];
        byte[] result=new byte[88];
        BitConverter.GetBytes(15).CopyTo(result,0);
        BitConverter.GetBytes(qty).CopyTo(result,4);
        bool ok=await InPixelTownAsync(stream,s,rev,(town,log,day)=>
        {
            if (town.Level(building)<jar.Level || jar.Cost<=0 || log.PixelCoins<qty*jar.Cost) return null;
            var bag=new Dictionary<int,int>(town.Bag);
            for (int i=0;i<qty;i++)
            {
                int slot=PixelLoot03(jar.Loot);
                if (slot<0) return null;
                int item=jar.Loot[slot], number=jar.Loot[slot+1];
                if (number<=0 || !MoveGear03(bag,item,number)) return null;
                BitConverter.GetBytes(item).CopyTo(result,8+i*8);
                BitConverter.GetBytes(number).CopyTo(result,12+i*8);
            }
            return new(town with {Bag=bag},log with {PixelCoins=log.PixelCoins-qty*jar.Cost},[]);
        });
        if (ok) await SendAsync(stream,s,0,1944,result,"pixel-jar1944");
        return ok;
    }
}
