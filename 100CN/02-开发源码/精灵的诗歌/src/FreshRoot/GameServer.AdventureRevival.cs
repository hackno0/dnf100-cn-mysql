using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static bool HasRevivalAllowance(GameSession s)
    {
        if (s.SoulTournament is { PublicMatch:true, CoinsUsed:>=3 }) return false;
        if (s.Altar is {} altar && altar.CoinsUsed>=altar.CoinLimit) return false;
        if (GriefTowerCN.Handles(s.DungeonId)) return false;
        if (RubyFloor03.Managed(s.DungeonId)) return false;
        if (NeoDimensionCN.Dungeon(s.DungeonId) && s.Neo is not {Coins:<8}) return false;
        if (s.SpecialRunKind == 6 && s.Oculus != null && s.Oculus.CoinsUsed >= s.Oculus.CoinLimit) return false;
        if (s.SiroccoChallenge != null && SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId) &&
            s.SiroccoChallenge.CoinsUsed >= SiroccoChallengeDungeons.CoinLimit) return false;
        if (s.SpecialRunKind == 8 && s.Ozma != null && !s.Ozma.AllowRevival(s.DungeonId,s.DungeonEnteredAt)) return false;
        if (s.SpecialRunKind == 10 && s.Sirocco != null && s.Sirocco.CoinsUsed >= SiroccoDungeons.CoinLimit) return false;
        if (s.SpecialRunKind == 9 && s.Prey != null && s.Prey.CoinsUsed >= s.Prey.CurrentCoinLimit) return false;
        if (s.SpecialRunKind == 12 && s.CosmoFiend != null && s.CosmoFiend.CoinsUsed >= CosmoFiendWarRun.CoinCap(s.DungeonId)) return false;
        return s.SpecialRunKind != 11 || (s.BlackCrow is {} crow && crow.InTime(DateTimeOffset.UtcNow) &&
            crow.CoinsUsed < crow.CoinLimit);
    }

    // The request identifies who should get up. The character who clicked
    // pays one coin and receives credit only for a different fallen member.
    private async Task UseAdventureRevivalCoinAsync(Stream stream, GameSession s, byte[] body)
    {
        var before = s.Selected;
        GameSession rescued = null;
        GameSession[] party = [];
        await _partyGate.WaitAsync();
        try
        {
            if (body.Length == 2 && CurrentPlayer(s) && before == s.Selected && s.Phase == "Dungeon" &&
                !s.SettlementStarted && HasRevivalAllowance(s))
            {
                int id = BitConverter.ToUInt16(body);
                bool other = id != before.Id;
                party = s.PartyId == 0 ? [s] : SpecialMembers(s);
                var target = !other ? s : party.FirstOrDefault(member => member.Selected?.Id == id);
                if (target != null && CurrentPlayer(target) && target.PlayerDead &&
                    (!other || (!s.PlayerDead && party.Contains(s) && SameActiveParty(s, target) &&
                        s.Room==target.Room)) &&
                    target.Phase == "Dungeon" && !target.SettlementStarted &&
                    s.DungeonId == target.DungeonId && s.MapId == target.MapId &&
                    s.SpecialRunPartyId == target.SpecialRunPartyId && s.SpecialRunKind == target.SpecialRunKind &&
                    (s.MiangRun is {} palace ? palace.Rescue(_store,s,target) :
                        target.MiangRun==null ? _store.SpendRevivalCoin(before,other) : null) is { } paid)
                {
                    ApplyTicketRow(s, paid);
                    s.PaidRevivalEntry = s.DungeonEnteredAt;
                    if (s.SoulTournament is { PublicMatch:true } match) ++match.CoinsUsed;
                    if (s.Altar is {} altar) ++altar.CoinsUsed;
                    if (s.Neo is {} run) ++run.Coins;
                    s.RaidTitles?.SpendCoin(s);
                    target.RaidTitles?.Death(target);
                    target.PlayerDead = false;
                    if (target.Ozma is {} ozma && OzmaMember(target,ozma))
                        ozma.SanityCoin(target.Selected!.Id,target.DungeonEnteredAt);
                    rescued = target;
                    if (s.SpecialRunKind == 6 && s.Oculus != null) s.Oculus.CoinsUsed++;
                    if (s.SiroccoChallenge != null && SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId))
                        s.SiroccoChallenge.CoinsUsed++;
                    if (s.SpecialRunKind == 8 && s.Ozma != null) s.Ozma.RecordRevival(s.DungeonId,s.DungeonEnteredAt);
                    if (s.SpecialRunKind == 10 && s.Sirocco != null) s.Sirocco.CoinsUsed++;
                    if (s.SpecialRunKind == 9 && s.Prey != null) s.Prey.CoinsUsed++;
                    if (s.SpecialRunKind == 12 && s.CosmoFiend != null) s.CosmoFiend.CoinsUsed++;
                    if (s.SpecialRunKind == 11 && s.BlackCrow != null) s.BlackCrow.CoinsUsed++;
                }
            }
        }
        finally { _partyGate.Release(); }
        if (rescued == null)
        {
            await SendAsync(stream, s, 1, 41, new byte[3], "coin-rejected41");
            return;
        }
        await SendAsync(stream, s, 1, 41, new byte[] { 1, body[0], body[1], 0 }, "coin-accepted41");
        if (rescued.Ozma is {} restored && OzmaMember(rescued,restored))
            await PublishSanityAsync(restored);
        if (s.SpecialRunKind == 11 && s.BlackCrow != null)
        {
            var snapshot = BuildBlackCrowState2002(s.BlackCrow, 2);
            foreach (var member in party)
                await SendToSessionAsync(member, 0, 2002, snapshot, "blackcrow-coin2002");
        }
        if (rescued == s || s.SpecialRunPartyId != 0 || s.MiangRun!=null) await PublishPlayerLifeAsync(rescued);
        else
        {
            byte[] life = [body[0], body[1], 1, 0];
            foreach (var viewer in party.Where(p => p.Phase == "Dungeon" && p.DungeonId == s.DungeonId && p.MapId == s.MapId))
                await SendToSessionAsync(viewer, 0, 32, life, "party-rescue32");
        }
        var inv = CharStore.GetInventory(s.Selected);
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(1, 1, inv.Where(i => i.ItemId == 1).Sum(i => i.Count)), "revival-balance14");
        foreach (var coin in CharStore.GetInventory(before).Where(i => i.ItemId == 1 && i.Slot != 1))
            await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(coin.Slot, uint.MaxValue, 0), "revival-coin14");
    }
}
