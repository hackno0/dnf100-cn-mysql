using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static partial class AradRoster
{
    // CN100 upgrade_separate.etc [anti evil upgrade], rows +1..8, columns rarity 0..7.
    private static ReadOnlySpan<byte> ForgeFame =>
    [
        5,5,7,8,10,5,10,11, 11,11,14,17,20,11,19,21,
        19,19,24,29,35,19,34,37, 21,21,28,33,41,21,38,43,
        27,27,35,42,51,27,48,53, 29,29,38,46,56,29,53,59,
        32,32,42,50,61,32,58,64, 35,35,45,54,66,35,62,69
    ];

    private static int WornCraftFame(int slot,uint item,CharStore.CraftState state,ref bool missing)
    {
        int score=0;
        if (slot!=17 && (state.Upgrade>0 || state.Forge>0))
        {
            int rarity=EquipmentMetadata.Rarity(item);
            if (rarity is <0 or >7) missing=true;
            else
            {
                // Local scaling from upgrade.etc and amplifyupgrade.etc.
                // The coefficient 4 matches the weapon/forge correspondence.
                ReadOnlySpan<int> weights=[100,100,130,156,190,100,180,200];
                int part=slot switch {11=>8,>=12 and <=16=>3,>=18 and <=20=>4,>=21 and <=23=>5,_=>0};
                int rank=state.Upgrade;
                if (RemodelCN.Group(item)!=0 && rank>0)
                {
                    rank=RemodelCN.FameRank(rank);
                    if (rank==0) missing=true;
                }
                if (state.Type is >=0 and <=4 && rank is >=1 and <=31)
                    score=(4*rank*part*weights[rarity]+600)/1200;
                if (state.Upgrade>31 || state.Forge>8) missing=true;
                // Separate upgrade and ordinary upgrade are corresponding ranks.
                // A weapon with both takes the higher contribution just once.
                if (slot==11 && state.Forge is >=1 and <=8)
                    score=Math.Max(score,ForgeFame[(state.Forge-1)*8+rarity]);
            }
        }
        if (state.Emblems is not {Length:>0} stones) return score;
        var catalog=MedalDaphne.Data.Value;
        if (!catalog.Sockets.TryGetValue(EquipmentAdjustments.Part(item),out var holes) ||
            stones.Length!=holes.Length)
        {
            if (stones.Any(id=>id is not (0 or uint.MaxValue))) missing=true;
            return score;
        }
        for(int i=0;i<stones.Length;i++)
        {
            uint id=stones[i];
            if (id is 0 or uint.MaxValue) continue;
            if (catalog.Emblems.TryGetValue(id,out var colors) &&
                (colors.Contains(holes[i]) || colors.Contains("[M socket]")))
                score+=20; // local contribution per occupied, compatible socket
            else missing=true;
        }
        return score;
    }

    private static int WornMedalFame(uint medal,CharStore.CraftState state,ref bool missing)
    {
        if(ModCatalog.HiddenFlag(medal))return 0;
        var catalog=MedalDaphne.Data.Value;
        if (!catalog.Flags.TryGetValue(medal,out bool restricted)) { missing=true; return 0; }
        int value=ModCatalog.Flag(medal)?.Fame ?? LookupGrowthFame(GrowthExplicitFame,medal);
        if (value<0) return 0;
        if (value==0) value=ItemPower(medal);
        if (value==0)
        {
            // 已登记的同档勋章共用同一曲线。停用的作品勋章不计分。
            value=EquipmentMetadata.Rarity(medal) switch {0=>20,1=>40,2=>60,3=>80,6=>100,4=>120,_=>0};
            if (value==0) missing=true;
        }
        if (state==null || state.Item!=medal || string.IsNullOrEmpty(state.Gems)) return value;
        if (state.Gems.Length!=16 || !state.Gems.All(Uri.IsHexDigit)) { missing=true; return value; }
        byte[] installed=Convert.FromHexString(state.Gems);
        var attributes=new HashSet<string>(StringComparer.Ordinal);
        for(int i=0;i<8;i+=2)
        {
            int code=System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(installed.AsSpan(i));
            if (code<=0) continue;
            if (!catalog.Gems.TryGetValue(code+89999,out var gem) ||
                ((restricted || gem.Medals.Length>0) && !gem.Medals.Contains((long)medal)) ||
                gem.Attributes.Any(attributes.Contains)) { missing=true; continue; }
            attributes.UnionWith(gem.Attributes);
            value+=20;
        }
        return value;
    }

    // Local rank values for slotted stones. The book owns the job, skill,
    // family and rarity. The stock inventory shares a list with installed runes.
    private static int WornStoneFame(CharRow row,ref bool missing)
    {
        var talismans=CharStore.GetWornTalismans(row);
        if (talismans.Count==0) return 0;
        var runes=CharStore.GetTalismanItems(row);
        var skills=new HashSet<int>();
        int value=0;
        foreach(var stone in talismans.Where(t=>t.Slot is >=34 and <=36).DistinctBy(t=>t.Slot))
        {
            if (RuneBook.Find(stone.Item) is not {Family:>0} entry || !entry.CanWear(row) ||
                stone.Sockets is not {Length:3} || stone.Sockets.Any(c=>c is <1 or >5) ||
                stone.Sockets.Distinct().Count()!=3 || !skills.Add(entry.Skill))
            {
                missing=true;
                continue;
            }
            value+=entry.Rarity switch {0=>40,1=>60,2=>80,3=>120,_=>185};
            int first=320+3*(stone.Slot-34);
            var used=new HashSet<(int Skill,int Camp)>();
            foreach(var rune in runes.Where(t=>t.Slot>=first && t.Slot<first+3).DistinctBy(t=>t.Slot))
            {
                if (RuneBook.Find(rune.Item) is not {Family:0} info || !info.CanWear(row) ||
                    !used.Add((info.Skill,info.Camp))) { missing=true; continue; }
                value+=6*Math.Clamp(info.Rarity+1,1,4);
            }
        }
        return value;
    }
}
