#nullable enable
namespace FreshRoot;

// CN100 [stack in account common item inventory]. These materials
// share the native account view, but never pay for adventure summons.
internal readonly record struct FestivalMaterials(
    int Leaves, int Opal, int Emerald, int Topaz, int Sapphire, int Ruby,
    int Amethyst, int Diamond, int DanjinCoin,
    int PixelPieces=0, int AnniversarySeals=0, int ChaosSeals=0,
    int PandaCoin=0, int BambooCoin=0, int JarFragment=0, int SanctuaryMark=0, int DestinyOwned=0,
    int WorldTreeFruit=0,int NeoEssence=0,int NeoFragments=0)
{
    internal static readonly int[] Ids = [
        490025698, 490025741, 490025742, 490025743, 490025744,
        490025745, 490025746, 490025758, 490026073, 490020712, 490022037, 490023498,
        490026238, 490026239, 490026290, 490026303,
        490023189, 490023190, 490023191, 490023192, 490023193, 490023194,
        490023195, 490023196, 490023197, 490023198, 490023199, 490023200,
        490023201, 490023202, 490023203, 490023204, 490023205, 490023206,
        490023207, 490023208, 490023209, 490023210, 490023211, 490023212,
        ForestFestival.Fruit, NeoDimensionCN.Essence, NeoDimensionCN.Fragment
    ];
    internal static bool Shared(long id) =>
        id is 490025698 or >=490025741 and <=490025746 or 490025758 or 490026073
        or 490020712 or 490022037 or 490023498 or 490026238 or 490026239 or 490026290 or 490026303 or ForestFestival.Fruit ||
        DestinyRelics.Token(id) || NeoDimensionCN.Currency(id);

    internal int Count(long id) => id switch
    {
        490025698 => Leaves, 490025741 => Opal, 490025742 => Emerald,
        490025743 => Topaz, 490025744 => Sapphire, 490025745 => Ruby,
        490025746 => Amethyst, 490025758 => Diamond, 490026073 => DanjinCoin,
        490020712 => PixelPieces, 490022037 => AnniversarySeals, 490023498 => ChaosSeals,
        490026238 => PandaCoin, 490026239 => BambooCoin,
        490026290 => JarFragment, 490026303 => SanctuaryMark,
        ForestFestival.Fruit => WorldTreeFruit,
        NeoDimensionCN.Essence => NeoEssence,
        NeoDimensionCN.Fragment => NeoFragments,
        _ when DestinyRelics.Token(id) => (DestinyOwned&DestinyRelics.Flag(id))==0 ? 0 : 1,
        _ => 0
    };

    internal static bool IsSpend(FestivalMaterials before,FestivalMaterials after)
    {
        if (before==after || before.DestinyOwned!=after.DestinyOwned) return false;
        foreach (int id in Ids)
            if (after.Count(id)<0 || after.Count(id)>before.Count(id)) return false;
        return true;
    }

    internal bool Change(long id,int delta,out FestivalMaterials result)
    {
        result=this;
        int held=Count(id);
        long change=(long)held+delta;
        if (!Shared(id) || held<0 || change is <0 or >int.MaxValue) return false;
        if (DestinyRelics.Token(id))
        {
            if (change>1) return false;
            int flag=DestinyRelics.Flag(id);
            result=this with { DestinyOwned=change==0 ? DestinyOwned&~flag : DestinyOwned|flag };
            return true;
        }
        int value=(int)change;
        result=id switch
        {
            490025698 => this with { Leaves=value },
            490025741 => this with { Opal=value },
            490025742 => this with { Emerald=value },
            490025743 => this with { Topaz=value },
            490025744 => this with { Sapphire=value },
            490025745 => this with { Ruby=value },
            490025746 => this with { Amethyst=value },
            490025758 => this with { Diamond=value },
            490020712 => this with { PixelPieces=value },
            490022037 => this with { AnniversarySeals=value },
            490023498 => this with { ChaosSeals=value },
            490026073 => this with { DanjinCoin=value },
            490026238 => this with { PandaCoin=value },
            490026239 => this with { BambooCoin=value },
            490026290 => this with { JarFragment=value },
            490026303 => this with { SanctuaryMark=value },
            ForestFestival.Fruit => this with { WorldTreeFruit=value },
            NeoDimensionCN.Essence => this with { NeoEssence=value },
            NeoDimensionCN.Fragment => this with { NeoFragments=value },
            _ => this
        };
        return true;
    }
}
