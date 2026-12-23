#nullable enable annotations
using System;
using System.Linq;

namespace FreshRoot;

// 本版 equipment 原件的 [change ability type] 和 [change ability info]。
// 109 件永久史诗与 24 件永恒系列，另有 108 件通过材质引用同一属性。
internal static class PurgatoryOptions
{
    internal enum Family { Weapon, Armor, Eternal }
    internal sealed record Rule(Family Type,string Part)
    {
        private int[] Chance => Type switch
        {
            Family.Weapon => Weapon,
            Family.Armor => Armor,
            _ => Eternal
        };

        internal bool Valid(uint option) =>
            option>0 && option<=(Type==Family.Eternal ? 25 : Chance.Length);

        internal byte Master(uint option)
        {
            if (!Valid(option)) return 0;
            uint highest=Type==Family.Eternal ? 25u : (option+3u)/4u*4u;
            return highest==option ? (byte)0 : (byte)highest;
        }

        internal bool CanReplace(uint old,byte selected) =>
            Type!=Family.Eternal && Valid(old) && Valid(selected) &&
            old!=selected && old%4==selected%4;

        internal byte Roll()
        {
            var weights=Chance;
            int roll=Random.Shared.Next(weights.Sum());
            for (int index=0;index<weights.Length;index++)
                if ((roll-=weights[index])<0) return (byte)(index+1);
            throw new InvalidOperationException();
        }
    }

    internal static Rule? Find(long item) => RemodelCN.AbilitySource(item) switch
    {
        104010639 or 104010640 => new(Family.Weapon,"automatic"),
        108040562 or 108040563 => new(Family.Weapon,"axe"),
        114020187 or 114020188 => new(Family.Weapon,"beamspear"),
        101040587 or 101040588 => new(Family.Weapon,"beamsword"),
        104040650 or 104040651 => new(Family.Weapon,"bowgun"),
        102030575 or 102030576 => new(Family.Weapon,"boxglove"),
        106040579 or 106040580 => new(Family.Weapon,"broom"),
        109040373 or 109040374 => new(Family.Weapon,"chakraweapon"),
        102020583 or 102020584 => new(Family.Weapon,"claw"),
        101020806 or 101020807 => new(Family.Weapon,"club"),
        116030220 or 116030221 => new(Family.Weapon,"coreswd"),
        108000599 or 108000600 => new(Family.Weapon,"cross"),
        109000565 or 109000566 => new(Family.Weapon,"dagger"),
        102010681 or 102010682 => new(Family.Weapon,"gauntlet"),
        114010285 or 114010286 => new(Family.Weapon,"halberd"),
        104030639 or 104030640 => new(Family.Weapon,"hcannon"),
        101030890 or 101030891 => new(Family.Weapon,"hsword"),
        114030187 or 114030188 => new(Family.Weapon,"javelin"),
        101011025 or 101011026 => new(Family.Weapon,"katana"),
        102000626 or 102000627 => new(Family.Weapon,"knuckle"),
        116000206 or 116000207 => new(Family.Weapon,"lblade"),
        116020182 or 116020183 => new(Family.Weapon,"mswd"),
        104020626 or 104020627 => new(Family.Weapon,"musket"),
        100100783 or 100100792 or 100100793 or 100100794 or 100110742 or 100110745 => new(Family.Armor,"pants"),
        100110746 or 100110747 or 100120689 or 100120694 or 100120695 or 100120696 => new(Family.Armor,"pants"),
        100130702 or 100130709 or 100130710 or 100130711 or 100140528 or 100140529 => new(Family.Armor,"pants"),
        100140530 => new(Family.Armor,"pants"),
        114000304 or 114000305 => new(Family.Weapon,"pike"),
        106010631 or 106010632 => new(Family.Weapon,"pole"),
        104000656 or 104000657 => new(Family.Weapon,"revolver"),
        100322713 or 100322714 or 100322715 or 100322716 or 100322717 or 100322718 => new(Family.Armor,"ring"),
        100322719 or 100322720 => new(Family.Armor,"ring"),
        106020675 or 106020676 => new(Family.Weapon,"rod"),
        108010588 or 108010589 => new(Family.Weapon,"rosary"),
        116010180 or 116010181 => new(Family.Weapon,"sblade"),
        108030612 or 108030613 => new(Family.Weapon,"scythe"),
        106000606 or 106000607 => new(Family.Weapon,"spear"),
        101000860 or 101000861 => new(Family.Weapon,"ssword"),
        106030707 or 106030708 => new(Family.Weapon,"staff"),
        100345240 or 100345241 or 100345242 or 100345243 or 100345244 or 100345245 => new(Family.Armor,"support"),
        100345246 or 100345247 => new(Family.Armor,"support"),
        102040638 or 102040639 => new(Family.Weapon,"tonfa"),
        108020498 or 108020499 => new(Family.Weapon,"totem"),
        109010517 or 109010518 => new(Family.Weapon,"twinsword"),
        109030492 or 109030493 => new(Family.Weapon,"wand"),
        100100908 or 100110864 or 100120799 or 100120801 or 100130813 or 100130817 => new(Family.Eternal,"pants"),
        100140615 or 100140619 => new(Family.Eternal,"pants"),
        100323033 or 100323034 or 100323035 or 100323036 or 100323037 or 100323038 => new(Family.Eternal,"ring"),
        100323039 or 100323040 => new(Family.Eternal,"ring"),
        100345559 or 100345560 or 100345561 or 100345562 or 100345563 or 100345564 => new(Family.Eternal,"support"),
        100345565 or 100345566 => new(Family.Eternal,"support"),
        _ => null
    };

    // etc/changeability/changeability.etc [max ability material item].
    internal static bool Blessing(long item) => item is 490023505 or 490709415 or 490709590 or 490710371 or 490710935;

    // Positive [option] weights in option ID order. Default attributes and
    // Eternal option 25 have zero random weight and are never drawn here.
    private static readonly int[] Weapon = {
        53833,25000,2500,2000,53833,25000,2500,2000,
        53833,25000,2500,2000,53833,25000,2500,2000,
        53834,25000,2500,2000,53834,25000,2500,2000,
        53833,25000,2500,2000,53833,25000,2500,2000,
        53833,25000,2500,2000,53833,25000,2500,2000,
        53834,25000,2500,2000,53834,25000,2500,2000
    };
    private static readonly int[] Armor = {
        107666,50000,5000,4000,107666,50000,5000,4000,
        107667,50000,5000,4000,107667,50000,5000,4000,
        107667,50000,5000,4000,107667,50000,5000,4000
    };
    private static readonly int[] Eternal = {
        107666,107666,107667,107667,107667,107667,50000,50000,
        50000,50000,50000,50000,5000,5000,5000,5000,
        5000,5000,4000,4000,4000,4000,4000,4000
    };
}
