using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal static bool CanReceiveTournamentReward(CharRow row, SoulTournament.Event rules)
    {
        string state = row.StateJson;
        return AddQuestItems(row, GetInventory(row), [(rules.Material,1)], ref state);
    }

    internal CharRow CreditTournament(CharRow row, SoulTournament run)
    {
        if (row.Id != run.Character || !run.Crowned ||
            SoulTournament.EligibleStep(row, run.Rules) != run.Quest) return null;
        string state = row.StateJson;
        var items = GetInventory(row);
        if (!AddQuestItems(row,items,[(run.Rules.Material,1)],ref state)) return null;
        var root = JsonNode.Parse(WithInventory(state, items)).AsObject();
        if (root["wisdom_map_ready"] is not JsonObject ready)
            root["wisdom_map_ready"] = ready = new JsonObject();
        ready[run.Quest.ToString()] = true;
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private async Task HandleTournamentDefeatAsync(Stream stream, GameSession s, SoulTournament run, uint actor)
    {
        if (!run.Current(s) || s.PlayerDead || s.SettlementPublished || actor is <401 or >404) return;
        bool advanced = run.Defeat(actor);
        if (actor > 400u + run.Wins) return;
        if (advanced)
        {
            s.Kills++;
            // Defeat advanced exactly once for this opponent. FinishSoloLessonAsync
            // processes the final opponent and the two whole-bracket modes.
            if (!run.Crowned && SoulTournament.RoundWin(run.Quest) &&
                CurrentPlayer(s) && s.SoulTournament==run && !s.SettlementStarted)
            {
                var progress=_store.StoreSeriesWin(s.Selected,run);
                if (progress==null)
                    await ActivityFeedbackAsync(stream,s,"单人对练 · 本轮进度未保存，请回城后查看任务进度。");
                else if (!ReferenceEquals(progress,s.Selected))
                {
                    ApplyTicketRow(s,progress);
                    await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
                        QuestCatalog.EffectiveAccepted(progress,s.AcceptedQuests),progress),"solo-series561");
                }
            }
            _log.Write($"DIAG soul-tournament dungeon={s.DungeonId} quest={run.Quest} wins={run.Wins} actor={actor}");
        }
        if (run.Practice && advanced && run.Crowned)
        {
            await FinishSoloLessonAsync(stream,s,run,actor);
            await DirectModDropsAsync(stream,s,actor);
            return;
        }
        await SendAsync(stream,s,0,38,EnemyGround(s,advanced,(ushort)actor,0,[]),"tournament-death38");
        if (!run.Crowned || run.Practice) return;

        // No normal loot, kill XP, clear XP, paid cards or pet fatigue here.
        var before = s.Selected;
        var winner = _store.CreditTournament(before,run);
        if (winner == null)
        {
            _log.Write($"DIAG soul-tournament reward not committed quest={run.Quest} dungeon={s.DungeonId}");
            return;
        }
        ApplyTicketRow(s,winner);
        s.SettlementStarted = s.SettlementPublished = s.FreeCardClaimed = true;
        await SendQuestInventoryChangesAsync(stream,s,before,winner);
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(winner,s.AcceptedQuests),winner),"tournament-ready561");
        await SendAsync(stream,s,0,374,run.Result(),"tournament-champion374");
        await SendAsync(stream,s,0,261,new byte[]{1},"tournament-exit261");
    }

    private async Task HandleTournamentCardAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        var run = s.SoulTournament;
        if (run != null && !run.Practice && run.Current(s) && run.Crowned && s.SettlementPublished)
        {
            if (op == 449 && body.Length == 0)
            {
                run.CardsOpen = true;
                var ack = new byte[9];
                ack[0] = 1; // the client consumes eight reserved bytes
                await SendAsync(stream,s,1,op,ack,"tournament-cards449");
                return;
            }
            if (op == 450 && body.Length == 2)
            {
                await SendAsync(stream,s,1,op,run.SelectCard(body[0],body[1]),"tournament-choice450");
                return;
            }
        }
        // 02FE50AF..02FE50D3 无条件读八个牌位，450 的失败路径不读。
        byte[] rejection=op==449 ? [..Packets.Fail(7),..new byte[8]] : Packets.Fail(7);
        await SendAsync(stream,s,1,op,rejection,"tournament-cards-unavailable");
    }
}
