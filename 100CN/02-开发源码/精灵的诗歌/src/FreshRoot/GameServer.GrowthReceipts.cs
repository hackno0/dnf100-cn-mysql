#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class GrowthNamesCN
{
    private static readonly Lazy<Dictionary<long,string>> Names=new(()=>
    {
        using var bytes=new MemoryStream(Convert.FromBase64String(Data));
        using var gz=new GZipStream(bytes,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<long,string>>(gz)!;
    });
    internal static string? Name(long id)=>Names.Value.GetValueOrDefault(id);
}

public sealed partial class GameServer
{
    private static string GrowthName(long id)=>GrowthNamesCN.Name(id) ?? FestivalName(id);

    private async Task GrowthMailNoticeAsync(Stream stream,GameSession s,string label,
        int character,int item,int count,bool existing)
    {
        if(!CurrentPlayer(s) || s.Selected?.Id!=character) return;
        string where=existing ? "已有寄送记录，本次未重复发放。" : "已寄到当前角色邮箱，请查收附件。";
        await ActivityFeedbackAsync(stream,s,$"成长加速 · {label} · {GrowthName(item)} ×{count} {where}");
    }

    private async Task GrowthGiftNoticeAsync(Stream stream,GameSession s,CharRow prior,CharRow saved,GiftCatalog.Plan plan)
    {
        const string label="成长加速";
        await PublishBagReceiptAsync(stream,s,label,prior,saved,id=>GrowthName(id));
        if (plan.Rewards.Any(r=>r.Kind=="silver") &&
            CharStore.GetCargoCapacity(saved)>CharStore.GetCargoCapacity(prior))
            await ActivityFeedbackAsync(stream,s,$"成长加速 · 银质金库已启用，共 {CharStore.GetCargoCapacity(saved)} 格。");
        foreach(string kind in new[]{"growth-medal","growth-stone"})
        {
            var items=plan.Rewards.Where(r=>r.Kind==kind).Select(r=>r.Item).Distinct().ToArray();
            if(items.Length==0) continue;
            long Count(CharRow row,long item)=>kind=="growth-medal"
                ? CharStore.GetMedals(row).Where(g=>g.Item==item).Sum(g=>g.Count)
                : CharStore.GetTalismanItems(row).LongCount(g=>g.Item==item);
            string where=kind=="growth-medal" ? "勋章栏" : "护石与符文栏";
            long total=0;
            foreach(long item in items)
            {
                long added=Count(saved,item)-Count(prior,item);
                if (added<=0) continue;
                await ActivityTextAsync(stream,s,$"成长加速 · {GrowthName(item)} ×{added} 已存入{where}。");
                total+=added;
            }
            if (total>0) await ActivityTextAsync(stream,s,$"成长加速 · {total} 件已存入{where}，明细见消息栏。",true);
        }
    }
}
