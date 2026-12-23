using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

// 刃影徽记兑换 + 升级/修炼奖励发放（限制/兑换线，2026-12-12）。
//
// 兑换表 blade-shop.json：价格与限购逐项来自 PVF stackable 原文
// [need material] 490022512 N / [purchase limit] character weekly|accumulate N
// （pvf/extract2/mode2/items_stk/），不是估价。json 未嵌入 DLL 时用同源内置表兜底。
// 官方商店另有 buff换装装备礼盒/希洛克材料/胜·深渊之鳞武器升级图纸，
// 已提取 stk 里没查到带徽记 need material 的对应物品，未上架（blade-shop.json Gaps）。
//
// 协议接入点：NPC 商人波西亚商店的 C2S 包体没查到（protocol/FINDINGS.md），
// 本文件只提供事务接口 TryBladeSongExchangeAsync / TryBladeSongClaimAsync，
// 核心线 GameServer.BladeSong.cs 或 NPC 商店 handler 解析出物品/数量后调用即可；
// 不猜 opcode、不发未证实的包。背包变化用已证实的 noti14 差量下发。
public static class BladeSongShopCatalog
{
    public sealed record Offer(long Item, string Name, long Price, string LimitKind,
        int LimitCount, bool Enabled, bool PriceVerified);
    public sealed record Reward(string ClaimId, int RequiredLevel, int RequiredTrainLevel,
        (long Item, int Count)[] Items, bool Verified);

    // 内置兜底与 blade-shop.json 同源（PVF stk 原文，见文件头）。
    private static readonly Offer[] BuiltinOffers =
    {
        new(490022754,"神话变换石",250,"weekly",1,true,true),
        new(490022709,"神话变换石",250,"weekly",1,false,true), // 与754同名同价同限购，二选一未核对，默认停用
        new(490022711,"Lv100史诗袖珍罐",500,"accumulate",3,true,true),
        new(490022722,"刃影武器装扮礼盒",50,"accumulate",1,true,true),
        new(490022723,"纯净的黄金增幅书",250,"accumulate",2,true,true),
        new(490022740,"+5 装备锻造券",200,"accumulate",1,true,true),
        new(490022724,"华丽的徽章自选礼盒",150,"accumulate",4,true,true),
        new(490022718,"特殊装备宝珠自选礼盒",150,"accumulate",3,true,true),
        new(490022714,"深渊之鳞装备自选礼盒",100,"none",0,true,true),
        new(490022713,"胜 · 深渊之鳞太刀 : [追踪术]  设计图",25,"weekly",2,true,true),
        new(490022953,"紫英花瓣礼盒 (30个)",300,"accumulate",3,true,true),
        new(490022955,"黑夜残息礼盒 (40个)",300,"accumulate",2,true,true),
        new(490022738,"王者契约礼包 (7天)",100,"accumulate",2,true,true),
        new(490022741,"一次性增幅器",75,"weekly",2,true,true),
        new(490022742,"便携式锻造炉",60,"weekly",2,true,true),
        new(490022750,"魔界大战护石合成器",15,"weekly",2,true,true),
        new(490022743,"一次性符文合成器",10,"weekly",5,true,true),
        new(490022744,"镶嵌栏开启装置",10,"accumulate",8,true,true),
        new(490022732,"抗疲劳秘药 (30点)",10,"weekly",2,true,true),
        new(490022733,"复活币 (5个)",10,"weekly",2,true,true),
        new(490022735,"刃影恢复药剂",1,"none",0,true,true),
    };

    // 升级礼盒 Lv17/20/25/.../100 = 490022926..490022943（items_stk_summary 原文）。
    private static readonly Reward[] BuiltinLevelRewards =
    {
        new("level-17",17,0,new[]{(490022926L,1)},true),
        new("level-20",20,0,new[]{(490022927L,1)},true),
        new("level-25",25,0,new[]{(490022928L,1)},true),
        new("level-30",30,0,new[]{(490022929L,1)},true),
        new("level-35",35,0,new[]{(490022930L,1)},true),
        new("level-40",40,0,new[]{(490022931L,1)},true),
        new("level-45",45,0,new[]{(490022932L,1)},true),
        new("level-50",50,0,new[]{(490022933L,1)},true),
        new("level-55",55,0,new[]{(490022934L,1)},true),
        new("level-60",60,0,new[]{(490022935L,1)},true),
        new("level-65",65,0,new[]{(490022936L,1)},true),
        new("level-70",70,0,new[]{(490022937L,1)},true),
        new("level-75",75,0,new[]{(490022938L,1)},true),
        new("level-80",80,0,new[]{(490022939L,1)},true),
        new("level-85",85,0,new[]{(490022940L,1)},true),
        new("level-90",90,0,new[]{(490022941L,1)},true),
        new("level-95",95,0,new[]{(490022942L,1)},true),
        new("level-100",100,0,new[]{(490022943L,1)},true),
    };

    // 修炼奖励：Lv7 神话盒 490022753（stk 原文，随机 35 件神话）；
    // Lv10 史诗自选 490022758（stk 原文，皮甲限定）+ 神话变换石 x6（攻略说法，PVF 修炼表没查到，待核对）。
    // 修炼 1-6/8/9 逐级奖励没查到（官方页图片表），Items 为空、领取回 NotConfigured，不猜。
    private static readonly Reward[] BuiltinTrainRewards =
    {
        new("train-1",0,1,Array.Empty<(long,int)>(),false),
        new("train-2",0,2,Array.Empty<(long,int)>(),false),
        new("train-3",0,3,Array.Empty<(long,int)>(),false),
        new("train-4",0,4,Array.Empty<(long,int)>(),false),
        new("train-5",0,5,Array.Empty<(long,int)>(),false),
        new("train-6",0,6,Array.Empty<(long,int)>(),false),
        new("train-7",0,7,new[]{(490022753L,1)},true),
        new("train-8",0,8,Array.Empty<(long,int)>(),false),
        new("train-9",0,9,Array.Empty<(long,int)>(),false),
        new("train-10",0,10,new[]{(490022758L,1),(490022754L,6)},false),
    };

    private sealed record Data(Offer[] Offers, Reward[] LevelRewards, Reward[] TrainRewards);

    private static readonly Lazy<Data> Loaded = new(() =>
    {
        try
        {
            using var doc = BladeSongRestrictions.LoadEmbeddedJson("blade-shop.json");
            if (doc == null) return new Data(BuiltinOffers, BuiltinLevelRewards, BuiltinTrainRewards);
            var root = doc.RootElement;
            Offer[] offers = root.TryGetProperty("Offers", out var o) && o.ValueKind == JsonValueKind.Array
                ? o.EnumerateArray().Select(e => new Offer(
                    e.GetProperty("Item").GetInt64(),
                    e.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "",
                    e.GetProperty("Price").GetInt64(),
                    e.TryGetProperty("LimitKind", out var k) ? k.GetString() ?? "none" : "none",
                    e.TryGetProperty("LimitCount", out var c) ? c.GetInt32() : 0,
                    !e.TryGetProperty("Enabled", out var en) || en.ValueKind != JsonValueKind.False,
                    e.TryGetProperty("PriceVerified", out var pv) && pv.ValueKind == JsonValueKind.True)).ToArray()
                : BuiltinOffers;
            Reward[] ParseRewards(string key, bool train)
            {
                if (!root.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array)
                    return train ? BuiltinTrainRewards : BuiltinLevelRewards;
                return arr.EnumerateArray().Select(e => new Reward(
                    e.GetProperty("ClaimId").GetString() ?? "",
                    train ? 0 : e.GetProperty("Level").GetInt32(),
                    train ? e.GetProperty("TrainLevel").GetInt32() : 0,
                    e.TryGetProperty("Items", out var items) && items.ValueKind == JsonValueKind.Array
                        ? items.EnumerateArray().Select(i =>
                            (i.GetProperty("Item").GetInt64(), i.GetProperty("Count").GetInt32())).ToArray()
                        : Array.Empty<(long, int)>(),
                    e.TryGetProperty("Verified", out var v) && v.ValueKind == JsonValueKind.True)).ToArray();
            }
            return new Data(offers.Length > 0 ? offers : BuiltinOffers,
                ParseRewards("LevelRewards", false), ParseRewards("TrainRewards", true));
        }
        catch { return new Data(BuiltinOffers, BuiltinLevelRewards, BuiltinTrainRewards); }
    });

    public static IReadOnlyList<Offer> Offers => Loaded.Value.Offers;
    public static IReadOnlyList<Reward> LevelRewards => Loaded.Value.LevelRewards;
    public static IReadOnlyList<Reward> TrainRewards => Loaded.Value.TrainRewards;
    public static Offer FindOffer(long itemId) =>
        Loaded.Value.Offers.FirstOrDefault(o => o.Item == itemId && o.Enabled);
    public static Reward FindReward(string claimId) =>
        Loaded.Value.LevelRewards.Concat(Loaded.Value.TrainRewards)
            .FirstOrDefault(r => r.ClaimId == claimId);
}

public sealed partial class GameServer
{
    // 旧刃影角色保留原有标记和专属表，不跟随本版成长加速作战 2107 的开关或到期时间。
    private bool BladeSongEventEnded() =>
        BladeSongRestrictions.EventEnded(DateTimeOffset.UtcNow);

    private bool BladeSongRestricted(GameSession s) =>
        s?.Selected != null && BladeSongRestrictions.IsRestricted(s.Selected, BladeSongEventEnded());

    // 角色列表阶段转换扫一遍：满 100 / 活动结束未满 100 的活动角色转正常（幂等）。
    // 在 SendRosterAsync 里 ListCharacters 后调用，覆盖离线期间活动结束的情况。
    private void BladeSongConvertRoster(GameSession s)
    {
        if (s?.Roster == null) return;
        bool ended = BladeSongEventEnded();
        for (int i = 0; i < s.Roster.Count; i++)
        {
            var row = s.Roster[i];
            if (!BladeSongRestrictions.IsBladeSongChar(row)) continue;
            var (saved, changed, reason) = _store.BladeSongConvertIfNeeded(row, ended);
            if (changed && saved != null)
            {
                s.Roster[i] = saved;
                if (s.Selected?.Id == saved.Id) s.Selected = saved;
            }
            else if (saved == null)
                _log.Write($"DIAG blade-song-convert-conflict char={row.Id} reason={reason}");
        }
    }

    private async Task SendBladeSongUpdatesAsync(Stream stream, GameSession s,
        CharStore.BladeSongTx tx, string what)
    {
        if (tx?.Row == null) return;
        s.Selected = tx.Row;
        int index = s.Roster.FindIndex(c => c.Id == tx.Row.Id);
        if (index >= 0) s.Roster[index] = tx.Row;
        foreach (var u in tx.Updates)
            await SendAsync(stream, s, 0, 14,
                Packets.UpdateItem14(u.Slot, u.Count > 0 ? u.Item : uint.MaxValue, u.Count), what);
    }

    // 徽记兑换入口（协议层解析出物品/数量后调用）。receiptKey 由调用方按请求生成，
    // 同一请求重试传同一 key 即幂等（仿 SaveBattlePass）。返回事务结果供协议层回包。
    private async Task<CharStore.BladeSongTxResult> TryBladeSongExchangeAsync(
        Stream stream, GameSession s, long itemId, int count, string receiptKey)
    {
        if (s?.Selected == null || s.Account != s.Selected.AccountId || count <= 0)
            return CharStore.BladeSongTxResult.Invalid;
        if (BladeSongEventEnded())
        {
            _log.Write($"DIAG blade-song-exchange-rejected char={s.Selected.Id} item={itemId} reason=event-ended");
            return CharStore.BladeSongTxResult.Invalid;
        }
        var offer = BladeSongShopCatalog.FindOffer(itemId);
        if (offer == null)
        {
            _log.Write($"DIAG blade-song-exchange-rejected char={s.Selected.Id} item={itemId} reason=no-offer");
            return CharStore.BladeSongTxResult.Invalid;
        }
        // CAS 冲突时重读角色重试一次（背包刚被别的事务改过）。
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var tx = _store.BladeSongExchangeTx(s.Selected, offer.Item, count, offer.Price,
                offer.LimitKind, offer.LimitCount, receiptKey, DateTimeOffset.UtcNow);
            if (tx.Result == CharStore.BladeSongTxResult.Conflict)
            {
                var fresh = _store.FindCharacter(s.Selected.Id);
                if (fresh == null || fresh.AccountId != s.Account)
                    return CharStore.BladeSongTxResult.Conflict;
                s.Selected = fresh;
                continue;
            }
            if (tx.Result == CharStore.BladeSongTxResult.Ok)
                await SendBladeSongUpdatesAsync(stream, s, tx, "blade-song-exchange14");
            else
                _log.Write($"DIAG blade-song-exchange-rejected char={s.Selected.Id} item={itemId} count={count} result={tx.Result}");
            return tx.Result;
        }
        return CharStore.BladeSongTxResult.Conflict;
    }

    // 升级礼盒/修炼奖励领取入口。claimId 见 blade-shop.json（level-17..level-100 / train-1..train-10）。
    // 资格：等级/修炼等级达标；claimed 标记防重复领；Items 为空（未查到奖励表）回 Invalid 并打 DIAG。
    private async Task<CharStore.BladeSongTxResult> TryBladeSongClaimAsync(
        Stream stream, GameSession s, string claimId, string receiptKey)
    {
        if (s?.Selected == null || s.Account != s.Selected.AccountId)
            return CharStore.BladeSongTxResult.Invalid;
        var reward = BladeSongShopCatalog.FindReward(claimId);
        if (reward == null || reward.Items.Length == 0)
        {
            _log.Write($"DIAG blade-song-claim-rejected char={s.Selected.Id} claim={claimId} reason={(reward == null ? "no-reward" : "reward-table-unknown")}");
            return CharStore.BladeSongTxResult.Invalid;
        }
        var info = BladeSongRestrictions.Parse(s.Selected);
        if (!info.IsBlade) return CharStore.BladeSongTxResult.NotBlade;
        if (s.Selected.Level < reward.RequiredLevel || info.TrainLevel < reward.RequiredTrainLevel)
        {
            _log.Write($"DIAG blade-song-claim-rejected char={s.Selected.Id} claim={claimId} level={s.Selected.Level}/{reward.RequiredLevel} train={info.TrainLevel}/{reward.RequiredTrainLevel}");
            return CharStore.BladeSongTxResult.Invalid;
        }
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var tx = _store.BladeSongClaimTx(s.Selected, reward.ClaimId, reward.Items, receiptKey);
            if (tx.Result == CharStore.BladeSongTxResult.Conflict)
            {
                var fresh = _store.FindCharacter(s.Selected.Id);
                if (fresh == null || fresh.AccountId != s.Account)
                    return CharStore.BladeSongTxResult.Conflict;
                s.Selected = fresh;
                continue;
            }
            if (tx.Result == CharStore.BladeSongTxResult.Ok)
                await SendBladeSongUpdatesAsync(stream, s, tx, "blade-song-claim14");
            else
                _log.Write($"DIAG blade-song-claim-rejected char={s.Selected.Id} claim={claimId} result={tx.Result}");
            return tx.Result;
        }
        return CharStore.BladeSongTxResult.Conflict;
    }
}
