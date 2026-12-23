#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // ABG / 1365。跟随本版小铁柱已穿武器的 N14 更新，避免向 115 字节的角色资料
    // 写入背包字段。此处不提交锻造操作，不改真实武器和材料，不给角色换武器。
    private const int JewelWeaponKey03=65536+11;
    private sealed record JewelForge03(long Entry,uint Weapon,uint Enchant,byte Stage,byte Original);

    private static uint EquippedWeapon03(CharRow row)
    {
        uint result=0;
        foreach (var (slot,item) in CharStore.GetEquipment(row))
        {
            if (slot!=11) continue;
            if (result!=0 || item==0 || CharStore.WornSlotForEquipment(item)!=11) return 0;
            result=item;
        }
        return result;
    }

    private static bool CanForgeJewel03(CharRow row,uint weapon,
        Dictionary<int,CharStore.CraftState> states)
    {
        if (weapon==0 || WeaponCraftCN.Cost(row,weapon,0,true)<=0) return false;
        if (states.TryGetValue(JewelWeaponKey03,out var gear) && (gear.Item!=weapon ||
            gear.Forge>8 || gear.GrowthUntil!=0 || gear.Type is <0 or >4)) return false;
        return RepairCatalog.MaxDurability((int)weapon)<=0 ||
            CharStore.GetDurability(row).GetValueOrDefault(JewelWeaponKey03,1)>0;
    }

    private static bool CanApplyJewelSet03(CharRow row,int set) =>
        CanWearJewel03(row) && (set!=15 ||
            CanForgeJewel03(row,EquippedWeapon03(row),CharStore.GetCraftState(row)));

    private bool ForgeInBattle03(GameSession s,CharRow row) =>
        row.Id==s.Selected?.Id && row.AccountId==s.Account && CurrentPlayer(s) &&
        s.Phase is ("DungeonSelect" or "Dungeon") && s.DungeonId!=0 && s.DungeonEnteredAt!=default &&
        CurrentElfRing(s) is { Set:15,Effect.Buff:1365 };

    // ProjectCraftPacket 的 states 来自本次反序列化。只对穿戴栏 3 的本件武器生效。
    // 真实 N13 背包、仓库和装备交易均不走这个分支。
    private void ProjectJewelForge03(GameSession s,Dictionary<int,CharStore.CraftState> states)
    {
        if (s.ElfRing?.Set!=15 || s.Selected is not {} row || !ForgeInBattle03(s,row)) return;
        uint weapon=EquippedWeapon03(row);
        if (!CanForgeJewel03(row,weapon,states)) return;
        var original=states.GetValueOrDefault(JewelWeaponKey03)??new CharStore.CraftState(weapon);
        // 若钻石效果也在武器上，重发锻造时一并保留本次战斗的原附魔及钻石效果。
        if (JewelLayerFor03(row) is { Key:JewelWeaponKey03 } layer)
        {
            if (layer.Item!=weapon || original.EnchantCard!=layer.Original ||
                original.EnchantStage!=layer.Stage) return;
            original=original with { EnchantCard=JewelOverlayId03(layer,1) };
        }
        states[JewelWeaponKey03]=original with {Forge=8};
    }

    private async Task RefreshJewelForge03Async(Stream stream,GameSession s,bool entered=false)
    {
        if (s.Selected is not {} row || s.Account!=row.AccountId || !CurrentPlayer(s) ||
            s.Phase is not ("Town" or "Dungeon" or "DungeonSelect")) return;
        var clock=Clock03(s,row.Id);
        if (clock.Forge==null && s.ElfRing?.Set!=15) return;
        var previous=clock.Forge;
        JewelForge03? target=null;
        if (s.Phase!="Town" && ForgeInBattle03(s,row))
        {
            uint active=EquippedWeapon03(row);
            var states=CharStore.GetCraftState(row);
            if (CanForgeJewel03(row,active,states))
            {
                var old=states.GetValueOrDefault(JewelWeaponKey03)??new CharStore.CraftState(active);
                target=new(s.DungeonEnteredAt.UtcTicks,active,old.EnchantCard,old.EnchantStage,old.Forge);
            }
        }
        if (target==previous && (!entered || target==null)) return;
        // 无论切换、到期还是回城，都只发布当下真实穿戴的武器。空位也按原空位更新。
        uint current=target?.Weapon??EquippedWeapon03(row);
        byte[] packet=Packets.WornUpdate14(CharStore.ActorSlotForEquipSlot(11),11,current,
            CharStore.GetUnsealed(row),CharStore.GetDurability(row));
        if (s.Selected!=row || !CurrentPlayer(s)) return;
        await SendAsync(stream,s,0,14,packet,target==null ? "jewel-forge-reset14":"jewel-forge14");
        clock.Forge=target;
    }
}
