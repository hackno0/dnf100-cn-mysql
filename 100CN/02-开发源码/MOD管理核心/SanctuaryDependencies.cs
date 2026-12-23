#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CN100.Mods;

internal sealed partial class ModManager
{
    // These narrow views are read only during removal of an already committed
    // expansion. Do not deserialize or rewrite an account with launcher models.
    private sealed record SanctuaryActor(string StateJson);
    private sealed record SanctuaryStore(SanctuaryActor[]? Characters,Dictionary<string,string>? AccountCargoItems);
    private sealed record SanctuaryObject(long ItemId,long Count,bool Claimed,bool IsBot);
    private sealed record SanctuaryMail(SanctuaryObject[]? Items,bool Claimed);
    private sealed record SanctuaryDelivery(SanctuaryMail[]? Mails,SanctuaryObject[]? Listings,JsonElement? Pending);

    private static string? SanctuaryDependency(string state)
    {
        static bool Gear(long id) => id>0 && id<=int.MaxValue && SanctuaryRelease.Types.ContainsKey((int)id);
        static bool Contains(JsonElement value,string key)
        {
            if(!value.TryGetProperty(key,out var items))return false;
            foreach(var entry in items.EnumerateArray())
                if(entry.ValueKind==JsonValueKind.Array && entry.GetArrayLength()>=2 &&
                   entry[1].ValueKind==JsonValueKind.Number && entry[1].TryGetInt64(out long id) && Gear(id) &&
                   (entry.GetArrayLength()==2 || entry[2].GetInt64()>0))return true;
            return false;
        }
        T? Read<T>(string file) where T:class
        {
            string path=Path.Combine(state,file);
            ModImport.CheckParents(path);
            try
            {
                using var stream=File.OpenRead(path);
                return JsonSerializer.Deserialize<T>(stream)??throw new JsonException();
            }
            catch(FileNotFoundException){return null;}
            catch(DirectoryNotFoundException){return null;}
        }

        var store=Read<SanctuaryStore>("store.json");
        foreach(var actor in store?.Characters??[])
        {
            using var doc=JsonDocument.Parse(actor.StateJson);
            var root=doc.RootElement;
            if(Contains(root,"equipment"))return "角色装备栏";
            if(Contains(root,"inventory"))return "角色背包";
            if(Contains(root,"personal_cargo_items"))return "个人金库";
        }
        if(store?.AccountCargoItems is {} cargo)
            foreach(string text in cargo.Values)
            {
                using var doc=JsonDocument.Parse(text);
                if(Contains(doc.RootElement,"Items"))return "账号金库";
            }
        var delivery=Read<SanctuaryDelivery>("auction.json");
        if(delivery?.Pending is {ValueKind: not JsonValueKind.Null})
            throw new IOException("有交易等待保存，请保留当前圣域装备，正常进入游戏并退出后再试。");
        if(delivery?.Mails?.Any(m=>!m.Claimed && m.Items?.Any(t=>!t.Claimed && t.Count>0 && Gear(t.ItemId))==true)==true)
            return "待收邮件";
        if(delivery?.Listings?.Any(t=>!t.IsBot && t.Count>0 && Gear(t.ItemId))==true)return "已有寄售物品";
        return null;
    }

    private static bool RemovingSanctuary(Catalog before,Catalog next) =>
        before.Packs.Any(p=>p.Enabled && p.RepairKey==SanctuaryRelease.RepairKey) &&
        !next.Packs.Any(SanctuaryPack);

    // Always use the same service lock as the file swaps. The early check
    // avoids a full rebuild. The final check covers any intervening changes.
    private void ProtectSanctuary(Catalog before,Catalog next)
    {
        if(!RemovingSanctuary(before,next))return;
        try
        {
            if(SanctuaryDependency(Path.Combine(serviceDir,"state")) is {} position)
                throw new IOException($"「{position}」中还有圣域史诗装备，已保留原组合。请保留「圣域史诗装备」启用，确认游戏内不再持有相关装备后才能移除。");
        }
        catch(Exception ex) when(ex is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new IOException("无法核对圣域装备的持有情况，已保留原组合和存档。",ex);
        }
    }
}
