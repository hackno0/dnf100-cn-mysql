#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // [buy restrict item] 102, rows 317..319 and 321..322. Same purchase
    // limit on 106044, but its 490706390 does not have a monthly expiry.
    private static uint MonthlyCashProduct(long item) => item switch
    {
        490710134=>106043, 490706390=>106044, 490710136=>106045,
        490710138=>106047, 490710139=>106048, _=>0
    };
    private CharRow? CommitMonthlyCashBag(CharRow row,CashShopCatalog.Offer offer,
        int quantity,long now,string paid)
    {
        uint product=MonthlyCashProduct(offer.Item);
        if (product==0 || quantity!=1 || offer.Count!=1 ||
            !CashShopCatalog.TryGet(product,out var catalog) || offer!=catalog ||
            product>=106045 && !GiftCatalog.Contains(offer.Item)) return null;
        var at=DateTimeOffset.FromUnixTimeSeconds(now);
        var month=CashShopMonth(at);
        return CommitService(row,at,current =>
        {
            if (month!=CashShopMonth(DateTimeOffset.UtcNow)) return null;
            var purchases=current.MonthlyCashPurchases is { } old
                ? new Dictionary<long,string>(old) : new Dictionary<long,string>();
            if (purchases.TryGetValue(product,out var prior) &&
                string.CompareOrdinal(prior,month)>=0) return null;
            purchases[product]=month;
            return new ServiceEdit(current with {MonthlyCashPurchases=purchases},paid);
        });
    }

    // 106044 actually gives the permanent 490706390. Do not treat it
    // as the similarly named monthly item 490710135.
    internal static bool MonthlyCashItem(long item) => item is 490710134 or 490710136
        or >=490710138 and <=490710145 or >=490710148 and <=490710153;
    private const string MonthBagKey="cash_item_inventory_month";
    private const string MonthCargoKey="cash_item_cargo_month";
    private static string CashShopMonth(DateTimeOffset at) =>
        at.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).ToString("yyyyMM",CultureInfo.InvariantCulture);
    private static bool EarlierShopMonth(string? stamp) =>
        stamp is { Length: 6 } && string.CompareOrdinal(stamp,CashShopMonth(DateTimeOffset.UtcNow))<0;
    private static bool OldMonthlyBag(JsonElement state) =>
        state.TryGetProperty(MonthBagKey,out var value) && value.ValueKind==JsonValueKind.String &&
        EarlierShopMonth(value.GetString());
    private static bool OldMonthlyCargo(JsonObject state) =>
        state[MonthCargoKey] is JsonValue value && value.TryGetValue<string>(out var stamp) &&
        EarlierShopMonth(stamp);
    private static void SetMonthlyStamp(JsonObject root,string key,bool hasStock)
    {
        if (hasStock) root[key]=CashShopMonth(DateTimeOffset.UtcNow);
        else root.Remove(key);
    }
    private static void CopyMonthlyCargoStamp(JsonObject target,JsonObject source)
    {
        if (source[MonthCargoKey] is JsonValue value) target[MonthCargoKey]=value.DeepClone();
        else target.Remove(MonthCargoKey);
    }
    internal static bool MonthlyMachineCurrent(CharRow row)
    {
        using var document=JsonDocument.Parse(row.StateJson);
        return !OldMonthlyBag(document.RootElement);
    }

    // chn_490710150 / 153: +1000 in 100000, 1800000 ms. Only ordinary
    // attempts use this modifier, never a ticket's own fixed probability.
    private const string AmpSecret="shop_amplification_secret_until";
    private const string ReinforceSecret="shop_reinforcement_secret_until";
    internal static int MonthlyCraftFailure(CharRow row,bool amplification,int failure)
    {
        using var doc=JsonDocument.Parse(row.StateJson);
        if (doc.RootElement.TryGetProperty(amplification ? AmpSecret : ReinforceSecret,out var value) &&
            value.ValueKind==JsonValueKind.Number && value.TryGetInt64(out long until) &&
            until>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) return Math.Max(0,failure-1000);
        return failure;
    }

    internal CharRow? UseMonthlySupply(CharRow row,ushort slot,long item)
    {
        string started=CashShopMonth(DateTimeOffset.UtcNow);
        if (item is not (490710140 or 490710150 or 490710153) ||
            row.Level<1 || !AllowedBagPosition(row,item,slot)) return null;
        var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var inv);
        if (root==null || !MonthlyMachineCurrent(row)) return null;
        if (item==490710140)
        {
            // [levelUpByTable] 1 85 95. Neither the level action nor
            // opening its package should grant or complete any quests.
            ulong exp=TotalExpForLevel(95);
            if (row.Level>85 || GetExp(row)>=exp) return null;
            string next=WithExpAndLevel(WithInventory(root.ToJsonString(),inv),exp,95);
            return started==CashShopMonth(DateTimeOffset.UtcNow) ? CommitCharacterState(row,next,95) : null;
        }
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if ((root["potion_cooldowns"] ??= new JsonObject()) is not JsonObject timers) return null;
        string group=item==490710150 ? "351" : "352";
        if (timers[group]!=null && (timers[group] is not JsonValue stamp ||
            !stamp.TryGetValue<long>(out long until) || until>now)) return null;
        timers[group]=now+1_800_000;
        root[item==490710150 ? ReinforceSecret : AmpSecret]=now+1_800_000;
        string state=WithInventory(root.ToJsonString(),inv);
        return started==CashShopMonth(DateTimeOffset.UtcNow) ? CommitCharacterState(row,state) : null;
    }
}

public sealed partial class GameServer
{
    private async Task UseMonthlySupplyAsync(Stream stream,GameSession s,ushort slot,uint instance,long item)
    {
        var before=s.Selected;
        bool place=item==490710140 ? s.Town==38 && s.Area==1 :
            s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && !IsAnyRaidChannel(s);
        var after=before!=null && place && CurrentPlayer(s) && s.Phase=="Town"
            ? _store.UseMonthlySupply(before,slot,item) : null;
        if (before==null || after==null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"monthly-supply-reject44");
            return;
        }
        ApplyTicketRow(s,after);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);
        ack.Add(0);
        Wire.PutU32(ack,instance);
        Wire.PutU32(ack,(uint)item);
        await SendAsync(stream,s,1,44,ack.ToArray(),"monthly-supply44");
        await SendCraftChangesAsync(stream,s,before);
        if (after.Level!=before.Level)
        {
            await SendAdventureLevelAsync(stream,s);
            await UpdateAdventureProgressAsync(stream,s);
        }
    }
}
