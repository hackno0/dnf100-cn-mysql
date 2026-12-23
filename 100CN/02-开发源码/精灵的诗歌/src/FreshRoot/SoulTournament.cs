using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// All modes share the bracket protocol. Find is limited to the two awakening events.
// Ordinary Shonan tournaments have their own admission, opponents and settlement.
internal sealed partial class SoulTournament
{
    internal sealed record Fighter(uint Code, int Weight);
    internal sealed record Event(uint Dungeon, uint Map, byte Level, uint Material, uint[] Quests, Fighter[] Pool);
    private readonly List<Fighter[]> rounds = new();
    private readonly List<Fighter> opponents = new();
    private readonly byte[] choices = { 255, 255 };

    internal static Event Find(uint dungeon) => dungeon switch { 123 => Event123, 124 => Event124, _ => null };
    internal static bool IsStep(uint quest) =>
        Array.BinarySearch(Event123.Quests, quest) >= 0 || Array.BinarySearch(Event124.Quests, quest) >= 0;

    internal Event Rules { get; }
    internal uint Quest { get; }
    internal int Character { get; }
    internal int Wins { get; private set; }
    internal bool Crowned => Wins == 4;
    internal bool CardsOpen { get; set; }

    internal static uint EligibleStep(CharRow row, Event rules)
    {
        if (row == null || rules == null || row.Level < rules.Level) return 0;
        var active = CharStore.GetAcceptedQuests(row);
        var done = CharStore.GetCompletedQuests(row);
        return rules.Quests.FirstOrDefault(q => active.Contains(q) && !done.Contains(q) &&
            !CharStore.WisdomReady(row,q) && QuestCatalog.CharacterEligible(row,q) &&
            QuestCatalog.RequirementsMet(row,q));
    }

    internal SoulTournament(Event rules, uint quest, int character)
    {
        Rules = rules;
        Quest = quest;
        Character = character;

        // Each tournament map has exactly fifteen distinct NPCs. Draw a
        // bracket, then use each pair's relative weight for the other matches.
        var board = rules.Pool.Append(new Fighter(0, 0)).ToArray();
        Random.Shared.Shuffle(board);
        while (board.Length > 1)
        {
            rounds.Add(board);
            var next = new Fighter[board.Length / 2];
            for (int i = 0; i < next.Length; i++)
            {
                var left = board[2 * i];
                var right = board[2 * i + 1];
                if (left.Code == 0 || right.Code == 0)
                {
                    // This is a preview of the draw. Only a death report for
                    // the current opponent can advance the actual win counter.
                    opponents.Add(left.Code == 0 ? right : left);
                    next[i] = left.Code == 0 ? left : right;
                }
                else next[i] = Random.Shared.Next(left.Weight + right.Weight) < left.Weight ? left : right;
            }
            board = next;
        }
    }

    internal bool Current(GameSession s) => s.Authed && s.Selected?.Id == Character &&
        s.Account == s.Selected.AccountId && s.DungeonId == Rules.Dungeon && s.MapId == Rules.Map &&
        s.Phase == "Dungeon";

    internal bool Defeat(uint actor)
    {
        if (Crowned || actor != 401u + Wins) return false;
        Wins++;
        return true;
    }

    // N372 contains the whole 16/8/4/2 bracket followed by a separate list
    // of the four actual opponents. The client spawns each from that list.
    internal byte[] Bracket()
    {
        var packet = new List<byte>();
        Wire.PutU32(packet, Rules.Dungeon);
        packet.Add(2);
        packet.Add(1); // one participant per side
        for (byte round = 0; round < rounds.Count; round++)
        {
            var board = rounds[round];
            packet.Add(round);
            packet.Add((byte)board.Length);
            for (byte seat = 0; seat < board.Length; seat++)
            {
                packet.Add(seat);
                Wire.PutU32(packet, board[seat].Code);
                Wire.PutU16(packet, (ushort)board[seat].Weight);
            }
        }
        for (byte round = 0; round < opponents.Count; round++)
        {
            packet.Add(round);
            Wire.PutU16(packet, (ushort)(401 + round));
            Wire.PutU32(packet, opponents[round].Code);
            packet.Add(Rules.Level);
            packet.Add(0);
        }
        return packet.ToArray();
    }

    // N373 selects the one-room arena. Do not create a second copy of
    // the four opponents in the room's ordinary monster list.
    internal byte[] Arena()
    {
        var packet = new List<byte> { 0, 0 };
        Wire.PutU32(packet, (uint)Random.Shared.Next());
        packet.Add(0);
        packet.Add(1);
        Wire.PutU32(packet, Rules.Map);
        packet.AddRange(new byte[3]); // ordinary monsters, ground items, extras
        return packet.ToArray();
    }

    // The solo result reader uses the final pair of cards to signal a win.
    // Both faces point to the same guaranteed, already credited PVF reward.
    internal byte[] Result()
    {
        var packet = new List<byte> { (byte)Wins };
        Wire.PutU32(packet, PublicMatch ? PrizeExp : 0);
        packet.Add(0);
        packet.Add(0);
        if (Practice || !Crowned)
        {
            packet.Add(0); // No awakening-material cards in a training match.
            return packet.ToArray();
        }
        packet.Add(2);
        for (int i = 0; i < 2; i++)
        {
            Wire.PutU32(packet, Rules.Material);
            Wire.PutU32(packet, PublicMatch ? PrizeCount : 1);
            Wire.PutU16(packet, 0);
        }
        return packet.ToArray();
    }

    internal byte[] SelectCard(byte row, byte index)
    {
        if (row > 1 || index > 1 || !Crowned || !CardsOpen) return Packets.Fail(7);
        if (choices[row] == 255) choices[row] = index;
        return new byte[] {
            1, 2, Owner(0,0), Owner(0,1), 2, Owner(1,0), Owner(1,1)
        };
        byte Owner(int r, int card) => choices[r] == card ? (byte)0 : byte.MaxValue;
    }
}
