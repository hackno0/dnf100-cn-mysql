using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // CN100 list/quest.lst and string/quest.chn.str. Unknown entries
    // keep the original quest number instead of a guessed translation.
    private static string StoryLabel(uint id) => id switch
    {
        649 => "「佩戴魔法石」",
        650 => "「佩戴魔法石的资格 (2/2)」",
        2636 => "「穿戴耳环 (2/2)」",
        3161 => "「如何进入天空之城」",
        3163 => "「进入天空之城」",
        3164 => "「探索天空之城」",
        3167 => "「获得通行证」",
        3182 => "「水晶净化」",
        3188 => "「天空之城的邪恶魔力」",
        3194 => "「告别和另一段冒险」",
        3209 => "「艾丽丝的帮助」",
        3223 => "「商人的情报」",
        3248 => "「前往暗黑城」",
        3270 => "「诺顿的手艺」",
        3273 => "「抵达诺伊佩拉」",
        3280 => "「两国和解」",
        3332 => "「前往诺斯玛尔」",
        3346 => "「惊讶的诺顿」",
        3428 => "「黑色噩梦笼罩下的阿拉德」",
        3449 => "「毁灭纪碎片」",
        3478 => "「准备离开」",
        3515 => "「准备就绪」",
        3524 => "「夺取弹药」",
        3554 => "「马琳的问候」",
        3610 => "「梅娅女王」",
        3617 => "「前往素喃」",
        3622 => "「时空转移之力」",
        3656 => "「比尔马克帝国试验场的警卫员」",
        3680 => "「前往素喃」",
        3681 => "「前往素喃」",
        3688 => "「年轻时的吉赛尔」",
        3693 => "「比尔马克帝国试验场的警卫员」",
        3697 => "「再次前往天界」",
        3757 => "「七神之鞘翅的自尊心」",
        3763 => "「危险的研究」",
        3779 => "「胜利之后」",
        3944 => "「被遗弃的贝奇」",
        4840 => "「追踪阿斯兰」",
        5149 => "「抵达诺伊佩拉」",
        5936 => "「黑暗的森林深处」",
        6038 => "「真相水落石出」",
        6201 => "「空虚之地」",
        6301 => "「黑市的魔法师」",
        6338 => "「隐蔽通道」",
        6404 => "「[护石]未知的石头」",
        6405 => "「[护石]战争痕迹中的发现」",
        8665 => "「最后防线」",
        8895 => "「[活动]教官“百鬼”」",
        8896 => "「[活动]成长支援司令部」",
        12102 => "「序幕」",
        12121 => "「皇帝艾丽婕」",
        12122 => "「重返阿拉德」",
        12126 => "「帝国第一皇子范恩·弗朗茨」",
        12173 => "「[智慧的引导]时间的呼唤」",
        12185 => "「[德洛斯矿山]残存的火种」",
        12196 => "「[风暴航路]比拉谢尔的首个目的地」",
        12211 => "「[冥域时空]从远方吹来的风」",
        12353 => "「绿色之夜」",
        12363 => "「阴影里的消息」",
        12385 => "「黑暗浸染之地」",
        12395 => "「被侵蚀的德洛斯矿山」",
        12412 => "「圣者的十字架」",
        12422 => "「与黑色大地一起消失之物」",
        12428 => "「解脱者」",
        _ => $"任务 {id}"
    };

    private static string ExplainStoryGate(GameSession s,StoryEntry.Door door,string reason)
    {
        var gate=door.Gate==0 ? null : StoryEntry.At(s.Town,s.Area);
        string Choice(uint[] ids) => ids.Length>3 ? "任务栏里本职业对应的剧情" :
            string.Join("或",ids.Select(StoryLabel));
        return reason switch
        {
            "level" => $"需要 {Math.Max(gate?.Level??0,door.Level)} 级，当前 {s.Selected.Level} 级。",
            "fatigue" => $"需要 {door.Fatigue} 点疲劳，当前 {CharStore.GetFatigue(s.Selected)} 点。",
            "difficulty" => "请按当前剧情可选的难度重新选图。",
            "party" => $"本图最多 {door.Party} 人，可以单人进入。",
            "gate" or "aeterna-area" => "请从任务指引所示的区域入口重新选择地下城。",
            "area-quest" when gate is { Finished:>0 } => gate.Alternative>0
                ? $"请先完成{StoryLabel(gate.Finished)}或{StoryLabel(gate.Alternative)}。"
                : $"请先完成{StoryLabel(gate.Finished)}。",
            "pass" => $"请先交付{Choice(door.Finished)}。",
            "lock-quest" => $"请先交付{StoryLabel(door.LockQuest)}。",
            "active-quest" => $"请先满足前置并接取{Choice(door.Active)}。",
            _ => "请确认角色已回城后重新选图。"
        };
    }

    private static string StoryGoods(int item) => item switch
    {
        0 => "金币", 3020 => "黑曜石", 3150 => "钢铁片", 3166 => "下级元素结晶",
        3033 => "黑色小晶块", 3034 => "白色小晶块", 3035 => "红色小晶块",
        3036 => "蓝色小晶块", 3037 => "无色小晶块", 10158964 => "精炼的时空石",
        10164766 => "机械吉赛尔的零件", 10164767 => "小箱子",
        10164779 => "阿甘左的介绍信", 10164786 => "斯卡迪女王的书信",
        10165043 => "灰色结晶", 10165046 => "诺顿的药剂", 10311102 => "蕴藏力量的石头",
        _ => $"物品 {item}"
    };

    private async Task ExplainStoryCostAsync(Stream stream,GameSession s,uint id)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || !s.AcceptedQuests.Contains(id)) return;
        if (EpicQuests.NeedsAllSteps(id))
        {
            uint step=EpicQuests.NextStep(id,CharStore.GetCompletedQuests(row));
            if (step!=0 && s.AcceptedQuests.Contains(step)) id=step;
        }
        if (id==CharStore.BoardAirshipQuest)
        {
            string msg=row.Level<96 ? "使用米娅的通讯器需要 96 级。" :
                !CharStore.UsedAirshipItem(row) ? "请使用米娅的通讯器登上比拉谢尔号。" :
                !CharStore.WisdomReady(row,id) ? "请在比拉谢尔号上与舰长见面。" :
                "请检查背包空位后再交付。";
            await ActivityFeedbackAsync(stream,s,StoryLabel(id)+" · "+msg);
            return;
        }
        if (id is not (649 or 650 or 2636 or 3182 or 3209 or 3270 or 3346 or 3610 or 3622
            or 3680 or 3681 or 3688 or 3693 or 3763 or 5149 or 6405)) return;
        var needs=NpcQuests.Handles(id) ? NpcQuests.Items(id) : QuestCollectionDrops.Get(id)?.Requirements;
        if (needs==null || needs.Length==0 || needs.Length%2!=0) return;
        var missing=new List<string>();
        var totals=new Dictionary<int,long>();
        for(int i=0;i<needs.Length;i+=2)
            totals[needs[i]]=totals.GetValueOrDefault(needs[i])+needs[i+1];
        foreach(var (item,total) in totals)
        {
            long shortBy=total-QuestCollectionDrops.Held(row,item);
            if(shortBy>0) missing.Add($"{StoryGoods(item)} ×{shortBy}");
        }
        if(missing.Count>0)
        {
            await ActivityFeedbackAsync(stream,s,StoryLabel(id)+" · 还缺"+string.Join("、",missing)+"。锁定物品不计入。");
            if(LevelStory.EventStep(id))
                await ActivityTextAsync(stream,s,"完成对话并备齐材料后，可回城用普通聊天输入“续交主线”提交当前步骤。");
        }
        else if (CharStore.QuestRemaining(row,id)==0)
            await ActivityFeedbackAsync(stream,s,StoryLabel(id)+" · 材料已齐，请检查背包空位后再交付。");
    }

    private static bool RequestStoryResume(byte[] body)
    {
        int at=7;
        return body.Length==19 && body[0] is 2 or 3 && NativeSocialText.Read(body,ref at,8,out string words)
            && at==body.Length && words=="续交主线";
    }

    private async Task RequestStoryStepAsync(Stream stream,GameSession s)
    {
        if (!CurrentPlayer(s) || s.Phase!="Town" || s.Selected is not {} row) return;
        var done=CharStore.GetCompletedQuests(row);
        uint[] parents=s.AcceptedQuests.Where(parent=>EpicQuests.NeedsAllSteps(parent) &&
            LevelStory.EventStep(EpicQuests.NextStep(parent,done))).Distinct().ToArray();
        var ready=parents.Where(p=>s.AcceptedQuests.Contains(EpicQuests.NextStep(p,done)) &&
            CharStore.QuestRemaining(row,EpicQuests.NextStep(p,done))==0).ToArray();
        if (ready.Length>1)
        {
            await ActivityTextAsync(stream,s,"有多项主线可以提交，请在任务栏选择要交付的任务。");
            return;
        }
        if (ready.Length==1)
        {
            if (await ResumeStoryEventAsync(stream,s,ready[0]))
                await ActivityFeedbackAsync(stream,s,StoryLabel(ready[0])+" · 已保存当前步骤，请按任务栏继续。");
            else
                await ActivityTextAsync(stream,s,"本次未提交，请检查当前任务条件和背包后重试。");
            return;
        }
        foreach(uint parent in parents) await ExplainStoryCostAsync(stream,s,parent);
        await ActivityTextAsync(stream,s,"当前没有能补交的主线步骤。请按任务栏完成实际对话、战斗、过场或收集。");
    }
}
