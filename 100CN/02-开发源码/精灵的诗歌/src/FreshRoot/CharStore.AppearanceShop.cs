#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // FIX-0014. (r)cerashop.etc, [item etc]. The 45 staged CN cash
    // products add eight slots each. The older generic +7 token is a
    // separate item; never silently convert it to a staged cash product.
    internal static int AvatarExpansionTarget(long item) => item switch
    {
        >= 2683901 and <= 2683915 => (int)item - 2683900,
        >= 490701718 and <= 490701722 => (int)item - 490701702,
        >= 490702640 and <= 490702664 => (int)item - 490702619,
        _ => 0
    };

    private static int AvatarExpansionStage(JsonObject root)
    {
        int stage = 0;
        if (root.TryGetPropertyValue("avatar_expansion_stage",out var field) &&
            (field is not JsonValue num || !num.TryGetValue(out stage) || stage is < 0 or > 45))
            return -1;
        // The old server issued slots 0..201 even for unexpanded bags.
        // Preserve the smallest complete 8-position row that includes
        // each occupied legacy position. Ignore empty or malformed entries.
        if (stage < 11 && root["avatar_inventory"] is JsonArray bag)
        {
            foreach (var entry in bag)
            {
                if (entry is not JsonArray line || line.Count < 6 ||
                    line[0] is not JsonValue pos || !pos.TryGetValue<int>(out int slot) ||
                    slot is <= AvatarBagLast or > 201 ||
                    line[1] is not JsonValue id || !id.TryGetValue<long>(out long item) || item <= 0 ||
                    line[2] is not JsonValue time || !time.TryGetValue<int>(out int period) || period is < 1 or > 3 ||
                    line[4] is not JsonValue count || !count.TryGetValue<long>(out long amount) || amount <= 0)
                    continue;
                stage = Math.Max(stage,(slot - AvatarBagLast + 7) / 8);
            }
        }
        return stage;
    }

    private static string PersistAvatarCapacity(string state, int last)
    {
        if (last <= AvatarBagLast) return state;
        var root = JsonNode.Parse(state)!.AsObject();
        root["avatar_expansion_stage"] = (last - AvatarBagLast) / 8;
        return root.ToJsonString();
    }

    internal static ushort AvatarExtraSlots(CharRow row)
    {
        if (JsonNode.Parse(row.StateJson) is not JsonObject root) return 0;
        return (ushort)(Math.Max(0, AvatarExpansionStage(root)) * 8);
    }

    internal static int LastAvatarSlot(CharRow row) => AvatarBagLast + AvatarExtraSlots(row);

    private static bool AdvanceAvatarBag(JsonObject root, long item)
    {
        int target = AvatarExpansionTarget(item);
        if (target <= 0 || AvatarExpansionStage(root) != target - 1) return false;
        root["avatar_expansion_stage"] = target;
        return true;
    }

    // Also accept the real coupons that older builds delivered into the
    // normal bag. Do not charge again or consume one for the wrong stage.
    internal CharRow? RedeemAvatarExpansion(CharRow row, ushort slot, long item)
    {
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (!AllowedBagPosition(row, item, slot) || LockedForCraft(root, slot) ||
            !AdvanceAvatarBag(root, item)) return null;
        var inv = GetInventory(row);
        if (!ConsumeCraft(inv,slot,item,1)) return null;
        if (!inv.Exists(i => i.Slot == slot) && !ClearBagPosition(root,row,slot,false)) return null;
        var state = WriteReceivedItems(row, root.ToJsonString(), inv);
        return state == null ? null : CommitCharacterState(row, state);
    }

    internal CharRow? PurchaseAvatarExpansion(CharRow row, CashShopCatalog.Offer offer)
    {
        var planned=PlanAvatarExpansion(row,offer);
        return planned==null?null:CommitCharacterState(row,planned.StateJson);
    }
    private static CharRow? PlanAvatarExpansion(CharRow row,CashShopCatalog.Offer offer)
    {
        int cera = GetCera(row);
        if (offer.Count != 1 || offer.Cera != 1980 || cera < offer.Cera) return null;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (!AdvanceAvatarBag(root, offer.Item)) return null;
        int balance = cera - (int)offer.Cera;
        string paid = WithCera(root.ToJsonString(), balance);
        if (GetCera(row with { StateJson = paid }) != balance) return null;
        return row with {StateJson=paid};
    }

    // [visual] rows, (r)cerashop.etc 346..387. The duration belongs to
    // the product, not to the template. Fifteen styles have two offers.
    internal static int NameTagDays(uint sale) => sale switch
    {
        >=100615 and <=100619 or 100772 or 100773 or 100884 or 100886 or 100903 or 100905 or
            101057 or 101059 or 101103 or 101105 => 7,
        >=100620 and <=100624 or 100774 or 100775 or 100885 or 100887 or 100904 or 100906 or
            101058 or 101060 or 101104 or 101106 or >=101403 and <=101406 or
            >=102057 and <=102060 or >=102238 and <=102241 => 30,
        _ => 0
    };

    internal static bool NameTagCard(long item) => item is >=2681313 and <=2681321 or
        2747068 or 2747069 or 2747131 or 2747132 or 2747330 or 2747331 or
        >=2747543 and <=2747546 or >=2747693 and <=2747696 or >=100330498 and <=100330501;

    private static bool ReadNameTag(JsonObject root,out uint item,out uint until)
    {
        item = until = 0;
        if (!root.TryGetPropertyValue("name_tag",out var tag)) return true;
        return tag is JsonObject data && data["item"] is JsonValue id && id.TryGetValue(out item) &&
            NameTagCard(item) && data["until"] is JsonValue end && end.TryGetValue(out until);
    }

    internal static (uint Item,uint Until) CurrentNameTag(CharRow? row)
    {
        if (row == null || JsonNode.Parse(row.StateJson) is not JsonObject root ||
            !ReadNameTag(root,out var item,out var until) || until <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            return default;
        return (item,until);
    }

    internal CharRow? PurchaseNameTag(CharRow row, uint sale, CashShopCatalog.Offer offer,int count)
    {
        var planned=PlanNameTag(row,sale,offer,count,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return planned==null?null:CommitCharacterState(row,planned.StateJson);
    }
    private static CharRow? PlanNameTag(CharRow row,uint sale,CashShopCatalog.Offer offer,int count,long now)
    {
        int days = NameTagDays(sale);
        int cera = GetCera(row);
        if (days == 0 || !NameTagCard(offer.Item) || offer.Count != 1 ||
            count is < 1 or > 32 || offer.Cera != (days == 7 ? 300 : 600) ||
            cera < offer.Cera * count) return null;
        var root = JsonNode.Parse(row.StateJson)!.AsObject();
        if (!ReadNameTag(root,out uint previous,out uint until)) return null;
        long start = previous == offer.Item && until > now ? until : now;
        long end = start + 86400L * days * count;
        if (end > uint.MaxValue) return null;
        root["name_tag"] = new JsonObject { ["item"] = (uint)offer.Item, ["until"] = (uint)end };
        int balance = cera - (int)(offer.Cera * count);
        string paid = WithCera(root.ToJsonString(),balance);
        var planned = row with { StateJson = paid };
        if (GetCera(planned) != balance || CurrentNameTag(planned) != ((uint)offer.Item,(uint)end)) return null;
        return planned;
    }
}

public sealed partial class GameServer
{
    private async Task<bool> BuyAppearanceAsync(Stream stream, GameSession s, uint sale, int count,
        CashShopCatalog.Offer offer)
    {
        bool expand = CharStore.AvatarExpansionTarget(offer.Item) > 0;
        if (!expand && CharStore.NameTagDays(sale) == 0) return false;
        CharRow? bought = null;
        if (CurrentPlayer(s) && s.Selected is { } row && s.Phase == "Town")
        {
            if (!expand) bought = _store.PurchaseNameTag(row,sale,offer,count);
            else if (count == 1) bought = _store.PurchaseAvatarExpansion(row,offer);
        }
        if (bought == null)
        {
            byte error = s.Selected != null && CharStore.GetCera(s.Selected) < offer.Cera*count ? (byte)11 : (byte)20;
            await SendAsync(stream,s,1,64,Packets.CashShopRejected(error,sale),"appearance-rejected64");
            return true;
        }
        ApplyTicketRow(s,bought);
        int quantity = count == 1 ? 0 : count;
        await SendAsync(stream,s,1,64,Packets.CashShopPurchased(sale,quantity,quantity),"appearance-bought64");
        await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(bought)),"appearance-wallet53");
        if (expand) await SendAvatarInventoryAsync(stream,s);
        else
        {
            await SendAsync(stream,s,0,2,UserInfo637For(s,2),"name-tag-scene");
            await SendAsync(stream,s,0,2,TownUserInfo549For(s),"name-tag-actor");
            await NotifyBeastPeersAsync(s);
        }
        return true;
    }

    private async Task RedeemAvatarExpansionAsync(Stream stream, GameSession s, ushort slot, uint instance, long item, long count)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || s.Selected is not { } row ||
            _store.RedeemAvatarExpansion(row,slot,item) is not { } changed)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"avatar-expansion-rejected44");
            return;
        }
        ApplyTicketRow(s,changed);
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack,slot);
        ack.Add(0);
        Wire.PutU32(ack,instance);
        Wire.PutU32(ack,(uint)item);
        await SendAsync(stream,s,1,44,ack.ToArray(),"avatar-expanded44");
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,count>1?item:uint.MaxValue,count-1),
            "avatar-expansion-coupon14");
        await SendAvatarInventoryAsync(stream,s);
    }
}
