#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

internal sealed record EliteMember(int Character, int[] Skills);
internal sealed record EliteActor(int Slot, CharRow Role, Dictionary<int,(int Level,int Slot)> Skills);
internal sealed record EliteParty(int Group, EliteMember?[] Members)
{
    // mycharacters_apc_contents.etc has two playable groups on this PVF.
    // The client also has a third group for special content.
    internal static int GroupOf(uint dungeon) => dungeon switch
    {
        // The same type-71 ship also owns the linked CN courtyard DGN
        // sequence. All 20 floors explicitly initialize the APC system.
        9650 or 100000342 or 100000548 or (>=DarkDimensionCN.First and <=DarkDimensionCN.Last) => 1,
        (>= 100000447 and <= 100000476) or 100000527 or (>= 400001556 and <= 400001560) => 2,
        _ => 0
    };

    internal static bool Eligible(CharRow row) => row.Level == 100 && AdventureRules.Collectible(row);

    // C1718 writes a single 0x213-byte group. The owner occupies position 0,
    // followed by three selectable positions. Only normal characters are
    // resolved here. Event stand-ins have a different identifier and flag.
    private const int Size = 0x213;
    private const int GroupOffset = 0x0d;
    private const int CharacterOffset = 0x23;
    private const int SkillOffset = 0x33;
    private const int SkillsPerSlot = 30;
    internal static EliteParty? Read(ReadOnlySpan<byte> block)
    {
        if (block.Length != Size) return null;
        int group = BinaryPrimitives.ReadUInt16LittleEndian(block[GroupOffset..]);
        if (group is not (1 or 2)) return null;
        var members = new EliteMember?[3];
        for (int slot = 1; slot <= members.Length; slot++)
        {
            if (block[0x0f + slot] != 0) return null;
            int id = BinaryPrimitives.ReadInt32LittleEndian(block[(CharacterOffset + slot * 4)..]);
            if (id == -1) continue;
            if (id <= 0) return null;
            var skills = new List<int>();
            for (int i = 0; i < SkillsPerSlot; i++)
            {
                int offset = SkillOffset + 4 * (slot * SkillsPerSlot + i);
                int skill = BinaryPrimitives.ReadInt32LittleEndian(block[offset..]);
                if (skill == 0) continue;
                // This client iterates skill indices 0 through 511 and
                // then applies the 30 per-slot switches to the APC only.
                if (skill is < 0 or >= 512) return null;
                if (!skills.Contains(skill)) skills.Add(skill);
            }
            members[slot - 1] = new EliteMember(id, skills.ToArray());
        }
        return new(group, members);
    }

    internal static byte[] Notification(EliteParty[] groups)
    {
        var output = new byte[1 + groups.Length * Size];
        output[0] = (byte)groups.Length;
        for (int group = 0; group < groups.Length; group++)
        {
            var party = groups[group];
            var block = output.AsSpan(1 + group * Size, Size);
            BinaryPrimitives.WriteUInt16LittleEndian(block[GroupOffset..], (ushort)party.Group);
            block.Slice(CharacterOffset, 16).Fill(0xff);
            for (int slot = 1; slot <= 3; slot++)
            {
                if (party.Members[slot - 1] is not { } member) continue;
                BinaryPrimitives.WriteInt32LittleEndian(block[(CharacterOffset + slot * 4)..], member.Character);
                for (int i = 0; i < Math.Min(SkillsPerSlot, member.Skills.Length); i++)
                {
                    int offset = SkillOffset + 4 * (slot * SkillsPerSlot + i);
                    BinaryPrimitives.WriteInt32LittleEndian(block[offset..], member.Skills[i]);
                }
            }
        }
        return output;
    }
}

public sealed partial class CharStore
{
    private sealed class EliteSelections
    {
        public Dictionary<int, EliteParty> Groups { get; set; } = new();
        public int Day { get; set; }
        public Dictionary<int, int> Deployed { get; set; } = new();
    }

    private static EliteSelections EliteStateFor(AdventureAccount data)
    {
        var state = string.IsNullOrEmpty(data.EliteState) ? new EliteSelections()
            : JsonSerializer.Deserialize<EliteSelections>(data.EliteState) ?? new EliteSelections();
        int day = AdventureServiceDay();
        if (state.Day < day)
        {
            state.Day = day;
            state.Deployed.Clear();
        }
        return state;
    }

    private Dictionary<int,CharRow> EliteCandidates(string account) =>
        _file.Characters.Where(c => c.AccountId == account && EliteParty.Eligible(c)).ToDictionary(c => c.Id);

    private static EliteParty[] VisibleEliteParties(EliteSelections state, Dictionary<int,CharRow> roster)
    {
        // Preserve slot numbers when a character is deleted or loses eligibility.
        var parties = new EliteParty[2];
        var used = new HashSet<int>();
        for (int group = 1; group <= 2; ++group)
        {
            var members = new EliteMember?[3];
            var jobs = new HashSet<int>();
            if (state.Groups.TryGetValue(group, out var saved))
            {
                for (int i = 0; i < Math.Min(saved.Members.Length, members.Length); i++)
                {
                    var member = saved.Members[i];
                    if (member == null || !roster.TryGetValue(member.Character, out var actor) ||
                        state.Deployed.GetValueOrDefault(actor.Id, group) != group ||
                        used.Contains(actor.Id) || !jobs.Add(AdventureRules.Key(actor))) continue;
                    used.Add(actor.Id);
                    members[i] = member;
                }
            }
            parties[group - 1] = new(group, members);
        }
        return parties;
    }

    internal EliteParty[] EliteParties(string account)
    {
        lock (_gate)
            return VisibleEliteParties(EliteStateFor(AdventureData(account)), EliteCandidates(account));
    }

    internal EliteActor[] EliteActors(CharRow owner, EliteParty party)
    {
        lock (_gate)
        {
            var roster = EliteCandidates(owner.AccountId);
            var actors = new List<EliteActor>();
            for (int slot = 0; slot < party.Members.Length; slot++)
            {
                if (party.Members[slot] is not { } member ||
                    !roster.TryGetValue(member.Character, out var role) ||
                    role.Id is <= 0 or > ushort.MaxValue || role.Id == owner.Id ||
                    AdventureRules.Key(role) == AdventureRules.Key(owner)) continue;
                actors.Add(new EliteActor(slot, role, DisplaySkills(role)));
            }
            return actors.ToArray();
        }
    }

    internal bool SaveEliteParty(CharRow owner, EliteParty party)
    {
        if (PostgresUp || party.Group is not (1 or 2)) return false;
        lock (_gate)
        {
            string account = owner.AccountId;
            if (!_file.Characters.Any(c => c.AccountId == account && c.Id == owner.Id)) return false;
            var data = AdventureData(account);
            var state = EliteStateFor(data);
            var roster = EliteCandidates(account);
            var used = VisibleEliteParties(state, roster).Where(p => p.Group != party.Group)
                .SelectMany(p => p.Members).OfType<EliteMember>().Select(m => m.Character).ToHashSet();
            var jobs = new HashSet<int>();
            foreach (var member in party.Members.OfType<EliteMember>())
            {
                if (!roster.TryGetValue(member.Character, out var character) || !used.Add(character.Id) ||
                    !jobs.Add(AdventureRules.Key(character)) ||
                    state.Deployed.GetValueOrDefault(character.Id, party.Group) != party.Group) return false;
            }
            state.Groups[party.Group] = party;
            string serialized = JsonSerializer.Serialize(state);
            if (serialized != data.EliteState)
                SaveAdventureData(account, data with { EliteState = serialized });
            return true;
        }
    }

    // A preset is shared, but a deployed character stays bound until the
    // following 06:00 even if the user removes it from that preset.
    private static bool SoloRaidSquad(GameSession s)
    {
        // 开团会为独行玩家创建单人队伍。只有该角色本人实扣小队票并加载对应的图才登记。
        if (s.SpecialRunMembers != 1 || s.SpecialRunPartyId != s.PartyId) return false;
        var admission = s.DungeonId switch
        {
            >= 100000447 and <= 100000476 => s.Sirocco?.Admission,
            >= 400001556 and <= 400001560 => s.Ozma?.Admission,
            _ => null
        };
        return admission is { Paid: > 0, Members.Length: 1, Paths: RaidPath.SiroccoSquad or RaidPath.OzmaSquad }
            && admission.Members[0].Id == s.Selected?.Id && admission.Members[0].Owner == s.Account;
    }

    internal void NoteEliteDeployment(GameSession session)
    {
        int group = EliteParty.GroupOf(session.DungeonId);
        if (group == 0 || PostgresUp || session.LoadedEliteParty is not { } loaded ||
            loaded.Group != group || session.Selected is not { } owner || owner.AccountId != session.Account ||
            session.EliteOwner != owner.Id || session.PartyId != 0 && !SoloRaidSquad(session))
        {
            session.DarkRun?.ObserveGroup(session,null);
            return;
        }
        lock (_gate)
        {
            var data = AdventureData(owner.AccountId);
            var state = EliteStateFor(data);
            var roster = EliteCandidates(owner.AccountId);
            var saved = VisibleEliteParties(state, roster)[group - 1];
            bool changed = false;
            int present = 0;
            for (int i = 0; i < 3; i++)
            {
                if (saved.Members[i] is not { } member || loaded.Members[i]?.Character != member.Character ||
                    AdventureRules.Key(roster[member.Character]) == AdventureRules.Key(owner)) continue;
                if (member.Character != owner.Id) present++;
                changed |= state.Deployed.TryAdd(member.Character, group);
            }
            if (changed)
                SaveAdventureData(owner.AccountId, data with { EliteState = JsonSerializer.Serialize(state) });
            session.DarkRun?.ObserveGroup(session,group==1 && present==3 ? loaded : null);
        }
    }
}

public sealed partial class GameServer
{
    private async Task SendElitePartiesAsync(Stream stream, GameSession session)
    {
        if (session.Selected is not { } owner || owner.AccountId != session.Account) return;
        session.EliteOwner = owner.Id;
        session.LoadedEliteParty = null;
        await SendAsync(stream, session, 0, 1762,
            EliteParty.Notification(_store.EliteParties(owner.AccountId)), "adventure-elite1762");
    }

    private async Task SaveElitePartyAsync(Stream stream, GameSession session, byte[] body)
    {
        if (!CurrentPlayer(session) || session.Selected is not { } owner || owner.AccountId != session.Account)
            return;
        var party = EliteParty.Read(body);
        bool saved = session.Phase == "Town" && party != null && _store.SaveEliteParty(owner, party);
        if (saved && session.LoadedEliteParty?.Group == party!.Group)
            session.LoadedEliteParty = null;
        var groups = _store.EliteParties(owner.AccountId);
        var packet = EliteParty.Notification(groups);
        // C1718 has no separate result handler. Restore the authoritative
        // list on a refused edit, so local changes cannot survive on screen.
        await SendAsync(stream, session, 0, 1762, packet, saved ? "adventure-elite-save1762" : "adventure-elite-reset1762");
        if (!saved) return;
        // 已在小队频道内变更编组时同步可用支援，不能沿用进城时的空阵容。
        if (party!.Group == 2 && LoginChannelType(session) is 68 or 78)
            await LoadElitePartyAsync(stream,session,new byte[]{2,0});
        foreach (var peer in OtherAdventureMembers(session))
            if (peer.Phase == "Town")
                await SendToSessionAsync(peer, 0, 1762, packet, "adventure-elite-shared1762");
    }

    private async Task LoadElitePartyAsync(Stream stream, GameSession session, byte[] body)
    {
        session.LoadedEliteParty = null;
        int group = body.Length == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(body) : 0;
        int channelGroup = LoginChannelType(session) switch
        {
            71 when DarkShip(session) => 1,
            74 => 1,
            68 or 73 or 78 => 2,
            _ => 0
        };
        if (!CurrentPlayer(session) || session.Selected is not { } owner || owner.AccountId != session.Account ||
            group == 0 || group != channelGroup || owner.Id is <= 0 or > ushort.MaxValue)
        {
            await SendAsync(stream, session, 1, 1810, Packets.Fail(1), "adventure-elite-invalid");
            return;
        }
        var party = _store.EliteParties(owner.AccountId)[group - 1];
        var actors = _store.EliteActors(owner, party);
        var details = Packets.EliteCharacters((ushort)owner.Id, actors);
        if (details == null)
        {
            await SendAsync(stream, session, 1, 1810, Packets.Fail(1), "adventure-elite-details-invalid");
            return;
        }
        await SendAsync(stream, session, 1, 1810, Packets.Ack(), "adventure-elite-load1810");
        await SendAsync(stream, session, 0, 1382, details, "adventure-elite-details1382");
        await SendAsync(stream, session, 0, 1887, body, "adventure-elite-actors1887");
        session.EliteOwner = owner.Id;
        if (actors.Length == 0) return;
        var active = new EliteMember?[3];
        foreach (var actor in actors) active[actor.Slot] = party.Members[actor.Slot];
        session.LoadedEliteParty = new EliteParty(group, active);
    }
}
