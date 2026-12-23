// Prices from the 100CN STKs. Prices and issued items are separate:
// account-bound Knight crystals are ordinary bag materials, not account coins.
using System.Collections.Generic;

namespace FreshRoot;

internal static class FestivalTradeGoods
{
    internal sealed record Price(long Currency,int Amount);
    internal static readonly Dictionary<uint,Price> Prices=new()
    {
        [490023504]=new(DestinyCN.Seal,300),
        [490023506]=new(DestinyCN.Seal,15),
        [490023507]=new(DestinyCN.Seal,60),
        [490023509]=new(DestinyCN.Seal,200),
        [490023510]=new(DestinyCN.Seal,20),
        [490023514]=new(DestinyCN.Seal,200),
        [490023515]=new(DestinyCN.Seal,30),
        [490020766]=new(490020712,700),
        [490020767]=new(490020712,450),
        [490020769]=new(490020712,450),
        [490020770]=new(490020712,100),
        [490020772]=new(490020712,450),
        [490020773]=new(490020712,300),
        [490020776]=new(490020712,1000),
        [490022046]=new(490022037,550),
        [490022047]=new(490022037,400),
        [490022048]=new(490022037,350),
        [490022049]=new(490022037,200),
        [490022050]=new(490022037,120),
        [490022051]=new(490022037,120),
        [490022052]=new(490022037,70),
        [490022053]=new(490022037,650),
        [490022057]=new(490022037,55),
        [490022059]=new(490022037,25),
        [490022060]=new(490022037,100),
        [490009181]=new(3037,10),
        [490009182]=new(490009183,5),
        [490009185]=new(490009181,10),
        [490009186]=new(490009181,100),
        [490009187]=new(490009181,1000),
        [490009188]=new(490009180,100),
    };

    internal static bool JoustBox(long item) => item is >=490009185 and <=490009188 or 490009190;
    internal static bool KnightCost(long item) => item is 3037 or 490009180 or 490009181 or 490009182 or 490009183;

    internal static bool Valid(uint product,int quantity,(long Id,int Count,int? Slot)[] costs)
    {
        if (Prices.TryGetValue(product,out var price))
            return costs.Length==1 && costs[0].Id==price.Currency && quantity>0 &&
                (long)price.Amount*quantity==costs[0].Count;
        foreach (var cost in costs)
            if (KnightCost(cost.Id) && (product!=0 || cost.Id is not (490009181 or 490009182)))
                return false;
        return true;
    }

    // These five original files are present in the archive, but absent from
    // stackable.lst. Keep their actual item pools. The clock comes from GM.
    internal static void AddJoustBoxes(Dictionary<long,string> target)
    {
        target.TryAdd(490009185,"[minimum level]\n1\n[stackable type]\n`[booster]`\n0\n[booster info]\n[etc]\n1 3037 10000 90\n[/etc]\n[/booster info]\n");
        target.TryAdd(490009186,"[minimum level]\n1\n[stackable type]\n`[booster]`\n0\n[booster info]\n[etc]\n1 3037 10000 900\n[/etc]\n[/booster info]\n");
        target.TryAdd(490009187,"[minimum level]\n1\n[stackable type]\n`[booster]`\n0\n[booster info]\n[etc]\n1 3037 10000 9000\n[/etc]\n[/booster info]\n");
        target.TryAdd(490009188,"[minimum level]\n1\n[stackable type]\n`[booster]`\n0\n[booster info]\n[etc]\n1 490009181 80000 1 490009181 6000 2 490009181 4000 3 490009181 3000 4 490009181 2000 5 490009181 1000 6 490009181 1000 7 490009181 1000 8 490009181 1000 9 490009181 1000 10\n[/etc]\n[/booster info]\n");
        target.TryAdd(490009190,"[minimum level]\n1\n[stackable type]\n`[booster]`\n0\n[booster info]\n[etc]\n1 490009189 55000 1 490009183 40000 1 490009183 4000 2 490009183 1000 3\n[/etc]\n[/booster info]\n");
    }
}
