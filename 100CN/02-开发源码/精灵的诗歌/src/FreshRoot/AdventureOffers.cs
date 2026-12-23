#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal sealed record TeamOffer(byte Shop, int Item, int Level, int Price, int Limit);

internal enum TeamCurrency { None, Valor, Glory, Coins, Summon, CompassFragment, Festival }

internal static partial class AdventureRules
{
    // Account-only materials and the point items that credit on acquisition.
    // 10303894 says "guardian" in its explanation, so do not merge it into Glory.
    internal static TeamCurrency Currency(long item) => item switch
    {
        10162919 => TeamCurrency.Valor,
        10303893 => TeamCurrency.Glory,
        10316360 or 10316412 => TeamCurrency.Coins,
        10319277 or 10316892 or 10316385 or 10316361 or 10316410 => TeamCurrency.Summon,
        _ when FestivalMaterials.Shared(item) => TeamCurrency.Festival,
        _ when AradMaterials.IsCompassFragment(item) => TeamCurrency.CompassFragment,
        _ => TeamCurrency.None
    };
}

public sealed partial class CharStore
{
    // Called only for newly granted rewards, never for existing inventory.
    // Keep mailbox receipts and source boxes in the same write as the wallet.
    private CharRow? CommitAdventureRewards(CharRow row, string state,
        IEnumerable<(long Item, long Count)> rewards, IReadOnlyList<GiftCatalog.Reward>? contracts = null)
    {
        lock (_gate)
        {
            var data = AdventureData(row.AccountId);
            foreach (var (item, count) in rewards)
            {
                if (count is <= 0 or > int.MaxValue) return null;
                switch (AdventureRules.Currency(item))
                {
                    case TeamCurrency.Festival:
                        if(!data.Materials.Festival.Change(item,(int)count,out var festival))return null;
                        data=data with { Materials=data.Materials with { Festival=festival } };
                        break;
                    case TeamCurrency.CompassFragment:
                        if(!data.Materials.ChangeFragment((int)item,(int)count,out var shards))return null;
                        data=data with {Materials=shards};
                        break;
                    case TeamCurrency.Summon:
                        if (!data.Materials.Change((int)item, (int)count, out var materials)) return null;
                        data = data with { Materials = materials };
                        break;
                    case TeamCurrency.Valor:
                        var progress = TeamProgress(data, _file.Characters.Where(c => c.AccountId == row.AccountId));
                        if (count > AdventureRules.PointsLimit - progress.Points) return null;
                        data = data with { Settled = progress.PointUnits, Crystals = progress.Points + (int)count };
                        break;
                    case TeamCurrency.Glory:
                        if (count > AdventureRules.GloryLimit - data.Glory) return null;
                        data = data with { Glory = data.Glory + (int)count };
                        break;
                    case TeamCurrency.Coins:
                        if (count > AdventureRules.AdventureCoinLimit - data.Coins) return null;
                        data = data with { Coins = data.Coins + (int)count };
                        break;
                }
            }
            return CommitTeamAndCharacter(row, data, state, row.Level, contracts);
        }
    }

    internal CharRow? BuyAdventureOffer(CharRow row, TeamOffer offer, int quantity,Action<string>? failure=null)
    {
        if (PostgresUp || offer.Shop is not (1 or 3)) return null;
        if (quantity < 1 || quantity > offer.Limit)
        {
            failure?.Invoke($"购买数量无效，这件商品每月限购 {offer.Limit} 件。");
            return null;
        }
        lock (_gate)
        {
            var data = AdventureData(row.AccountId);
            var progress = TeamProgress(data, _file.Characters.Where(c => c.AccountId == row.AccountId));
            int bought = data.Purchases?.GetValueOrDefault(offer.Item) ?? 0;
            int cost = checked(offer.Price * quantity);
            int balance = offer.Shop == 1 ? data.Glory : data.Coins;
            if (!AdventurePurchaseAllowed(progress.Level,offer.Level,bought,offer.Limit,
                quantity,cost,balance,offer.Shop==1 ? "荣耀结晶" : "冒险硬币",failure))
                return null;
            var ledger = data.Purchases == null ? new Dictionary<int,int>() : new(data.Purchases);
            ledger[offer.Item] = bought + quantity;
            var next = offer.Shop == 1
                ? data with { Glory = balance - cost, Purchases = ledger }
                : data with { Coins = balance - cost, Purchases = ledger };

            if (AdventureRules.Currency(offer.Item) == TeamCurrency.Summon)
            {
                if (!data.Materials.Change(offer.Item, quantity, out var materials))
                {
                    failure?.Invoke("冒险宝石已没有足够的存放空间。");
                    return null;
                }
                if (!_file.Characters.Any(c => c.Id == row.Id && c.AccountId == row.AccountId && c.StateJson == row.StateJson))
                    return null;
                SaveAdventureData(row.AccountId, next with { Materials = materials });
                return row;
            }
            var inventory = GetInventory(row);
            if (!PlaceInBag(row, inventory, offer.Item, quantity, out var received) ||
                LockedInBag(row, received.Slot))
            {
                failure?.Invoke("请检查背包对应栏的可用空间和物品锁定状态。");
                return null;
            }
            var state = WriteReceivedItems(row, row.StateJson, inventory);
            return state == null ? null : CommitTeamAndCharacter(row, next, state, row.Level);
        }
    }
}
