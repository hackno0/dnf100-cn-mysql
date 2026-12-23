#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed record JarBook
    {
        public int FreeDay { get; init; } = -1;
        public int Paid { get; init; }
        public long Revision { get; init; }
        public Dictionary<int,long[]> Drawn { get; init; } = new();
    }
    private sealed partial record Festival
    {
        public JarBook Jars { get; init; } = new();
        public int FlowerDay { get; init; } = -1;
        public int FlowerCount { get; init; }
    }

    private static T WeightedFestival<T>(T[] options, Func<T,int> weight)
    {
        int pick=RandomNumberGenerator.GetInt32(options.Sum(weight));
        foreach (var entry in options)
            if ((pick-=weight(entry))<0) return entry;
        throw new InvalidDataException("原版奖励权重无效");
    }

    // 原版木罐首抽免费且不累计能量；另三罐在各自的池内按物品去重。
    private Task<bool> BuyDanjinJarAsync(Stream stream, GameSession s, int jarId,
        JarView shown, Action<JarDraw> result,Action<string> explain) =>
        FestivalOperationAsync(stream,s,615,(row,old,day)=>
        {
            var jar=FestivalRules.Jars.SingleOrDefault(x=>x.Id==jarId);
            var book=old.Jars;
            if (row.Id!=shown.Character || shown.Schedule!=Activities.Read().Revision ||
                day!=shown.Day || jar==null || book.Revision!=shown.Revision ||
                book.FreeDay>day || book.Drawn==null || book.Paid is <0 or int.MaxValue ||
                book.Revision is <0 or long.MaxValue) return null;
            bool free=jar.Unlimited && FestivalRules.FreeWood==1 && book.FreeDay<day;
            if (free!=(jar.Unlimited && shown.Free)) return null;
            long[] used=book.Drawn.GetValueOrDefault(jarId) ?? [];
            var pool=jar.Items.Where(x=>jar.Unlimited || !used.Contains(x.Item)).ToArray();
            if (pool.Length==0) { explain("这一种袖珍罐已经售罄。"); return null; }
            var cost=free ? null : _store.FestivalExchange(row,[(FestivalRules.Coin,jar.Coins,null)]);
            if (!free && cost==null)
            {
                explain($"需要土罐的特制金币 ×{jar.Coins}，请检查可用数量和道具锁。");
                return null;
            }
            explain("开罐奖励未能保存，请刷新后重试。");
            var picked=WeightedFestival(pool, x=>x.Weight);
            var next=book with { FreeDay=free ? day : book.FreeDay, Revision=checked(book.Revision+1),
                Paid=free ? book.Paid : checked(book.Paid+1) };
            if (!jar.Unlimited)
                next=next with {Drawn=new(book.Drawn) { [jarId]=[..used,picked.Item] }};
            const string title="土罐的特别袖珍罐商店";
            var mail=new List<Letter> {new("土罐",title,"袖珍罐开启奖励已送达！",picked.Item,picked.Count)};
            foreach (var tier in FestivalRules.Energy.Where(t=>t.Threshold>book.Paid && t.Threshold<=next.Paid))
                mail.Add(new("土罐",title,"土罐的特别袖珍罐商店的老顾客专享福利已送达。",tier.Item,tier.Count));
            var tiers=Enumerable.Range(0,FestivalRules.Energy.Length).Where(i=>
                FestivalRules.Energy[i].Threshold>book.Paid && FestivalRules.Energy[i].Threshold<=next.Paid).ToArray();
            // A repeated weighted entry is one item in the limited stock.
            int left=jar.Unlimited ? -1 : pool.Where(p=>p.Item!=picked.Item).Select(p=>p.Item).Distinct().Count();
            result(new(picked,tiers,free ? 0 : jar.Coins,next.Paid,left));
            return new(old with {Jars=next},cost,mail.ToArray());
        });

    // 490711015 的新幸运盒与 615 商店不同。每只罐的商品和分级奖励各抽一次。
    private sealed record LuckyResult(string Grade,FestivalRules.Loot Goods,FestivalRules.Loot Item);
    private static LuckyResult[] RollClassicJars(int count)
    {
        if (count is not (1 or 10)) return [];
        var results=new LuckyResult[count];
        for (int i=0; i<count; i++)
        {
            var grade=WeightedFestival(FestivalRules.Lucky,x=>x.Weight);
            results[i]=new(grade.Name,WeightedFestival(FestivalRules.Goods,x=>x.Weight),
                WeightedFestival(grade.Items,x=>x.Weight));
        }
        return results;
    }

    // 2370 signs in and redeems milestone bouquets through independent actions in Activities03.
}
