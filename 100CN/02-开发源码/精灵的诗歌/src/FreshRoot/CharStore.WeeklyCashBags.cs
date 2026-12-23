#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // FIX-0014: (r)cerashop.etc [buy restrict item] rows 325..329,
    // type 101, per-account. The reset is Monday 06:00 Beijing.
    private static bool WeeklyCashBag(long item) => item is >=490710156 and <=490710160;

    private CharRow? CommitWeeklyCashBag(CharRow row, CashShopCatalog.Offer offer,
        int quantity, long now, string paid)
    {
        if (!WeeklyCashBag(offer.Item) || offer.Count!=1 || quantity<1 ||
            !GiftCatalog.Contains(offer.Item)) return null;
        uint product=(uint)(106051+offer.Item-490710156);
        if (!CashShopCatalog.TryGet(product,out var catalog) || offer!=catalog) return null;
        int limit=product<=106052 ? 2 : 1;
        if (quantity>limit) return null;
        var at=DateTimeOffset.FromUnixTimeSeconds(now);
        string week=ShopWeek(at);
        // Apply the already planned inventory and currency only while the
        // same character revision and the account's weekly limit are held.
        return CommitService(row,at,current =>
        {
            if (week!=ShopWeek(DateTimeOffset.UtcNow) ||
                string.CompareOrdinal(current.WeeklyBagWeek,week)>0) return null;
            var counts=current.WeeklyBagWeek==week && current.WeeklyBags is { } old
                ? new Dictionary<long,int>(old) : new Dictionary<long,int>();
            int bought=counts.GetValueOrDefault(offer.Item);
            if (bought<0 || bought>limit-quantity) return null;
            counts[offer.Item]=bought+quantity;
            return new ServiceEdit(current with { WeeklyBagWeek=week, WeeklyBags=counts },paid);
        });
    }

    // [weekly delete item] 1, independent from Thursday items. The
    // 30-day avatar combiner and permanent rewards have separate rules.
    internal static bool MondayCashItem(long item) =>
        item is >=490710156 and <=490710162 or >=490710173 and <=490710177;
    private const string MondayBagWeek="monday_shop_inventory_week";
    private const string MondayCargoWeek="monday_shop_cargo_week";

    private static bool PastShopMonday(string? stamp) =>
        DateTime.TryParseExact(stamp,"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var start) &&
        start.DayOfWeek==DayOfWeek.Monday && string.CompareOrdinal(stamp,ShopWeek(DateTimeOffset.UtcNow))<0;

    private static bool OldMondayBag(JsonElement state) =>
        state.TryGetProperty(MondayBagWeek,out var value) &&
        value.ValueKind==JsonValueKind.String && PastShopMonday(value.GetString());

    private static bool OldMondayCargo(JsonObject state) =>
        state[MondayCargoWeek] is JsonValue value && value.TryGetValue<string>(out var stamp) &&
        PastShopMonday(stamp);

    private static void SetMondayWeek(JsonObject root,string key,bool hasStock)
    {
        if (hasStock) root[key]=ShopWeek(DateTimeOffset.UtcNow);
        else root.Remove(key);
    }

    private static void CopyMondayCargoWeek(JsonObject target,JsonObject source)
    {
        if (source[MondayCargoWeek] is JsonValue value) target[MondayCargoWeek]=value.DeepClone();
        else target.Remove(MondayCargoWeek);
    }
}
