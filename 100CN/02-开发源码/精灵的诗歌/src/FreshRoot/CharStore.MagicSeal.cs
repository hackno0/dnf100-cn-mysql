#nullable enable
using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    private const int UnsealFeeGold=150;

    internal CharRow? UnsealEquipment(CharRow expected,int slot)
    {
        if (slot<9 || slot>40+GetExpansionExtraSlots(expected) || LockedInBag(expected,slot)) return null;
        var items=GetInventory(expected).Where(p=>p.Slot==slot).ToArray();
        if (items.Length!=1 || items[0].Count!=1 || !SealCatalog.CanUnseal(items[0].ItemId) ||
            !AllowedBagPosition(expected,items[0].ItemId,slot)) return null;
        int gold=GetGold(expected);
        if (gold<UnsealFeeGold) return null;
        // Preserve any old entry, even a malformed one that GetUnsealed would skip.
        var root=JsonNode.Parse(expected.StateJson)!.AsObject();
        if (root["unsealed"] is { } seals && (seals is not JsonObject raw || raw.ContainsKey(slot.ToString()))) return null;
        var seal=SealCatalog.Roll(items[0].ItemId,Random.Shared);
        string next=WithGold(WithUnsealed(expected.StateJson,slot,seal.Count,seal.Ids,seal.W1,seal.W2),gold-UnsealFeeGold);
        var planned=expected with {StateJson=next};
        if (GetGold(planned)!=gold-UnsealFeeGold || !GetUnsealed(planned).TryGetValue(slot,out var stored) ||
            stored.Count!=seal.Count || !stored.Ids.SequenceEqual(seal.Ids) ||
            !stored.W1.SequenceEqual(seal.W1) || !stored.W2.SequenceEqual(seal.W2)) return null;
        return CommitCharacterState(expected,next);
    }
}
