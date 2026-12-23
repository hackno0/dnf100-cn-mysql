using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task FinishRegularQuestAsync(Stream stream, GameSession s, ushort id, ushort choice)
    {
        var before = s.Selected;
        if (AeternaStory.Episode(id) && (!CurrentPlayer(s) || before.Level<100 ||
            !QuestCatalog.RequirementsMet(before,id) || (id==AeternaStory.Descent && !AeternaStory.AtHarbor(s))))
        {
            await SendAsync(stream,s,1,34,Packets.Fail(7),"aeterna-quest-rejected34");
            if (id==AeternaStory.Descent && CurrentPlayer(s) && !AeternaStory.AtHarbor(s))
                await ActivityFeedbackAsync(stream,s,"巨龙的秘宝 · 请回到永恒大陆港口，向里贝克交付任务。");
            return;
        }
        if (WorldTreeStory.Handles(id) && (!CurrentPlayer(s) || !InElfTown(s) ||
            !VisibleTogether(WorldTreeStory.PortalEvent) || !WorldTreeStory.CanSpeak(s,id)))
        {
            await SendAsync(stream,s,1,34,Packets.Fail(7),"elf-town-quest-closed34");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,
                !VisibleTogether(WorldTreeStory.PortalEvent) ? "世界树 · 周年庆城镇与任务未开启，任务进度保留。"
                : "世界树 · 请到精灵村对应的任务人物身边完成对话。");
            return;
        }
        if (SoulTournament.Lesson(id) && (s.Phase!="Town" || !CurrentPlayer(s) ||
            !SoulTournament.EligibleLesson(before,id)))
        {
            await SendAsync(stream,s,1,34,Packets.Fail(7),"solo-lesson-ineligible34");
            return;
        }
        if (before == null || !CurrentPlayer(s) ||
            (DestinyCN.Quest(id) && !DestinyConversation(s,id)) ||
            (Sanctuary.Quest(id) && !SanctuaryConversation(s,id)) ||
            ((ExpertJobs.Route(id) != null || PetProgress.Steps.ContainsKey(id)) && (s.Phase != "Town" || !CurrentPlayer(s))) ||
            (NpcQuests.Handles(id) && (!NpcQuestSession(s, id, handIn: true) || !WorldTreeStory.CanSpeak(s, id))))
        {
            await SendAsync(stream, s, 1, 34, Packets.Fail(7), "quest-session-rejected34");
            return;
        }
        if (id is 20737 or 20738 && (!CurrentPlayer(s) || !AtWeddingPriest(s) || before.Level<30 ||
            !QuestCatalog.RequirementsMet(before,id) || !s.AcceptedQuests.Contains(id)))
        {
            await SendAsync(stream,s,1,34,Packets.Fail(7),"priest-visit34");
            await ActivityFeedbackAsync(stream,s,"请确认已接任务，回到赫顿玛尔广场大司祭旁交付。");
            return;
        }
        var result = _store.FinishQuestWithCapacity(before, id, choice, handIn:true, out int missing);
        if (result == null)
        {
            await SendAsync(stream, s, 1, 34, Packets.Fail(7), "quest-finish-rejected34");
            if (missing > 0 && id is 3145 or 3146 or 3149 or 3150 or 3151 or 3169 or 3170)
                await ActivityFeedbackAsync(stream, s, $"装备栏还差 {missing} 格。任务进度已保留，腾出空位后可再次交付。");
            if (SoulTournament.Lesson(id))
                await ActivityFeedbackAsync(stream,s,CharStore.QuestRemaining(before,id)==0 ?
                    "单人对练 · 未能交付，请检查背包空位和材料锁定后重试。" : LessonHint(before,id));
            if (id is >=6400 and <=6403 && s.AcceptedQuests.Contains(id))
                await ActivityFeedbackAsync(stream,s,CharStore.QuestRemaining(before,id)==0
                    ? "眩惑之塔 · 交付未完成，请检查背包空位后重试。"
                    : id switch
                    {
                        6400 => "请到亡者峡谷通关一层眩惑之塔。",
                        6401 => "请打开眩惑之塔贮藏箱，查看本角色的奖励。",
                        6402 => "请在接取后通关第 3、5 或 7 层，取得一把死神之钥。",
                        _ => "请在通关第 7 层或周四早上 6 点后，用钥匙实际选领箱中物品。"
                    });
            if (id==Ekern.Daily && s.AcceptedQuests.Contains(id))
                await ActivityFeedbackAsync(stream,s,CharStore.QuestRemaining(before,id)==0
                    ? "艾肯 · 交付未成功。请检查材料栏空位和叠放上限，再交付。"
                    : "艾肯 · "+CharStore.EkernTaskText(before));
            if (id==SiroccoTrials.Parent && PendingTrialHandIn(s)!=0)
                await ActivityFeedbackAsync(stream,s,"希洛克的试炼 · 还有已完成的子任务未交。请在城镇输入“交付试炼”。");
            else if (id is >=8737 and <=8743 && s.AcceptedQuests.Contains(id) && CharStore.QuestRemaining(before,id)==0)
                await ActivityFeedbackAsync(stream,s,"希洛克的试炼 · 子任务未能交付，请检查金币上限后在城镇重试。");
            else if (id is 8736 or 8744 or 8746 or 16001 or 12435 && s.AcceptedQuests.Contains(id))
                await ActivityFeedbackAsync(stream,s,CharStore.QuestRemaining(before,id)==0
                    ? "攻坚任务 · 交付未成功，请检查背包空位和金币上限后重试。" : RaidMissionGuide(id));
            if (id==8893) await ActivityFeedbackAsync(stream,s,"请先在消耗品栏留出一个空位，再和船长鲁特对话。");
            if (id==12374 && s.AcceptedQuests.Contains(id) && CharStore.QuestRemaining(before,id)==0)
                await ActivityFeedbackAsync(stream,s,"偿还人情 · 交付未成功，请在任务道具栏留一格，再向露西尔交付。");
            if (id==17004 && s.AcceptedQuests.Contains(id) && CharStore.QuestRemaining(before,id)==0)
                await ActivityFeedbackAsync(stream,s,"圣域降临 · 交付未完成，请检查背包空位后再找巴恩。");
            if (id is 20737 or 20738) await ExplainWeddingAsync(stream,s,id);
            if (id is >=8753 and <=8776 && s.AcceptedQuests.Contains(id) &&
                CharStore.QuestRemaining(before,id)==0)
                await ActivityFeedbackAsync(stream,s,"巨龙的秘宝 · 任务奖励未能保存。请检查消耗品栏空位和道具锁后重新交付。");
            await ExplainStoryCostAsync(stream,s,id);
            return;
        }

        var row = result.Row;
        ApplyTicketRow(s, row);
        await SendQuestInventoryChangesAsync(stream, s, before, row);
        if (result.Experience > 0)
            await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)row.Level, CharStore.GetExp(row),
                (ushort)AvailableSp(s, row.Level)), "quest-exp37");

        var ack = new List<byte> { 1 };
        Wire.PutU16(ack, id);
        ack.Add(0);
        Wire.PutU32(ack, result.Experience);
        bool awakened = CharStore.GetGrowType(before) != CharStore.GetGrowType(row);
        bool learned = ExpertJobs.IsStart(id);
        if (learned || awakened || CharStore.GetEquipSlotStat(before) != CharStore.GetEquipSlotStat(row))
            await SendQuestCharacterStateAsync(stream, s);
        else if (row.Level > before.Level || id==2674)
            await SendLevelUpSkillsAsync(stream, s);
        if (learned) AppendSkillReward(ack, s, 20, ExpertJobs.Current(row));
        else if (PetProgress.Evolves(id))
        {
            ack.AddRange(new byte[]{0,10});
            await SendPetsAsync(stream,s);
            await SendAsync(stream,s,0,2,UserInfo637For(s,2),"evolution-scene2");
            await SendAsync(stream,s,0,2,TownUserInfo549For(s),"evolution-actor2");
        }
        else if (awakened) AppendAwakeningState(ack, s, CharStore.GetGrowType(row) >> 4);
        else ack.AddRange(new byte[3]);

        await SendAsync(stream, s, 1, 34, ack.ToArray(), "quest-finish34");
        if (learned) await SendAsync(stream, s, 0, 205, ExpertJobs.Details(row), "expert-learn205");
        await SendQuestSnapshotAsync(stream, s, row, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(row, s.AcceptedQuests), row),
            "quest-finish561", "quest-finish342");
        await SendAsync(stream, s, 0, 21, Packets.QuestList(row.Level, QuestCatalog.Available(row, Activities)), "quest-next21");
        if (id is 12121 or 12122 or 12143) await ExplainLateStoryAsync(stream,s,row,id);
        if (WorldTreeStory.Handles(id) && !_store.PostgresUp && CurrentPlayer(s) && s.Selected?.Id==row.Id)
        {
            if (s.AdventureOwner==row.Id) await UpdateAdventureProgressAsync(stream,s);
            await ActivityFeedbackAsync(stream,s,result.TreeLeaves>0
                ? $"世界树 · 世界树之叶 ×{result.TreeLeaves} 已存入账号共用材料栏。"
                : "世界树 · 此账号已完成该任务，本次只同步进度，未重复发放世界树之叶。");
        }
        if (id==4872 && !QuestCatalog.EffectiveCompleted(row).Contains(2941u))
            await ActivityFeedbackAsync(stream,s,"未来之路 · 90 级可接《冒险传说》，去中央公园下方的魔界集结地找休亚。");
        if (id is >=6401 and <=6403)
            await PublishBagReceiptAsync(stream,s,"眩惑之塔任务",before,row,TowerItem);
        if (id==6400) await ActivityTextAsync(stream,s,"接取贮藏箱任务后，请打开眩惑之塔贮藏箱。");
        if (id==Ekern.Daily)
            await PublishBagReceiptAsync(stream,s,"艾肯",before,row,
                item=>item==10161538 ? "塔尔玛的象征" : FestivalName(item));
        if (id==2941)
            await ActivityFeedbackAsync(stream,s,$"冒险传说 · 与休亚的会面已交付。经验 +{result.Experience}，金币 +{CharStore.GetGold(row)-CharStore.GetGold(before)}。");
        if (SoulTournament.Lesson(id))
        {
            string more=id switch
            {
                >=20698 and <=20701 => $"本项目标已达成，获得经验 {result.Experience}。可在城镇技能面板自行重置加点。",
                >=6592 and <=6594 => "称号已放入装备栏。",
                4745 => "已交付胜利的证明 ×30，决斗系列完成。",
                2674 => "已完成风云崛起，单人修炼奖励 2 TP，可检查阿尔伯特任务，或输入“勇士接取”。",
                2678 => "已完成进阶，奖品见背包。可在爱莎旁输入“勇士接取”。",
                2679 => "已完成风卷流云，奖品见背包。",
                _ => $"下一步可在爱莎旁输入“{LessonName(id)}接取”。"
            };
            await ActivityFeedbackAsync(stream,s,$"单人对练 · 任务 {id} 已交付。"+more);
            await PublishBagReceiptAsync(stream,s,"单人对练",before,row,item=>item switch { 10158452=>"风拳流的秘籍", 10092947=>"斗兽场印章", _=>FestivalName(item) });
        }
        if (id == 6229) await SendDungeonCountsAsync(stream, s);
        if (id==12401 && !CharStore.GetCompletedQuests(row).Contains(12374u) &&
            QuestCatalog.CharacterEligible(row,12374) && QuestCatalog.RequirementsMet(row,12374))
            await ActivityFeedbackAsync(stream,s,"偿还人情 · 到切斯特小镇露西尔身边，依次输入“接取人情”“偿还人情”“交付人情”。已接可直接交谈。");
        if (id==12374)
            await PublishBagReceiptAsync(stream,s,"偿还人情",before,row,
                item=>item==10318029 ? "雷米迪亚支部座堂饰品" : FestivalName(item));
        if (id is >=8737 and <=8743)
            await NotifyTrialReceiptAsync(stream,s,before,row,id);
        if (id is 8736 or 8744 or 8746 or 16001 or 12435)
            await PublishBagReceiptAsync(stream,s,"攻坚任务",before,row,item=>FestivalName(item));
        if (id is >=8753 and <=8776)
            await PublishBagReceiptAsync(stream,s,"巨龙的秘宝",before,row,item=>FestivalName(item));
        if (id is 20737 or 20738)
            await PublishBagReceiptAsync(stream,s,"大司祭",before,row,
                item=>item==10002616 ? "真爱考验箱" : item==10002901 ? "心意通" : FestivalName(item));
        if (id is 20743 or 20737)
            await ActivityTextAsync(stream,s,"大司祭 · 30 级起可在我旁边用普通聊天输入“考验接取”，达成后输入“考验交付”。");
        if (Sanctuary.Quest(id)) await PublishSanctuaryDoorsAsync(stream,s);
        if (NeoDimensionCN.QuestBit(id)!=0)
        {
            await PublishNeoAsync(stream,s);
            if (id==8893 && CharStore.GetInventory(row).Where(i=>i.ItemId==NeoDimensionCN.BeginnerJar).Sum(i=>i.Count)>
                CharStore.GetInventory(before).Where(i=>i.ItemId==NeoDimensionCN.BeginnerJar).Sum(i=>i.Count))
                await ActivityFeedbackAsync(stream,s,"次元遗物 · 遗物装备神秘袖珍罐（高级）×1 已放入消耗品栏。开启后按 M 穿戴。");
        }
        if (Sanctuary.ScenarioQuest(id))
        {
            if (s.AdventureOwner==row.Id) await UpdateAdventureProgressAsync(stream,s);
            await ActivityFeedbackAsync(stream,s,result.SanctuaryMarks>0
                ? $"圣域降临 · 圣域之痕 ×{result.SanctuaryMarks} 已存入账号共用材料，可向巴恩兑换。"
                : "圣域降临 · 已同步账号完成记录，未重复发放圣域之痕。");
        }
        if (id==17004)
            await PublishBagReceiptAsync(stream,s,"圣域降临",before,row,
                item=>item==490026346 ? "Lv105史诗武器自选礼盒（本版暂缺盒内装备）" : FestivalName(item));
        _log.Write($"DIAG quest-finish id={row.Id} quest={id} level={before.Level}->{row.Level} exp={result.Experience} goldDelta={CharStore.GetGold(row) - CharStore.GetGold(before)}");
    }

    private async Task SendQuestInventoryChangesAsync(Stream stream, GameSession s, CharRow before, CharRow row)
    {
        var old = CharStore.GetInventory(before);
        var next = CharStore.GetInventory(row);
        var durability = CharStore.GetDurability(row);
        var unsealed = CharStore.GetUnsealed(row);
        // Costs and rewards can occupy the same slot. Publish just the final value.
        foreach (int slot in old.Select(i => i.Slot).Union(next.Select(i => i.Slot)).Order())
        {
            var item = next.FirstOrDefault(i => i.Slot == slot);
            if (old.FirstOrDefault(i => i.Slot == slot) == item) continue;
            long value = item.ItemId > 0 ? item.ItemId : uint.MaxValue;
            await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, value, item.Count, unsealed, durability), "quest-inventory14");
        }
        int gold = CharStore.GetGold(row);
        if (gold != CharStore.GetGold(before))
            await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)gold), "quest-wallet14");
    }
}
