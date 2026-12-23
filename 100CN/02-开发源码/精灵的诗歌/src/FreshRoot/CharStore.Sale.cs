using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Validate the complete request against one snapshot, then commit slots and gold together.
    public static bool TryPrepareSale(CharRow row, IReadOnlyList<(byte List, ushort Slot, uint Count)> lines,
        out string state, out long total, out string detail)
    {
        state = row.StateJson;
        total = 0;
        detail = "";
        if (lines.Count == 0) return false;
        var bag = GetInventory(row);
        var seen = new HashSet<int>();
        var root = JsonNode.Parse(state)!.AsObject();
        var sold = new List<string>();
        var gold = GetGold(row);
        foreach (var (list, slot, count) in lines)
        {
            if (list != 0 || slot < 3 || count == 0 || !seen.Add(slot) ||
                LockedForCraft(root,slot) || bag.Count(i=>i.Slot==slot)!=1) return false;
            int index = bag.FindIndex(x => x.Slot == slot);
            if (index < 0) return false;
            var item = bag[index];
            // Only the trading system may credit time stones. Also blocks shortcut sales.
            if (item.ItemId == TerraniumCN.Stone || ModCatalog.HiddenCollectionCoin(item.ItemId) ||
                ModCatalog.ProtectedCoinGift(item.ItemId)) return false;
            if (ModCatalog.Coin(item.ItemId)!=null && !AllowedBagPosition(row,item.ItemId,slot)) return false;
            // 灵魂只从原固定格按当前合包价出售，停用后恢复固定格保护。
            int fixedSlot=FixedCubeSlot(item.ItemId);
            int soulPrice=fixedSlot is >=369 and <=373 && slot==fixedSlot
                ? ModCatalog.Data.SoulSales?.GetValueOrDefault(item.ItemId) ?? 0 : 0;
            if (item.Count < count || AdventureRules.Product(item.ItemId) != null ||
                slot is >=9 and <=64 && GetCraftState(row).GetValueOrDefault(slot)?.Fusion!=null ||
                slot is >= 177 and <= 232 ||
                fixedSlot >= 0 && soulPrice<=0 && !LegacyGoldCube(item.ItemId,slot)) return false;
            int category = CategoryRange(item.ItemId).Start;
            if (category == 177) return false;
            bool gear = category == 9;
            // Verified CN100 stackables only. The ore descriptions also give
            // the exact payouts for the 200 per mille rate in pricetable.tbl.
            int unit = soulPrice>0 ? soulPrice : gear ? EquipmentMetadata.SellPrice(item.ItemId) : item.ItemId switch
            {
                // CN100 固定晶块仍在前面的槽位保护中。仅收录本版有明确 [value] 的物品。
                3038 or 3039 or 3040 or 3041 => 500 * 200 / 1000,
                3042 => 400 * 200 / 1000,
                3047 or 3166 or 3167 => 10 * 200 / 1000,
                3175 or 3161 or 3162 or 3163 or 3164 or 10000224 => 5 * 200 / 1000,
                10160931 or 10312870 => 0,
                10159421 => 20_000 * 200 / 1000,
                10159425 => 5_000_000 * 200 / 1000,
                // CN100 STK 10319585..88. Divide first to stay within Int32.
                10319585 => 50_000_000 / 5,
                10319586 => 25_000_000 / 5,
                10319587 => 12_500_000 / 5,
                10319588 => 5_000_000 / 5,
                _ when ModCatalog.Coin(item.ItemId) is {} coin => coin.Sell,
                _ when GiftCatalog.OriginalSellPrice(item.ItemId) is {} original => original,
                _ => 10
            };
            if (unit <= 0 || (gear && count != 1)) return false;
            long credit = (long)unit * count;
            if (credit > int.MaxValue - gold - total) return false;
            total += credit;
            sold.Add($"{slot}:{item.ItemId}x{count}@{unit}");
            if (item.Count > count)
                bag[index] = (slot, item.ItemId, item.Count - count);
            else
            {
                bag.RemoveAt(index);
                if (gear)
                    state = WithoutChangeAbility(WithoutDurability(WithoutUnsealed(state, slot), slot), slot);
            }
        }
        detail = string.Join(",", sold);
        state = WithGold(ForgetMissingCraft(WithInventory(state, bag), bag), gold + (int)total);
        return true;
    }

    internal CharRow CommitSale(CharRow expected, string state) => CommitCharacterState(expected, state);
}
