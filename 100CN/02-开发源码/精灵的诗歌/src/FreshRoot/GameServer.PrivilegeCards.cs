#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// etc/dungeonspecialreward.etc 第 4 类，以及四份攻坚表的 privilege_card。
// 中间编号是发奖脚本，只有脚本内容或真正的自选盒可以放进背包。
internal sealed record PrivilegeCard(int Item,int Count,string Name)
{
    internal static PrivilegeCard? From(int source)=>source switch
    {
        490706673=>new(10313056,10,"诺斯匹斯的文书"),
        490706674 or 490706675=>new(10313057,5,"魂灭结晶"),
        490705598 or 490705599=>new(10313058,2,"暗魂水晶"),
        // 第八季 chn_DNF_dundeon 写明的通关总数。部分周常给两份原物品。
        490706670=>new(10313061,30,"暴戾搜捕团的灵魂"),
        490706671=>new(10313061,20,"暴戾搜捕团的灵魂"),
        490706672=>new(10315126,10,"被蚕食的灵魂"),
        490707023=>new(10315595,5,"冥域时空的印痕"),
        490709031=>new(10319615,60,"绝望矿石"),
        490709032=>new(10319615,84,"绝望矿石"),
        490709033=>new(10319615,90,"绝望矿石"),
        490709034=>new(10319615,96,"绝望矿石"),
        490709035=>new(10319615,1,"绝望矿石"),
        490709036=>new(10317419,2,"黑夜残息"),
        490709059=>new(10319615,36,"绝望矿石"),
        490709060=>new(10319615,48,"绝望矿石"),
        490703924=>new(10306750,3,"反物质粒子"),
        490705074=>new(10308559,2,"永恒的黑瞳石"),
        490707025=>new(10316031,2,"紫英花瓣"),
        490709037=>new(490021192,2,"混沌灵念"),
        490708186=>new(490708186,2,"魔界5势力符文自选礼盒"),
        _=>null
    };

    internal static PrivilegeCard? Daily(uint dungeon,int difficulty)=>From(dungeon switch
    {
        100000002 when difficulty is 0 or 1=>490706673,
        100000176 when difficulty is 1 or 2=>490706675,
        100000177 when difficulty is 1 or 2=>490706674,
        100000178 when difficulty is 2 or 3=>490705598,
        100000179 or 100000180 or 100000181 when difficulty is 2 or 3=>490705599,
        9650 when difficulty==1=>490707023,
        _=>0
    });

    internal static int FinalSource(GameSession s,bool oculus,bool crow)=>s.SpecialRunKind switch
    {
        5=>490708186,
        6 when oculus=>s.DungeonId switch
        {
            100000007 or 100002669=>490706670,
            400000389=>490706671,
            100000213=>490706672,
            _=>0
        },
        7 when s.DungeonId is 100000381 or 100000386 or 100002668=>490709036,
        8=>490709037,
        9=>490705074,
        10=>490707025,
        11 when crow && s.BlackCrow is {} run=>run.EntryDungeon switch
        {
            BlackCrowRun.Weekly or BlackCrowRun.Solo when run.RewardStage<=3=>490709031+(int)run.RewardStage,
            >=BlackCrowRun.DailyRuined and <=BlackCrowRun.DailyDespair=>490709035,
            BlackCrowRun.Guide=>490709059,
            BlackCrowRun.Squad=>490709060,
            _=>0
        },
        12=>490703924,
        _=>0
    };
}

public sealed partial class CharStore
{
    // 资格在有次数的最终胜利时确定。翻牌和断线恢复均沿用同一份记录。
    private static PrivilegeCard? RaidPrivilegeAt(JsonObject root,string key) =>
        PrivilegeCard.From(ReadRaidCard(root,key)?.PrivilegeSource??0);

    internal static PrivilegeCard? PendingPrivilege(CharRow row,string key) =>
        row.StateJson.Contains(RaidQueue,StringComparison.Ordinal)
            ? RaidPrivilegeAt(JsonNode.Parse(row.StateJson)!.AsObject(),key) : null;

    internal static IEnumerable<PrivilegeCard> RecoveredPrivileges(CharRow before,CharRow after)
    {
        var root=JsonNode.Parse(before.StateJson)!.AsObject();
        if (root[RaidQueue] is not JsonObject queue) yield break;
        var saved=JsonNode.Parse(after.StateJson)!.AsObject();
        foreach (var (key,_) in queue)
            if (saved[RaidQueue]?[key]==null && saved["dungeon_reward_receipts"]?[key]!=null &&
                RaidPrivilegeAt(root,key) is {} card) yield return card;
    }
}

public sealed partial class GameServer
{
    private async Task PrivilegeRewardNoticeAsync(Stream stream,GameSession s,PrivilegeCard? card,
        CharRow? before=null,CharRow? after=null)
    {
        if (card==null || !CurrentPlayer(s)) return;
        string destination=card.Item==490708186 ? "已放入消耗品栏，下次早 6 点前使用" : "已放入材料栏";
        if (before!=null && after!=null &&
            CharStore.GetInventory(after).Where(i=>i.ItemId==card.Item).Sum(i=>i.Count)-
            CharStore.GetInventory(before).Where(i=>i.ItemId==card.Item).Sum(i=>i.Count)<card.Count)
            destination=s.Selected!.StateJson.Contains(card.Item==10307438 ? CharStore.StoryMailQueue :
                CharStore.WeeklyMailQueue,StringComparison.Ordinal)
                ? "背包不足，已保留待寄送" : "背包不足，已寄到邮箱";
        await ActivityFeedbackAsync(stream,s,$"优享礼遇额外奖励 · {card.Name} ×{card.Count} {destination}");
    }
}
