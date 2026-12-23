#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class AttendanceNamesCN
{
    // Native names for attendance, journey, Danjin, transfer and rune awards.
    // A name is for the receipt and never authorizes an item.
    private static readonly Lazy<Dictionary<long,string>> Names=new(()=>
    {
        using var input=typeof(AttendanceNamesCN).Assembly.GetManifestResourceStream("FreshRoot.attendance-names.json.gz")
            ?? throw new InvalidDataException("缺少签到奖励名称表。");
        using var zip=new GZipStream(input,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<long,string>>(zip)!;
    });

    internal static string? Name(long item)=>Names.Value.GetValueOrDefault(item);
}

public sealed partial class GameServer
{
    private async Task AttendanceGiftReceiptAsync(Stream stream,GameSession s,CharRow before,
        CharRow saved,GiftCatalog.Plan grant,string origin)
    {
        // Anniv. seals share a wallet with the airship. Essence is also
        // account material. Neither appears in the ordinary item delta.
        var shared=grant.Rewards.Where(r=>FestivalMaterials.Shared(r.Item))
            .GroupBy(r=>r.Item).Select(g=>(Id:g.Key,Count:g.Sum(x=>(long)x.Count))).ToArray();
        if (shared.Length!=0)
        {
            await UpdateAdventureProgressAsync(stream,s);
            var balance=_store.AdventureMaterials(saved.AccountId).Festival;
            foreach (var entry in shared)
                await ActivityFeedbackAsync(stream,s,$"{origin} · {FestivalName(entry.Id)} ×{entry.Count} 已存入账号材料，现有 {balance.Count(entry.Id)} 个。");
        }
        if (grant.Source is 490025780 or 490026187)
        {
            static long Food(CharRow row)=>PetInventory.Read(row)
                .Where(p=>p.Item==24 && PetInventory.IsFoodSlot(p.Slot)).Sum(p=>(long)p.Serial);
            long gain=Food(saved)-Food(before);
            if (gain>0) await ActivityFeedbackAsync(stream,s,$"{origin} · 宠物饲料 ×{gain} 已放入宠物栏的消耗品页。");
        }
        if (grant.Source==490026184)
        {
            foreach (var group in grant.Rewards.Where(r=>r.Kind=="premium").GroupBy(r=>r.Item))
                await ActivityTextAsync(stream,s,$"{origin} · {AttendanceNamesCN.Name(group.Key)} ×{group.Sum(r=>r.Count)} 已记入账号契约。");
            await ActivityTextAsync(stream,s,$"王者契约礼包 · 四项账号契约各增加 {7L*grant.OpenCount} 天，详情见消息栏。",true);
        }
        if (grant.Source==490026192)
        {
            static int Pets(CharRow row)=>PetInventory.Read(row)
                .Count(p=>p.Item==400990703 && PetInventory.IsCreatureSlot(p.Slot));
            int gain=Pets(saved)-Pets(before);
            if(gain>0)await ActivityFeedbackAsync(stream,s,$"{origin} · 迷你土罐 ×{gain} 已放入宠物栏。");
        }
        if (grant.Source==490026193)
        {
            var clothes=CharStore.GetAvatarInventory(saved).Where(a=>grant.NewAvatarSlots.Contains(a.Slot)).ToArray();
            foreach(var group in clothes.GroupBy(a=>a.ItemId))
                await ActivityTextAsync(stream,s,$"{origin} · {AttendanceNamesCN.Name(group.Key)} ×{group.Count()} 已放入装扮栏。");
            if(clothes.Length>0)
                await ActivityTextAsync(stream,s,$"{origin} · {clothes.Length} 件土罐装扮已放入装扮栏，明细见消息栏。",true);
        }
        if (grant.Rewards.Any(r=>r.Kind=="growth-stone"))
        {
            var old=CharStore.GetTalismanItems(before).Select(t=>t.Slot).ToHashSet();
            foreach (var group in CharStore.GetTalismanItems(saved).Where(t=>t.Slot is >=0 and <320 &&
                !old.Contains(t.Slot)).GroupBy(t=>(t.Item,Tab:t.Slot<80 ? "护石栏" : "符文栏")))
            {
                string item=AttendanceNamesCN.Name(group.Key.Item) ?? FestivalName(group.Key.Item);
                await ActivityFeedbackAsync(stream,s,$"{origin} · {item} ×{group.Count()} 已放入{group.Key.Tab}。");
            }
        }
        await PublishBagReceiptAsync(stream,s,origin,before,saved,
            id=>AttendanceNamesCN.Name(id) ?? MayRewardsCN.Name(id) ?? FestivalName(id));
    }
}
