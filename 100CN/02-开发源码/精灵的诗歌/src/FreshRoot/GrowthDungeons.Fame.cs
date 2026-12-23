using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static partial class AradRoster
{
    // CN100 etc/famevalueinfo.etc. Only equipment currently worn by this character counts.
    // Do not apply the mercenary, character-level or avatar constants from Arad adventure.
    internal static int GrowthFame(CharRow row) => GrowthFame(row,out _);

    internal static int GrowthFame(CharRow row,out bool missing)
    {
        missing=false;
        int value = 0;
        var gear = CharStore.GetEquipment(row);
        var equipped = gear
            .Where(e => e.EquipSlot is >= 11 and <= 23 && e.ItemId > 0)
            .DistinctBy(e => e.EquipSlot).ToArray();
        var changes = CharStore.GetChangeAbility(row);
        var craft = CharStore.GetCraftState(row);
        value+=AmalgamationCN.Fame(equipped,craft);
        foreach (var (slot, item) in equipped)
        {
            // A title which references [fame table] has one value, not two.
            int title = slot == 17 ? LookupGrowthFame(GrowthTitleFame, item) : 0;
            int direct = LookupGrowthFame(GrowthExplicitFame, item);
            if (direct < 0) continue; // [fame value exclusion]
            int basis = direct > 0 ? direct : title > 0 ? title : ItemPower(item);
            int extra=LookupGrowthFame(GrowthExtraFame,item);
            if (basis==0 && extra==0) missing=true;
            value += Math.Max(0, basis + extra);
            if (craft.TryGetValue(65536 + slot, out var entry) && entry.Item == item)
            {
                int card=GrowthCardValue(entry.EnchantCard,entry.EnchantStage,slot==17?17:0);
                if (card==0 && ModCatalog.ShowCard(entry.EnchantCard)) missing=true;
                value+=card+WornCraftFame(slot,item,entry,ref missing);
            }
            if (RemodelCN.DefaultLight(item)!=0)
            {
                var current=changes.GetValueOrDefault(65536+slot);
                if (current==null || current.Item!=item || !RemodelCN.ValidLight(current.Packed))
                    missing=true;
                else value+=RemodelCN.LightFame(current.Packed,entry?.Item==item ? entry.Upgrade : 0);
                continue;
            }
            if (slot is not (11 or 15 or 18 or 23) ||
                !changes.TryGetValue(65536 + slot, out var change) || change.Item != item ||
                EquipmentMetadata.Level(item) != 100 || EquipmentMetadata.Rarity(item) != 4)
                continue;
            // [spring festival synergy] groups six options per tier.
            // The master option 25 belongs to the last tier too.
            if (PurgatoryOptions.Find(item) is not {} rule || !rule.Valid(change.Packed))
            {
                if (change.Packed!=0) missing=true;
                continue;
            }
            if (rule.Type==PurgatoryOptions.Family.Eternal)
                value += change.Packed switch { <= 6 => 69, <= 12 => 83, <= 18 => 98, _ => 116 };
            else if ((slot==11)==(rule.Type==PurgatoryOptions.Family.Weapon))
                value += ((change.Packed-1)%4) switch { 0=>69, 1=>83, 2=>98, _=>116 };
            else missing=true;
        }
        if (PetProgress.Equipped(row) is { Item: > 0 } pet)
        {
            int petFame=LookupGrowthFame(GrowthPetFame,pet.Item);
            if (petFame==0) missing=true;
            value += petFame;
            value += PetArtifacts.Active(row,PetInventory.Read(row)).Sum(rule=>rule.Fame);
            int enchant=GrowthCardValue(pet.EnchantCard, pet.EnchantStage, 26);
            if (enchant==0 && pet.EnchantCard!=0) missing=true;
            value+=enchant;
        }
        // A second aura in the appearance-only slot 24 adds no stats.
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var wornAvatars=CharStore.GetWornAvatars(row);
        foreach(var part in gear.Where(e=>e.EquipSlot is >=0 and <=10 && e.ItemId>0).DistinctBy(e=>e.EquipSlot))
        {
            var avatar=wornAvatars.FirstOrDefault(a=>a.Slot==part.EquipSlot && a.ItemId==part.ItemId);
            if (avatar.ItemId==0) { missing=true; continue; }
            if (Packets.AvatarExpiry(avatar.Period,avatar.PurchasedAt,now).AvatarValue==uint.MaxValue) continue;
            int points=LookupGrowthFame(GrowthAvatarFame,part.ItemId);
            if (points==0 && part.EquipSlot<=7)
            {
                // 作品装扮沿用本服原生同档曲线。只补名望，不扩大合成和分解白名单。
                int grade=GiftCatalog.CollectionGrade(part.ItemId);
                if(grade>0 && (CharStore.AvatarWornSlot(part.ItemId)!=part.EquipSlot ||
                    !AvatarOptionRules.CanWear(row,part.ItemId,avatar.Ability)))grade=0;
                if(grade==0 && AvatarCraftCatalog.Find(row.Job,part.ItemId) is {} rule && rule.Part==part.EquipSlot)
                    grade=rule.Grade;
                points=grade switch {1=>30,2=>45,3=>88,4=>116,_=>0};
            }
            if (points==0 && part.EquipSlot==8 && CharStore.AvatarWornSlot(avatar.ItemId)==8)
                points=30; // skin, local common-avatar floor
            if (points==0) missing=true;
            value+=points;
        }
        value+=WornStoneFame(row,ref missing);
        var medal=gear.FirstOrDefault(e=>e.EquipSlot==32).ItemId;
        if (medal>0) value+=WornMedalFame(medal,craft.GetValueOrDefault(65536+32),ref missing);
        var offhand=gear.FirstOrDefault(e=>e.EquipSlot==CharStore.OffHandSlot).ItemId;
        if (offhand>0 && CharStore.CanUseOffHand(row,offhand))
        {
            int secondary=ItemPower(offhand);
            if (secondary==0) missing=true;
            else value+=(secondary+5)/10; // local 10% secondary weapon contribution
        }
        var wornJades=JadeInventory.Read(row).Where(j=>j.Slot==200).Take(2).ToArray();
        if (wornJades.Length>0)
        {
            var jade=wornJades[0];
            if (wornJades.Length==1 && jade.Raw is {Length:153} && jade.Raw[13]==0 &&
                BitConverter.ToUInt32(jade.Raw,2)==jade.ItemId &&
                MiangCatalog.Current.FindOdd(jade.ItemId) is {Real:true} odd &&
                MiangCatalog.Current.CompleteOdd(jade.Raw))
                value+=20*MiangCatalog.RarityRank(odd.Rarity);
            else missing=true;
        }

        // [add equiped value] gives 58 for each matched link in the same set:
        // pants -> ring, ring -> support, support -> pants. Count each link once.
        var worn = equipped.Select(e => e.ItemId).ToHashSet();
        foreach (var (ring, support, pants) in GrowthSetLinks)
        {
            bool a = pants.Any(worn.Contains), b = worn.Contains(ring), c = worn.Contains(support);
            if (a && b) value += 58;
            if (b && c) value += 58;
            if (c && a) value += 58;
        }
        return value;
    }

    private static int GrowthCardValue(uint id, byte stage, int slot)
        => GrowthCardFame.TryGetValue(id, out var rule) && rule.Slot == slot && stage < rule.Values.Length
            ? rule.Values[stage]
            : stage==0 && ModCatalog.Data.CardFame.TryGetValue(id,out int fame) &&
              ModCatalog.Data.Beads.Values.Any(x=>x.Card==id && ((x.Parts==(1<<17))?17:0)==slot) ? fame : 0;

    private static int LookupGrowthFame(ReadOnlySpan<int> source, uint item)
    {
        int left = 0, right = source.Length / 3 - 1;
        while (left <= right)
        {
            int middle = left + (right - left) / 2;
            int index = middle * 3;
            if (item < source[index]) right = middle - 1;
            else if (item > source[index + 1]) left = middle + 1;
            else return source[index + 2];
        }
        return 0;
    }

    private static readonly (uint Ring, uint Support, uint[] Pants)[] GrowthSetLinks =
    [
        (100322828, 100345354, [100120733, 100130754, 100100848, 100140565, 100110797]),
        (100322827, 100345353, [100140566, 100100849, 100120739, 100130753, 100110791]),
        (100322829, 100345355, [100140567, 100100850, 100120740, 100130747, 100110798]),
        (100322826, 100345352, [100140564, 100100843, 100120738, 100130752, 100110796]),
        (100322830, 100345356, [100140559, 100100851, 100120741, 100130755, 100110799])
    ];
}
