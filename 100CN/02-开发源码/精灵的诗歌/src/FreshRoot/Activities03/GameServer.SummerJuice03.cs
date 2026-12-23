#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 保留原版 180719 版 322 果汁机。旧编号 2347 只用于读取开关。
    // 保留每种水果原有的十进制槽位，三个选择的顺序不影响配方。
    private static int SummerDrink03(int recipe) => recipe switch
    {
        30=>490008891, 21=>490008892, 120=>490008893, // 草莓
        3=>490008894, 12=>490008895, 102=>490008896, // 金苹果
        300=>490008897, 210=>490008898, 201=>490008899, // 甜瓜
        111=>490008900, // 原版神奇鲜果汁的随机结果只在打开时抽取
        _=>0
    };

    private async Task<bool> MakeSummerDrink03Async(Stream stream,GameSession s,byte[] body)
    {
        int recipe=body.Length==16 ? BitConverter.ToInt32(body,4) : 0;
        int count=body.Length==16 ? BitConverter.ToInt32(body,8) : 0;
        int failed=body.Length==16 ? BitConverter.ToInt32(body,12) : -1;
        int drink=SummerDrink03(recipe);
        bool ok=false;
        // 本期只有十种成品，没有后来阳光彩虹的失败代币。拒绝跨档载荷，保留原料。
        if (drink!=0 && count is >=1 and <=1000 && failed==0 && VisibleTogether(322))
        {
            var ingredients=new List<(long Id,int Count,int? Slot)>(3);
            void Use(long fruit,int portions)
            {
                if (portions!=0) ingredients.Add((fruit,checked(portions*count),null));
            }
            Use(490008889,recipe%10);
            Use(490008888,recipe/10%10);
            Use(490008890,recipe/100);
            ok=await FestivalOperationAsync(stream,s,322,(row,old,day)=>
            {
                var now=DateTimeOffset.UtcNow;
                if (day!=FestivalDay(now) || !OnlineWelfare03.MachineAvailable(Activities.Read(),now) ||
                    !VisibleTogether(322) || !GiftCatalog.Contains(490008900)) return null;
                // 从当前角色的可用物品中扣齐三份。扣料和一封成品邮件在同一笔保存中完成。
                var edit=_store.FestivalExchange(row,ingredients.ToArray());
                if (edit==null) return null;
                return new(old,edit,[new("卡妮娜","消暑果汁","果汁已经榨好啦，请收取。",drink,count)]);
            });
        }
        if (!ok)
        {
            await SendBladeSongReplyAsync(stream,s,680,false,eventId:322);
            string reason=!VisibleTogether(322) ? "活动未开启" : s.Phase!="Town" ? "请先回城" :
                drink==0 || count is <1 or >1000 || failed!=0 ? "请重新选择每杯的三份水果" :
                "请检查消耗栏内未锁定的水果数量及邮箱空间";
            if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"消暑果汁机 · 未扣水果，"+reason+"。");
        }
        else
        {
            // 原窗成功回执消费两对成品号与数量。没有失败项时第二个物品号是 -1。
            var response=new byte[45];
            response[0]=1;
            BitConverter.GetBytes(322).CopyTo(response,1);
            BitConverter.GetBytes(drink).CopyTo(response,5);
            BitConverter.GetBytes(count).CopyTo(response,9);
            BitConverter.GetBytes(-1).CopyTo(response,13);
            await SendAsync(stream,s,1,680,response,"summer-juice680");
            await ActivityFeedbackAsync(stream,s,$"消暑果汁机 · 已用水果 ×{count*3}，成品 ×{count} 已寄到邮箱。");
        }
        return true;
    }
}
