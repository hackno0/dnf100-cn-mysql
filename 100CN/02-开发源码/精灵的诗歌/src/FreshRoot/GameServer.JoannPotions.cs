#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public static partial class Packets
{
    internal static int ExperienceDungeonLevel(uint dungeon) =>
        BladeSongDungeons.IsBladeSongDungeon(dungeon) ? BladeSongDungeons.BasisLevel(dungeon) :
            DungeonBasisLevel.GetValueOrDefault(dungeon);
}

public sealed partial class CharStore
{
    internal CharRow? UseJoannPotion(CharRow row,ushort slot,long item)
    {
        if(PostgresUp || !LostLandCN.ExperiencePotion(item) || !LostLandCN.WithinLevel(item,row.Level) ||
            !AllowedBagPosition(row,item,slot)) return null;
        var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var bag);
        if(root==null || WriteReceivedItems(row,root.ToJsonString(),bag) is not {} state) return null;
        return CommitCharacterState(row,state);
    }
}

public sealed partial class GameServer
{
    // The STK sets the character level on consumption. The original string
    // limits the next five bonuses by dungeon level, including after level-up.
    private static bool JoannBonus(GameSession s,int dungeonLevel) =>
        s.JoannPotionClears>0 && LostLandCN.ExperiencePotion(s.JoannPotion) &&
        LostLandCN.WithinLevel(s.JoannPotion,dungeonLevel);

    private async Task UseJoannPotionAsync(Stream stream,GameSession s,ushort slot,uint instance,long item)
    {
        async Task Reject(string reason)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"joann-exp-declined44");
            await ActivityFeedbackAsync(stream,s,reason+"。未扣除药剂。");
        }
        if(!CurrentPlayer(s) || s.Phase!="Town" || s.Selected is not {} row ||
            LostLandCN.Offered(101,(uint)item) is not {} offer)
        { await Reject("请在城镇或赛丽亚房间中使用"); return; }
        if(!LostLandCN.WithinLevel(item,row.Level))
        { await Reject(LostLandCN.LevelHint(item)); return; }
        if(s.JoannReadyAt>Environment.TickCount64)
        { await Reject("经验药剂还在冷却"); return; }
        if(s.JoannPotionClears>0 && LostLandCN.WithinLevel(s.JoannPotion,row.Level))
        { await Reject($"同等级的双倍通关经验还可生效 {s.JoannPotionClears} 次"); return; }
        var saved=_store.UseJoannPotion(row,slot,item);
        if(saved==null)
        { await Reject("请检查药剂是否到期、锁定或已换位置"); return; }
        ApplyTicketRow(s,saved);
        s.JoannPotion=item;
        s.JoannPotionClears=5;
        s.JoannReadyAt=Environment.TickCount64+10000;
        await ConfirmLandItemAsync(stream,s,slot,instance,item);
        await SendQuestInventoryChangesAsync(stream,s,row,saved);
        await ActivityFeedbackAsync(stream,s,$"{offer.Name} · Lv.{offer.Min}～{offer.Max} 地下城通关经验翻倍，共 5 次。切换角色或频道后失效。");
    }

    private Task JoannReceiptAsync(Stream stream,GameSession s) =>
        ActivityTextAsync(stream,s,s.JoannPotionClears>0 ?
            $"本次通关经验已翻倍，乔安药剂还可生效 {s.JoannPotionClears} 次。" :
            "本次通关经验已翻倍，乔安药剂的 5 次效果已用完。");
}
