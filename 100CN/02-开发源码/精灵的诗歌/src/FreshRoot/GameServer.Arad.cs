using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Only send a private account's party and wallet to its own characters.
    // An inspection of another adventurer uses the public profile alone.
    private async Task InitializeAradAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s) || _store.AradAction(s.Selected, 1395, []) is not { } view) return;
        await SendAsync(stream, s, 0, 707, Array.Empty<byte>(), "adventure-weekly-reset707");
        if (_store.WeeklyDungeons(s.Selected) is { } weekly)
            await SendAsync(stream, s, 0, 708, weekly, "adventure-weekly708");
        await SendAsync(stream, s, 0, 13, Packets.AradInventory(view.Team.Materials), "arad-account13");
        await SendAradStateAsync(s, view, 1395);
    }

    private async Task HandleWeeklyDungeonsAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        if (!CurrentPlayer(s)) return;
        var data = op switch
        {
            781 when body.Length == 1 => _store.WeeklyCharacters(s.Selected, body[0]),
            782 => _store.WeeklyCounts(s.Selected, body),
            783 when body.Length == 5 => _store.WeeklyDungeons(s.Selected, body),
            _ => null
        };
        if (data == null)
        {
            byte[] failure = op == 782
                ? [.. Packets.Fail(1), body.Length > 0 ? body[0] : (byte)0, body.Length > 1 ? body[1] : (byte)28, 0]
                : Packets.Fail(1);
            await SendAsync(stream, s, 1, op, failure, "adventure-weekly-rejected");
            return;
        }
        ushort notice = op == 781 ? (ushort)705 : op == 782 ? (ushort)706 : (ushort)708;
        if (op == 782) await SendAsync(stream, s, 1, op, Packets.Ack(), "adventure-weekly782");
        await SendAsync(stream, s, 0, notice, data, $"adventure-weekly{notice}");
        if (op == 783)
            foreach (var other in OtherAdventureMembers(s))
                await SendToSessionAsync(other, 0, notice, data, "adventure-weekly-shared708");
    }

    private static void PlanAradRefresh(GameSession s, AradView view)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        s.AradRefreshAt = view.State.Campaign.Runs
            .Where(r => !r.Ready && AradCampaign.Resolve(r.Dungeon)?.Raid != null)
            .Select(r => now + Math.Max(1, (r.EndsAt - now + 1) / 2))
            .Concat(view.State.Campaign.RestUntil.Values.Where(end => end > now))
            .DefaultIfEmpty(0L).Min();
    }

    private async Task RefreshAradTimeAsync(Stream stream, GameSession s)
    {
        s.AradRefreshAt = 0;
        if (!CurrentPlayer(s) || _store.AradAction(s.Selected, 1395, []) is not { } view) return;
        await SendAradStateAsync(s, view, 1834);
        foreach (var other in OtherAdventureMembers(s))
            await SendAradStateAsync(other, view, 1834);
    }

    private async Task RefreshAradHeroesAsync(GameSession s)
    {
        if (!CurrentPlayer(s) || _store.AradAction(s.Selected,1395,[]) is not { } view) return;
        foreach (var target in OtherAdventureMembers(s).Prepend(s))
        {
            if (!CurrentPlayer(target) || target.Account!=view.Player.AccountId) continue;
            await SendToSessionAsync(target,0,1880,Packets.AradMembers(view,target.AradRegion,true,false),"arad-hero-change1880");
            await SendToSessionAsync(target,0,1879,Packets.AradPresets(view),"arad-hero-change1879");
        }
    }

    private async Task SendAradStateAsync(GameSession target, AradView v, ushort op)
    {
        if (!CurrentPlayer(target) || target.Account != v.Player.AccountId) return;
        Task State(ushort code, byte[] data) => SendToSessionAsync(target, 0, code, data, $"arad-state{code}");
        bool init = op == 1395;
        bool conquest = op is 1833 or 1834 or 1835;
        if (init || op == 1795) await State(1878, Packets.AradSkills(v));
        if (init || op is 1798 or 1799 or 1793) await State(1879, Packets.AradPresets(v));
        if (init || op is 1800 or 1794 or 1802 or 1836 || conquest)
            await State(1880, Packets.AradMembers(v, target.AradRegion, heroes: true, update: false));
        if (init || op is 1801 or 1794 or 1802 or 1836 || conquest)
            await State(1882, Packets.AradMembers(v, 0, heroes: false, update: false));
        if (init || op == 1794) await State(1881, AradBattleWire.Progress(v.State.Campaign));
        if (init || op is 1793 or 1800 or 1801 or 1802 or 1803 or 1805 or 1836)
            await State(1883, Packets.AradStatus(v));
        if (init || v.Encounter || op is 1803 or 1804)
            await State(1884, Packets.AradGabrielShop(v.State.Gabriel));
        // C1800 supplies the character region after the initial overview.
        // A pending expedition must use the same region as the hero list.
        if (init || conquest || (op==1800 && v.State.Campaign.Runs.Any(r=>AradCampaign.Resolve(r.Dungeon)?.Raid!=null)))
        {
            PlanAradRefresh(target, v);
            await State(1970, Packets.AradConquestCounts(v));
            await State(1969, Packets.AradConquest(v, target.AradRegion));
        }
    }

    private async Task HandleAradAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        if (!CurrentPlayer(s) || (s.Phase != "Town" && !(s.Phase == "Dungeon" && op is 1793 or 1794 or 1800 or 1805)))
        {
            await SendAsync(stream, s, 1, op, Packets.Fail(1), "arad-no-player");
            return;
        }
        var before = s.Selected;
        string reason = "";
        var v = _store.AradAction(before, op, body, code => reason = code, s.Perks.HasRoom);
        if (v == null)
        {
            await SendAsync(stream, s, 1, op, Packets.Fail(1), $"arad-declined-{op}-{body.Length}");
            string notice = reason switch
            {
                "capsule-space" => "冒险经验胶囊空间不足，请先使用一些胶囊再召唤。",
                "weekly-gold" => "本周金币召唤次数已用完。",
                "gold" => "金币不足，本次召唤需要 100000 金币。",
                "tickets-or-gems" => "召唤券和宝石不足，未扣除材料。",
                "roster-capacity" => "佣兵列表已满，未扣除召唤费用。",
                "gabriel-closed" => "加百列的这件商品已不可购买，请重新查看商店。",
                "coins" => "冒险硬币不足。",
                "gabriel-space" => "商品未能放入背包，未扣除冒险硬币。",
                "level-reward" => "请检查是否还有未领的队员等级奖励，并确认冒险硬币余额有足够空间。",
                "changed-character" or "save-conflict" => "角色信息已变化，请重新打开冒险团后重试。",
                _ => ""
            };
            if (notice.Length != 0) await ActivityFeedbackAsync(stream,s,notice);
            return;
        }
        if (v.Player.StateJson != before.StateJson)
        {
            ApplyTicketRow(s, v.Player);
            await SendQuestInventoryChangesAsync(stream, s, before, v.Player);
        }
        if (op == 1800) s.AradRegion = body[0];
        if (op == 1835) await FlushAradMailAsync(s);
        if (v.Team != s.Adventure) await UpdateAdventureProgressAsync(stream, s);
        await SendAradStateAsync(s, v, op);
        if (op != 1800)
            foreach (var other in OtherAdventureMembers(s)) await SendAradStateAsync(other, v, op);
        byte[] response = op switch
        {
            1794 => AradBattleWire.Result(v.Result!, v.Encounter),
            1795 => Packets.Ack(body[..4]),
            1801 => Packets.AradPicks(v.Picks!),
            1805 => Packets.Ack(BitConverter.GetBytes(v.Credit)),
            _ => Packets.Ack()
        };
        await SendAsync(stream, s, 1, op, response, $"arad-{op}");
        if (op==1833 && v.State.Campaign.Runs.Any(r=>r.Dungeon==BitConverter.ToInt32(body,4) &&
            AradCampaign.Resolve(r.Dungeon)?.Raid is { } raid && AradCampaign.HasSoryun(raid,r)))
            await ActivityFeedbackAsync(stream,s,"洞察之眼第三层发现疯魔索伦！本次讨伐结束后请领取隐藏奖励。");
        if (op == 1835 && s.Selected != null)
            await ActivityFeedbackAsync(stream,s,s.Selected.StateJson.Contains(CharStore.AradMailQueue,StringComparison.Ordinal)
                ? "讨伐奖励仍有邮件待投递。回到城镇重新打开冒险团可重试，无需再次领取。"
                : v.Result is { Hidden:true } ? "已击败疯魔索伦，隐藏奖励与本次讨伐奖励已一同寄到当前角色的邮箱。"
                : "讨伐奖励已寄到当前角色的邮箱，请查收冒险团邮件。");
        if (op is 1802 or 1836 && v.Credit > 0)
            await ActivityTextAsync(stream,s,$"队员等级奖励已到账，冒险硬币增加 {v.Credit} 枚。");
        if (op == 1805 && v.Credit > 0 && AradRoster.LoginDue(v.State,v.Today) is > 0)
            await ActivityFeedbackAsync(stream,s,$"冒险硬币已到账 {v.Credit} 枚。余额已满，今天消费后还可领取 {AradRoster.LoginDue(v.State,v.Today)} 枚。");
        if (op == 1793) await RefreshPassViewAsync(stream, s);
    }
}
