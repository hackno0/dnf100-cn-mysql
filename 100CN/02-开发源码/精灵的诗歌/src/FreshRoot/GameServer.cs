using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
	private sealed record MoveOutcome(bool Ok, string Error, long ItemId, uint MoveValue, ushort DstSlot,
		bool MainBagChanged, bool WornChanged, List<int> AvatarBagSlotsChanged, bool RefreshEquipment = false);

	private sealed record TownView(uint Town, uint Area, int Port, HashSet<int> Peers);

	private readonly AppConfig _cfg;

    public ActivityControl Activities => _store.ActivitySwitches;

	private readonly CharStore _store;

	private readonly ConcurrentDictionary<int, GameSession> _online = new ConcurrentDictionary<int, GameSession>();

	private readonly FileLog _log;

	private readonly PartyHub _parties = new PartyHub();

	private int _peerCounter;

    private int _peerHandshakeSamples;

	private readonly AuthPending? _pending;
	private readonly ChannelTable? _table;
	private readonly ChannelHandoff? _handoff;
    internal RemotePeerRegistry? RemotePeers { get; init; }

	private readonly SemaphoreSlim _townGate = new SemaphoreSlim(1, 1);

	// Serialize local GM room clearing with client commands and dungeon timers.
	private readonly SemaphoreSlim _testCommandGate = new(1,1);
	private readonly AsyncLocal<bool> _testCommandContext = new();

	private readonly Dictionary<GameSession, TownView> _townViews = new Dictionary<GameSession, TownView>();

	public bool IsOnline(int charId)
	{
		return _online.ContainsKey(charId);
	}

	public bool IsInDungeon(int charId)
	{
		if (_online.TryGetValue(charId, out GameSession value))
		{
			return value.Phase == "Dungeon";
		}
		return false;
	}

	private void RegisterOnline(GameSession s)
	{
		if ((object)s.Selected != null)
		{
			if (!string.Equals(s.Selected.AccountId, s.Account, StringComparison.Ordinal))
			{
				throw new InvalidOperationException("Selected character does not belong to the authenticated account");
			}
			if (!_online.TryAdd(s.Selected.Id, s) && (!_online.TryGetValue(s.Selected.Id, out GameSession value) || value != s))
			{
				throw new InvalidOperationException("Character already has an active session; close the old client before logging in again");
			}
			_store.MarkAradConnection(s.Account, s.Selected.Id, true);
			_log.Write($"DIAG online-character account={s.Account} char={s.Selected.Id} port={s.GamePort}");
		}
	}

	private int[] UnregisterOnline(GameSession s)
	{
        var removed=new List<int>();
        ClearGuildInvitations(s);
        if (_clocks03.TryGetValue(s,out var previousClock))
        {
            previousClock.PixelBeforeLogin=null;
            previousClock.ClearPixelView();
        }
        LeaveExpedition(s);
        s.Expedition=null;
        s.ExpeditionView=null;
        s.SanctuaryRun = null;
        s.Gathering = null;
        s.DarkRun = null;
        s.Abaddon = null;
        s.Altar = null;
        s.Grave = null;
        s.Grief = null;
        s.SoulRush = null;
        s.Dazzle = null;
        s.DazzlePage = null;
        s.Land = null;
        s.Neo = null;
        s.AssaultPotionClears = 0;
        s.AssaultPotionReadyAt = 0;
        s.JoannPotion = s.JoannReadyAt = 0;
        s.JoannPotionClears = 0;
        s.PortableAmplifyReadyAt = 0;
        s.DanjinTownSpeedUntil = 0;
        s.ElfRing=null;
        s.ElfRingAccount=null;
        s.PotionReadyAt.Clear();
		foreach (KeyValuePair<int, GameSession> item in _online)
		{
			if (item.Value == s)
			{
                LeaveRest(s,item.Key);
				if (_online.TryRemove(item.Key, out GameSession _)) {
					_store.MarkAradConnection(s.Account, item.Key, false);removed.Add(item.Key);
                }
			}
		}
        return removed.ToArray();
	}

	public GameServer(AppConfig cfg, CharStore store, FileLog log, AuthPending? pending = null, ChannelTable? table = null, ChannelHandoff? handoff = null)
	{
		_cfg = cfg;
		_store = store;
		_log = log;
		_pending = pending;
		_table = table;
		_handoff = handoff;
		// 固定数据在本进程只准备一次。监听与就绪流程无需等待，也不读取账号或角色。
		if (Interlocked.Exchange(ref _preparingEntries, 1) == 0)
			_ = Task.Run(() => PrepareEntryData(log));
	}

	private static int _preparingEntries;
	private static void PrepareEntryData(FileLog log)
	{
		long start = Environment.TickCount64;
		try
		{
			// Packets 的静态构造函数同时装入普通房间和扩展房间。
			System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Packets).TypeHandle);
			// 普通选图也要排除活动专用图。预先建立目录，避免首次进图再解压未央资料。
			_ = MiangCatalog.Current;
			System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(ElfForest).TypeHandle);
			SpecialDungeons.PrepareIndex();
			BladeSongDungeons.PrepareIndex();
			SirocoQuestChain.PrepareIndexes();
			QuestCatalog.PrepareIndex();
			EpicQuests.PrepareEntryIndexes();
			log.Write($"entry indexes ready in {Environment.TickCount64-start} ms");
		}
		catch (Exception e)
		{
			log.Write($"entry indexes not ready: {e.GetType().Name} {e.Message}");
		}
	}

	public async Task RunAsync(TcpListener listener, CancellationToken ct)
	{
		var connections = new ConnectionTasks(_log, "game", ct);
		while (!ct.IsCancellationRequested)
		{
			TcpClient client;
			try
			{
				client = await listener.AcceptTcpClientAsync(ct);
			}
			catch (OperationCanceledException)
			{
				break;
			}
			connections.Track(HandleAsync(client, ct));
		}
		await connections.DrainAsync();
	}

	private async Task HandleAsync(TcpClient client, CancellationToken ct)
	{
		using (client)
		{
            var remoteOwner = RemotePeers?.Find(client.Client);
            if (RemotePeers != null && remoteOwner == null) return;
			NetworkStream stream = client.GetStream();
			string remote = client.Client.RemoteEndPoint?.ToString() ?? "?";
			GameSession session = new GameSession
			{
				Stream = stream,
                RemoteAddress = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString(),
				GamePort = ((IPEndPoint)client.Client.LocalEndPoint).Port
			};
			try
			{
				_ = 3;
				try
				{
					int peerId = (session.Peer = Interlocked.Increment(ref _peerCounter));
					session.IsLoopback = remoteOwner == null && IPAddress.IsLoopback(((IPEndPoint)client.Client.RemoteEndPoint).Address);
            if (session.IsLoopback) client.NoDelay = true;
					session.Account = null;
					session.Authed = false;
                    session.LoginClient = SoloLogin.GameClient(client.Client);
                    bool retryLoginOwner = session.IsLoopback && session.LoginClient == null;
                    if (remoteOwner != null) {
                        session.Account = remoteOwner.Account;
                        session.Authed = true;
                        session.Mac = string.Empty;
                        session.ChannelReconnect = remoteOwner.Reconnect;
                        session.Roster = _store.ListCharacters(remoteOwner.Account);
                        _log.Write("DIAG session-account from=authenticated-remote-transport");
                    }
					await SendAsync(stream, session, 1, 1, Packets.LoginBody(peerId, _cfg.PublicAddress, _cfg.RelayPort, LoginChannelType(session)), "login54-connect");
					while (!ct.IsCancellationRequested)
					{
						                        var pendingFrame=Wire.ReadClientFrameAsync(stream,ct);
                        while(!pendingFrame.IsCompleted){await Task.WhenAny(pendingFrame,Task.Delay(500,ct));ct.ThrowIfCancellationRequested();
                            if(!pendingFrame.IsCompleted) await CheckLoginWaitAsync(stream, session);
                            if(!pendingFrame.IsCompleted)await MaybeAutomaticCardAsync(stream,session,DateTimeOffset.UtcNow);if(!pendingFrame.IsCompleted)await MaybePublishOculusAsync(session,DateTimeOffset.UtcNow);if(!pendingFrame.IsCompleted)await MaybePublishExileAsync(session,DateTimeOffset.UtcNow);}
                        byte[] incomingFrame=await pendingFrame;
                        (byte, ushort, ushort, byte[]) tuple;
                        try { tuple = Wire.DecodeClient(incomingFrame); }
                        catch (InvalidDataException failure) when (!session.Authed && failure.Message == "invalid packet checksum")
                        {
                            if (Interlocked.Increment(ref _peerHandshakeSamples) <= 16)
                                _log.Write($"DIAG peer-handshake-header remote={remote} localPort={session.GamePort} frameBytes={incomingFrame.Length} header13={Convert.ToHexString(incomingFrame.AsSpan(0,13))} calculated={Wire.Checksum(incomingFrame.AsSpan(11)):X8}");
                            throw;
                        }
						ushort op = tuple.Item2;
                        if (op == 37) session.RoomLoad?.Received();
						byte[] body = tuple.Item4;
                        if (retryLoginOwner) RecheckLoginOwner(session, op, ref retryLoginOwner);
                        if (_clocks03.TryGetValue(session,out var activityInput))
                            activityInput.BeginActivityFrame(op,incomingFrame.Length);
                        if(session.EpicMachineOpens.Count>0)++session.EpicMachineFrame;
                        if(op is 780 or 1409 or 1411 or 1412)session.EpicMachineSeq=tuple.Item3;
                        if (op == 33) session.TrialSequence = tuple.Item3;
						_log.LogOp("C2S", "game", op, body.Length, "from=" + remote + " account=" + (session.Account ?? "-"));
						await RefreshDailyFatigueAsync(stream,session);
                        TracePlayerInteraction(session, op, body);
                        await ReconcileTicketProjectionAsync(stream, session, op);
                        await DispatchAsync(stream, session, remote, op, body);
                        await CheckLoginWaitAsync(stream, session);
                    await SyncTownPresenceAsync(session, op, body);
                    await CompleteInitialTownAppearanceAsync(stream, session, op, body);
					}
				}
				catch (Exception ex) when ((ex is IOException || ex is OperationCanceledException || ex is InvalidDataException) ? true : false)
				{
					_log.Write($"game session closed {remote} account={session.Account ?? "-"} {ex.Message}");
				}
				catch (Exception ex2)
				{
					_log.Write($"DIAG game session handler error {remote} account={session.Account ?? "-"} {ex2}");
				}
			}
			finally
			{
                RememberPublicTown(session);
                try { await RecordFestivalTimeAsync(session,leaving:true); }
                catch (Exception ex) { _log.Write("event-playtime-close "+ex.GetType().Name); }
                await ClearPlayerTradeAsync(session);
				await TryIssueDamagedCompassMailAsync(session);
				session.Stream = null;
                await ClearPartyOnDisconnectAsync(session);
				foreach(int removed in UnregisterOnline(session))await RefreshFriendPresenceAsync(removed);
				await SyncTownPresenceAsync(session, 0, Array.Empty<byte>(), disconnected: true);
			}
		}
	}

    // Keep active and completed quest notifications ordered under one send deadline.
    private Task SendQuestSnapshotAsync(Stream stream, GameSession s, CharRow row,
        byte[] active, string activeTag, string completedTag) =>
        SendPacketsAsync(stream,s,0,561,active,activeTag,false,QuestCatalog.Completed(row),completedTag);

    private Task SendAsync(Stream stream, GameSession s, byte cls, ushort op, byte[] body, string what, bool compressed = false)
    {
        if(cls==0 && op==561 && !compressed && body is [0,0,0,0] && s.Selected is {} row)
            return SendQuestSnapshotAsync(stream,s,row,body,what,"empty-active-completed342");
        return SendPacketsAsync(stream,s,cls,op,body,what,compressed);
    }

    private async Task SendPacketsAsync(Stream stream, GameSession s, byte cls, ushort op, byte[] body,
        string what, bool compressed, byte[] completed=null, string completedTag=null)
    {
        if(s.TransportFailed && _nativeCommandSession.Value is {} caller && caller!=s)return;
        try{await WriteNativeAsync(stream,s,cls,op,body,what,compressed,completed,completedTag);}
        catch(Exception error)when(error is IOException or ObjectDisposedException && s.TransportFailed &&
            _nativeCommandSession.Value is {} owner && owner!=s)
        {
            _log.Write($"native-peer-delivery-failed opcode={op} char={s.Selected?.Id} origin={owner.Selected?.Id}");
        }
	}

	private async Task SendToSessionAsync(GameSession target, byte cls, ushort op, byte[] body, string what)
	{
		Stream stream = target.Stream;
		if (stream == null)
		{
			return;
		}
		try
		{
			await SendAsync(stream, target, cls, op, body, what);
		}
		catch (Exception ex) when ((ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException) ? true : false)
		{
			_log.Write($"DIAG udp-send-to char={target.Selected?.Id} op={op} failed: {ex.Message}");
		}
	}

	private async Task RefreshPartyEndpointsAsync(GameSession reporter, bool includeHosts = true)
	{
		if (reporter.PartyId == 0)
		{
			return;
		}
		List<(string, uint)> members = _parties.Members(reporter.PartyId);
		if (members.Count == 0)
		{
			return;
		}
		foreach (var item3 in members)
		{
			uint item = item3.Item2;
			if (!_online.TryGetValue((int)item, out GameSession target) || target.Stream == null)
			{
				continue;
			}
			List<(ushort, PartyUdp.UdpEndpoint, uint, byte)> list = new List<(ushort, PartyUdp.UdpEndpoint, uint, byte)>();
			foreach (var item4 in members)
			{
				uint item2 = item4.Item2;
				if (item2 == item || !_online.TryGetValue((int)item2, out GameSession value) || (object)value.UdpEndpoint == null)
				{
					continue;
				}
				PartyUdp.UdpEndpoint udpEndpoint = value.UdpEndpoint;
				if (udpEndpoint.PortWord != 0 && SameUdpContext(target, value) && value.Peer != 0)
				{
					list.Add(((ushort)item2, udpEndpoint, (uint)value.Peer, TownStamina(RestLeft(value))));
					if (list.Count >= 4)
					{
						break;
					}
				}
			}
			if (list.Count > 0)
			{
				_log.Write($"DIAG party-endpoint-map toChar={target.Selected?.Id} toPeer={target.Peer} party={target.PartyId} port={target.GamePort} peers=[{string.Join(",",list.Select(p=>$"char={p.Item1}:field={p.Item3}"))}]");
                await SendToSessionAsync(target, 0, 11, PartyUdp.BuildPeers11(list), "udp-peers-11");
			}
			if (includeHosts) await SendPartyHostAsync(target, members);
			target = null;
		}
	}

    private async Task SendPartyHostAsync(GameSession target, List<(string, uint)> members, bool initializeScene=false)
    {
        byte slot = HostSlotFor(target, members);
        if (!initializeScene && target.LastUdpHostSlot == slot) return;
        target.LastUdpHostSlot = slot;
        await SendToSessionAsync(target, 0, 26, PartyUdp.BuildHost26(slot), "udp-host-26");
    }

	private static bool SameUdpContext(GameSession a, GameSession b)
	{
		bool flag = a.Phase == "Dungeon";
		bool flag2 = b.Phase == "Dungeon";
		if (flag != flag2)
		{
			return false;
		}
		if (flag && a.DungeonId != b.DungeonId)
		{
			return false;
		}
		return true;
	}

	private byte HostSlotFor(GameSession target, List<(string Account, uint CharId)> members)
	{
        // N26 also enters the native leader-announcement branch when its slot
        // differs from the party leader. Independent room occupancy must never
        // elect a different party-wide UDP host; keep the same selection as N9.

		byte b = 0;
		while (b < members.Count && b <= 3)
		{
			uint item = members[b].CharId;
			if (_online.TryGetValue((int)item, out GameSession value) &&
                (target.SpecialRunPartyId == target.PartyId && target.PartyId != 0 || SameUdpContext(target, value)))
			{
				return b;
			}
			b++;
		}
		return 0;
	}

	private void MarkTutorialFinished(GameSession s)
	{
		if ((object)s.Selected == null || s.Account == null || CharStore.IsTutorialFinished(s.Selected))
		{
			return;
		}
		CharRow updated = _store.SetTutorialFinished(s.Account, s.Selected.Id);
		if ((object)updated == null)
		{
			_log.Write($"DIAG tutorial-finished FAILED char={s.Selected.Id} name={s.Selected.Name}");
			return;
		}
		s.Selected = updated;
		int num = s.Roster.FindIndex((CharRow c) => c.Id == updated.Id);
		if (num >= 0)
		{
			s.Roster[num] = updated;
		}
		_log.Write($"DIAG tutorial-finished char={updated.Id} name={updated.Name} account={s.Account}");
	}

	private bool PersistAcceptedQuests(GameSession s)
	{
		if ((object)s.Selected == null || s.Account == null)
		{
			return false;
		}
		CharRow updated = _store.CommitQuestList(s.Selected, s.AcceptedQuests);
		if ((object)updated == null)
		{
			_log.Write($"DIAG persist-quests FAILED char={s.Selected.Id} name={s.Selected.Name}");
			s.AcceptedQuests = CharStore.GetAcceptedQuests(s.Selected);
			return false;
		}
		ApplyTicketRow(s, updated);
		return true;
	}

	private static int AvailableSp(GameSession s, int level)
	{
		return (int)Math.Max(0L, CharStore.PanelSp(s.Selected,level) - (((object)s.Selected == null) ? 0 : CharStore.GetSpSpent(s.Selected)));
	}

	private List<(int Slot, int Skill, int Level)> SkillList(GameSession s)
	{
		if ((object)s.Selected == null)
		{
			return Packets.DefaultSkills.Select(((ushort Slot, uint Skill, ushort Level) d) => ((int, int, int))(d.Slot, (int)d.Skill, d.Level)).ToList();
		}
		return (from kv in _store.DisplaySkills(s.Selected)
			orderby kv.Value.Slot
			select (Slot: kv.Value.Slot, Key: kv.Key, Level: kv.Value.Level)).ToList();
	}

	private async Task SendRosterAsync(Stream stream, GameSession s, List<CharRow>? roster = null)
	{
		s.Roster = roster ?? _store.ListCharacters(s.Account);
		// DIAG blade-song-convert: 满100/活动结束未满100的活动角色在名单阶段转正常（幂等）。
		BladeSongConvertRoster(s);
        bool primed = await PrimeRosterAdventureAsync(stream, s);
		await SendAsync(stream, s, 0, 2, Packets.Roster(s.Roster, _cfg.RosterSlots), "roster");
        await SendAccountOptionsAsync(stream,s);
		await PublishActivityDisplayAsync(stream,s,"roster-activities108");
		await SendAsync(stream, s, 0, 1588, BladeSongRosterBody(s), "roster-bladesong1588"); // 成长加速作战选角，关闭时保留原空包
		await PublishPrivilegeRosterAsync(stream,s);
        if (!primed) await SendAdventureNameAsync(stream, s);
        await SendRosterImagesAsync(stream,s);
	}

	private static void FillMode0Shoulder(byte[] b, GameSession s)
	{
		if ((object)s.Selected != null)
		{
			(int, uint) tuple = CharStore.GetEquipment(s.Selected).FirstOrDefault(((int EquipSlot, uint ItemId) e) => e.EquipSlot == 17);
			if (tuple.Item2 != 0)
			{
				Array.Copy(BitConverter.GetBytes(tuple.Item2), 0, b, 487, 4);
			}
		}
	}

	private static byte[] FillTownAvatarSummary(byte[] packet, GameSession session)
    {
        if (session.Selected == null) return packet;
        // The frozen Mode0 has a bounded name followed by job/grow/level/reserved,
        // a count byte, then fourteen 25-byte appearance summaries.
        if (packet.Length < 151) throw new InvalidDataException("Truncated town appearance header");
        uint nameBytes = BitConverter.ToUInt32(packet, 147);
        if (nameBytes > 128) throw new InvalidDataException("Invalid town appearance name length");
        int countOffset = checked(151 + (int)nameBytes + 5);
        int rows = countOffset + 1;
        if (rows + 14 * 25 > packet.Length || packet[countOffset] != 14)
            throw new InvalidDataException("Unexpected town appearance summary layout");
        for (int slot = 0; slot < 14; slot++)
            if (packet[rows + slot * 25] != slot)
                throw new InvalidDataException("Unexpected town appearance slot ordering");
        var avatars = new Dictionary<int, uint>();
        foreach (var item in CharStore.GetEquipment(session.Selected))
            if (((item.EquipSlot >= 0 && item.EquipSlot <= 11) || item.EquipSlot is 17 or 24) && item.ItemId != 0)
                avatars[CharStore.ActorSlotForEquipSlot(item.EquipSlot)] = item.ItemId;
        foreach (var item in CharStore.GetWornAvatars(session.Selected))
            if (item.Slot >= 0 && item.Slot <= 11 && item.ItemId > 0 && item.ItemId < uint.MaxValue)
                avatars[item.Slot] = (uint)item.ItemId;
        for (int slot = 0; slot < 14; slot++)
            BitConverter.GetBytes(avatars.TryGetValue(slot, out uint item) ? item : uint.MaxValue)
                .CopyTo(packet, rows + slot * 25 + 1);
        // Client 0x3365760 reads a separate visual item at row+12. For slot 9,
        // a positive visual item also requires a length-prefixed payload after
        // row+19 (0x33658db..0x33658f9 -> 0x35f9f50 -> 0x4954320).
        if (avatars.TryGetValue(9, out uint aura) && aura > 0 && aura < uint.MaxValue)
        {
            int auraRow = rows + 9 * 25;
            BitConverter.GetBytes(aura).CopyTo(packet, auraRow + 12);
            int insert = auraRow + 20;
            byte[] expanded = new byte[packet.Length + 4];
            packet.AsSpan(0, insert).CopyTo(expanded);
            // Empty visual payload: uint32 byte length = 0.
            packet.AsSpan(insert).CopyTo(expanded.AsSpan(insert + 4));
            return expanded;
        }
        return packet;
    }

    private static byte[] FillActorName(byte[] packet, GameSession session)
    {
        if (session.Selected == null) return packet;
        if (packet.Length < 151) throw new InvalidDataException("Truncated actor name header");
        int oldLength = checked((int)BitConverter.ToUInt32(packet, 147));
        if (oldLength > 128 || oldLength > packet.Length - 151)
            throw new InvalidDataException("Invalid actor name layout");
        byte[] name = Encoding.GetEncoding(54936).GetBytes(session.Selected.Name);
        if (name.Length == 0 || name.Length > 128)
            throw new InvalidDataException("Invalid selected character name");
        byte[] result = new byte[packet.Length - oldLength + name.Length];
        Array.Copy(packet, 0, result, 0, 147);
        BitConverter.GetBytes((uint)name.Length).CopyTo(result, 147);
        name.CopyTo(result, 151);
        Array.Copy(packet, 151 + oldLength, result, 151 + name.Length, packet.Length - 151 - oldLength);
        return result;
    }

    private byte[] UserInfo637For(GameSession s, byte phase, bool peer = false)
	{
		byte[] array = S100LogBytes.TownUserInfo637.ToArray();
        FillUserChannel(array, s);
        Packets.WriteSceneAdventureName(array,s.AdventureGroup);
		ushort num = (ushort)(s.Selected?.Id ?? 0);
		array[145] = (byte)(num & 0xFF);
		array[146] = (byte)(num >> 8);
		array[15] = 0; // raw profile reservation-event flag, not character level.
        array[155]=(byte)(s.Selected?.Job??0);array[156]=s.Selected==null?(byte)0:CharStore.GetGrowType(s.Selected);
        byte value = (array[157] = (byte)(s.Selected?.Level ?? 1));
		FillMode0Shoulder(array, s);
        ExpertJobs.WriteScene(array, s.Selected);
        WriteExpeditionDisguise(array,s);
        WriteSpeechStanding(array,s);
        WriteSceneMood(array, s.Selected);
        WriteSceneNameTag(array, s.Selected);
        WriteAccelerationLimit(array, s);
        WriteScenePerks(array,s.Perks);
        array[103]=(byte)(FestivalDiscount(s) ? 1 : 0); // N2 mode 0, profile +0x62 (personal entitlement)
        WriteBeastSummary(array,s,dungeon:false);
        SkinStorage.WriteAppearance(array,s.Selected);
        array = FillTownAvatarSummary(array, s);
        if(s.Selected!=null)array=PetInventory.Scene(array,s.Selected);
        if(s.Selected!=null)array=AvatarTintRows.Scene(array,s.Selected);
		_log.Write($"DIAG userinfo637 id={num} level={value} phase={phase} name={s.Selected?.Name}");
		byte[] result637 = FillActorName(array, s);
		// Noti 2 Mode 0 (0x14336A4AC..0x14336A526) compares packet[3]/packet[4] against
		// Noti 1 CHANNELINFO group/id (0x148D90CD8/0x148D90CE0); only an exact match
		// inserts the peer into Table A (0x143A88DE0) read by Noti 24 (AREA_USERS) and Noti 22.
		if (peer) { _log.Write($"DIAG userinfo637-peer-A id={num} b3={result637[3]} b4={result637[4]}"); }
		return result637;
	}

	private byte[] DungeonUserInfo637For(GameSession s, bool peer = false)
	{
		byte[] array = S100LogBytes.DungeonOp2_637.ToArray();
        FillUserChannel(array, s);
        Packets.WriteSceneAdventureName(array,s.AdventureGroup);
		ushort num = (ushort)(s.Selected?.Id ?? 0);
		array[145] = (byte)(num & 0xFF);
		array[146] = (byte)(num >> 8);
		array[15] = 0; // raw profile reservation-event flag, not character level.
        array[155]=(byte)(s.Selected?.Job??0);array[156]=s.Selected==null?(byte)0:CharStore.GetGrowType(s.Selected);
        byte value = (array[157] = (byte)(s.Selected?.Level ?? 1));
		FillMode0Shoulder(array, s);
        ExpertJobs.WriteScene(array, s.Selected);
        WriteExpeditionDisguise(array,s);
        WriteSpeechStanding(array,s);
        WriteSceneMood(array, s.Selected);
        WriteSceneNameTag(array, s.Selected);
        WriteAccelerationLimit(array, s);
        WriteScenePerks(array,s.Perks);
        array[103]=(byte)(FestivalDiscount(s) ? 1 : 0); // N2 mode 0, profile +0x62 (personal entitlement)
        WriteBeastSummary(array,s,dungeon:true);
        SkinStorage.WriteAppearance(array,s.Selected);
        array=FillTownAvatarSummary(array,s);
        if(s.Selected!=null)array=PetInventory.Scene(array,s.Selected);
        if(s.Selected!=null)array=AvatarTintRows.Scene(array,s.Selected);
		_log.Write($"DIAG dungeon-userinfo637 id={num} level={value} name={s.Selected?.Name}");
		byte[] result637 = FillActorName(array, s);
		if (peer) { _log.Write($"DIAG dungeon-userinfo637-peer-A id={num} b3={result637[3]} b4={result637[4]}"); }
		return result637;
	}

	private byte[] DungeonUserInfo549For(GameSession s)
	{
		IReadOnlyList<(int, uint)> readOnlyList = (((object)s.Selected == null) ? CharStore.StarterEquipmentForJob(0) : CharStore.EquipmentForClient(s.Selected));
		List<(int, int)> list = Mode1SkillsFor(s);
		ulong num = (((object)s.Selected == null) ? 0 : CharStore.GetExp(s.Selected));
        var combatCraft=CharStore.GetCraftState(s.Selected);
        var combatEquipment=readOnlyList;
        var jewelBattle=PrepareJewelBattle03(s,combatEquipment,list,combatCraft);
        ApplyCrowFollowerBonus(s,jewelBattle,combatEquipment,combatCraft);
		byte[] array = Packets.Mode1Dynamic(combatEquipment, list, num, S100LogBytes.DungeonOp2_549, ((object)s.Selected == null) ? null : CharStore.GetWornAvatars(s.Selected), CharStore.GetUnsealed(s.Selected), s.Selected?.Job ?? 0, s.Selected?.Level ?? 1, (object)s.Selected == null ? 0 : CharStore.GetGrowType(s.Selected), CharStore.GetEquipSlotStat(s.Selected),combatCraft,CharStore.GetDurability(s.Selected),CharStore.GetChangeAbility(s.Selected),adventureLevel:NativeAdventureLevelFor(s));
        ApplyJewelSpeeds03(array,jewelBattle);
        ApplyTownRest(s,array);
        WriteActorNameTag(array,list.Count,s.Selected);
        FillUserChannel(array, s);
		if(s.Selected!=null){array=PetInventory.Actor(array,s.Selected);array=InjectTalismansAndRunesIntoMode1(array,s.Selected);}
        if(s.Selected!=null)array=AvatarTintRows.Actor(array,s.Selected);
        ushort num2 = (ushort)(s.Selected?.Id ?? 0);
		array[26] = (byte)(num2 & 0xFF);
		array[27] = (byte)(num2 >> 8);
		_log.Write($"DIAG dungeon-userinfo549 id={num2} name={s.Selected?.Name} equip={readOnlyList.Count} exp={num} skills=[{string.Join(",", list.Select(((int Skill, int Level) x) => $"{x.Skill}:{x.Level}"))}]");
		_log.Write($"DIAG fix-stat-recalc id={num2} job={s.Selected?.Job ?? 0} level={s.Selected?.Level ?? 1} grow={((object)s.Selected == null ? 0 : CharStore.GetGrowType(s.Selected))} hp={BitConverter.ToUInt32(array, 40)} mp={BitConverter.ToUInt32(array, 44)} physAtk={BitConverter.ToUInt16(array, 48)} physDef={BitConverter.ToUInt16(array, 50)}");
		return array;
	}

	// Mode0 can destroy an existing scene actor. For the independent throne,
	// publish profiles only to the transitioning client before its N29.
	private async Task SendPreMap29PeersAsync(GameSession s){
	 if(s.PartyId==0||s.Selected==null)return;
	 foreach(var m in _parties.Members(s.PartyId)){
	  if(m.Item2==(uint)s.Selected.Id)continue;
	  if(!_online.TryGetValue((int)m.Item2,out var p))continue;
	  if(!CurrentPlayer(p)||p.Account!=m.Item1||p.PartyId!=s.PartyId||p.GamePort!=s.GamePort||p.Stream==null||p.Selected==null)continue;
	  if(!IsIndependentThrone(s)&&(p.DungeonId!=s.DungeonId||p.MapId!=s.MapId))continue;
	  if(p.Phase!="DungeonSelect"&&p.Phase!="Dungeon"&&!(IsIndependentThrone(s)&&p.Phase=="Town"))continue;
	  await SendToSessionAsync(s,0,2,DungeonUserInfo637For(p, peer: true),"pre29-peer0");
	  await SendToSessionAsync(s,0,2,DungeonUserInfo549For(p),"pre29-peer1");
	  if(!IsIndependentThrone(s)){
	   await SendToSessionAsync(p,0,2,DungeonUserInfo637For(s, peer: true),"pre29-peer0");
	   await SendToSessionAsync(p,0,2,DungeonUserInfo549For(s),"pre29-peer1");
	  }
	  _log.Write($"DIAG pre29-peers s={s.Selected.Id} peer={p.Selected.Id} dungeon={s.DungeonId} map={s.MapId}");
	 }
	}

    private byte[] SelectedUserInfo549For(GameSession s)
    {
        // This initial Mode1 carries no equipment, but the same native level.
        var actor=s.Selected;
        var profile=Packets.Mode1Dynamic(Array.Empty<(int,uint)>(),Mode1SkillsFor(s),
            CharStore.GetExp(actor),S100LogBytes.DungeonOp2_549,null,null,actor.Job,actor.Level,
            CharStore.GetGrowType(actor),CharStore.GetEquipSlotStat(actor),adventureLevel:NativeAdventureLevelFor(s));
        FillUserChannel(profile,s);
        BitConverter.GetBytes(checked((ushort)actor.Id)).CopyTo(profile,26);
        return profile;
    }

	private byte[] TownUserInfo549For(GameSession s)
	{
		IReadOnlyList<(int, uint)> readOnlyList = (((object)s.Selected == null) ? CharStore.StarterEquipmentForJob(0) : CharStore.EquipmentForClient(s.Selected));
		List<(int, int)> list = Mode1SkillsFor(s);
		ulong num = (((object)s.Selected == null) ? 0 : CharStore.GetExp(s.Selected));
		byte[] array = Packets.Mode1Dynamic(readOnlyList, list, num, S100LogBytes.TownUserInfo549, ((object)s.Selected == null) ? null : CharStore.GetWornAvatars(s.Selected), CharStore.GetUnsealed(s.Selected), s.Selected?.Job ?? 0, s.Selected?.Level ?? 1, (object)s.Selected == null ? 0 : CharStore.GetGrowType(s.Selected), CharStore.GetEquipSlotStat(s.Selected),CharStore.GetCraftState(s.Selected),CharStore.GetDurability(s.Selected),CharStore.GetChangeAbility(s.Selected),adventureLevel:NativeAdventureLevelFor(s));
        ApplyTownJewel03(s,array);
        ApplyTownRest(s,array);
        WriteActorNameTag(array,list.Count,s.Selected);
        FillUserChannel(array, s);
		if(s.Selected!=null){array=PetInventory.Actor(array,s.Selected);array=InjectTalismansAndRunesIntoMode1(array,s.Selected);}
        if(s.Selected!=null)array=AvatarTintRows.Actor(array,s.Selected);
        ushort num2 = (ushort)(s.Selected?.Id ?? 0);
		array[26] = (byte)(num2 & 0xFF);
		array[27] = (byte)(num2 >> 8);
		_log.Write($"DIAG town-userinfo549 id={num2} name={s.Selected?.Name} equip={readOnlyList.Count} exp={num} skills=[{string.Join(",", list.Select(((int Skill, int Level) x) => $"{x.Skill}:{x.Level}"))}]");
		_log.Write($"DIAG fix-stat-recalc id={num2} job={s.Selected?.Job ?? 0} level={s.Selected?.Level ?? 1} grow={((object)s.Selected == null ? 0 : CharStore.GetGrowType(s.Selected))} hp={BitConverter.ToUInt32(array, 40)} mp={BitConverter.ToUInt32(array, 44)} physAtk={BitConverter.ToUInt16(array, 48)} physDef={BitConverter.ToUInt16(array, 50)}");
		return array;
	}

	private List<(int Skill, int Level)> Mode1SkillsFor(GameSession s)
	{
		if ((object)s.Selected == null)
		{
			return (from t in SkillCatalog.InitialSkills
				orderby t[0]
				select (t[0], t[1])).ToList();
		}
		return (from kv in _store.DisplaySkills(s.Selected)
			orderby kv.Key
			select (Key: kv.Key, Level: kv.Value.Level)).ToList();
	}

	private static byte[] FatiguePacketFor(GameSession s)
	{
		int num = (((object)s.Selected == null) ? 156 : CharStore.GetFatigue(s.Selected));
		int num2 = (((object)s.Selected == null) ? 156 : CharStore.GetFatigueLimit(s.Selected));
		return Packets.Fatigue(num2 - num, num2);
	}

    private void FillUserChannel(byte[] packet, GameSession session)
    {
        var channel = ChannelOp1For(session);
        packet[3] = channel[7];
        packet[4] = channel[9];
    }

	private byte[] ChannelOp1For(GameSession s)
	{
		// N1 carries the current channel and the shared client time reference.
		// Keep the template and its 24-byte protobuf body unchanged in size.
		byte[] array = S100LogBytes.SelectOp1_28.ToArray();
		uint group = 99;
		uint id = 14;
		if (_table != null && _table.TryGetChannelByPort(s.GamePort, out uint g, out uint i) && g <= 255 && i <= 255)
		{
			group = g;
			id = i;
		}
		array[7] = (byte)group;
		array[9] = (byte)id;
        // Field 11 (0x58) is a five-byte varint in this build. The original
        // captured time would make a finished recipe look weeks away.
        uint seconds=checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if(array.Length==28 && array[12]==0x58 && seconds>=1u<<28)
        {
            for(int pos=13;pos<17;pos++)
            {
                array[pos]=(byte)(0x80u | (seconds&0x7Fu));
                seconds>>=7;
            }
            array[17]=(byte)seconds;
        }
		return array;
	}

	private async Task SelectBurstAsync(Stream stream, GameSession s)
	{
        if(s.Selected!=null)ApplyTicketRow(s,_store.NormalizeAvatarOptions(s.Selected)??s.Selected);
        await RefreshDailyFatigueAsync(stream,s);
		// Client clears EventMgr+0x38 (0x0325B78B -> 0x033B3C30) on channel switch and skips op8,
		// so re-publish Noti 108 on every op4 to keep raid channels (414/462/482/2449) & events active.
		await PublishActivityDisplayAsync(stream,s,"select-activities108");
        await SendCharacterOptionsAsync(stream,s);
        if (s.Selected != null) await SendCareerCountAsync(stream,s);
		await SendAsync(stream, s, 0, 402, S100LogBytes.Select402.ToArray(), "select-402");
		await SendAsync(stream, s, 0, 426, InformNoticePackets.Second(s.Selected), "select-426");
		await SendAsync(stream, s, 0, 397, S100LogBytes.Select397.ToArray(), "select-397");
		await SendAsync(stream, s, 0, 1372, S100LogBytes.Select1372.ToArray(), "select-1372");
		await SendAsync(stream, s, 0, 715, CharStore.AccountTutorialFlagsPacket(_store.GetAccountTutorialFlags(s.Account ?? "")), "select-715");
        // The current native STORY_DIGEST_INFO is1370, not1375 (ONE_COLOR_BALL).
        await PublishWatcherBalanceAsync(stream,s,"select-2086");
        await SendDevilStatusAsync(stream,s);
        await SelectMailboxAlarmAsync(stream,s);
        await SendDungeonCountsAsync(stream,s);
        // ENTER_SELECT_DUNGEON is acknowledged only in response to C15.
		await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "select-fatigue36");
		await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_0.ToArray(), "select-344-0");
		await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_1.ToArray(), "select-344-1");
		await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_2.ToArray(), "select-344-2");
		await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_3.ToArray(), "select-344-3");
		await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_4.ToArray(), "select-344-4");
		await SendAsync(stream, s, 0, 1585, S100LogBytes.Select1585.ToArray(), "select-1585");
		await SendAsync(stream, s, 0, 362, S100LogBytes.Select362.ToArray(), "select-362");
		await SendAsync(stream, s, 0, 1, ChannelOp1For(s), "select-op1-28");
		await SendAsync(stream, s, 0, 105, new byte[1], "select-105");
		await SendAsync(stream, s, 0, 2, UserInfo637For(s, 1), "select-userinfo637");
		await SendAsync(stream, s, 0, 2, SelectedUserInfo549For(s), "select-userinfo-character");
		await SendAsync(stream, s, 0, 345, new byte[20], "select-345");
		_log.Write($"DIAG select-quest561 id={s.Selected?.Id} active=[{string.Join(",", s.AcceptedQuests)}]");
		await SendQuestSnapshotAsync(stream, s, s.Selected, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected),
		    "select-quest561", "select-snapshot342");
		await SendAsync(stream, s, 0, 1370, BitConverter.GetBytes((uint)(s.Selected?.Level ?? 1)), "story-digest1370-login-level");
		await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, s.Selected==null?Array.Empty<uint>():QuestCatalog.Available(s.Selected, Activities)), "select-questlist21");
		List<byte> list = new List<byte>();
		Wire.PutU32(list, (uint)(s.Selected?.Id ?? 0));
		await SendAsync(stream, s, 0, 124, list.ToArray(), "select-complete124");
		// Fixed horn announcement disabled at user request.
		s.Phase = "Selected";
	}

    private async Task CompleteEntryQuestSyncAsync(Stream stream, GameSession s)
    {
        if (!s.EntryQuestSyncPending || s.Selected == null || s.Phase != "Town") return;
        await SendQuestSnapshotAsync(stream, s, s.Selected, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected),
            "entry-post-ready-active561", "entry-post-ready-completed342");
        var available = QuestCatalog.Available(s.Selected, Activities);
        await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected.Level, available), "entry-post-ready-quests21");
        await SendAsync(stream,s,0,1370,BitConverter.GetBytes((uint)s.Selected.Level),"entry-post-quests-story1370");
        s.EntryQuestSyncPending = false;
        await RestoreCollectBoxesAsync(stream,s);
        // The original online bar is created after the channel is ready. Its
        // first N1198 during TownBurst can precede that window's controls.
        if (Activities.VisibleEventIds().Contains(HoneyTimeCN.Id))
            await PublishHoneyAsync(stream,s,flush:true,ready:true);
        await PublishDustAsync(stream,s);
        await RemindClassicMailAsync(stream,s);
        await PublishAssaultGiftAsync(stream,s);
        await PublishRubyWindowAsync(stream,s,progress:true);
        if (s.Selected.Level==100) await ShowStormWeekAsync(stream,s);
        _log.Write($"DIAG entry-quest-sync char={s.Selected.Id} active={s.AcceptedQuests.Count} available={available.Count}");
    }

	private async Task CompleteInitialTownAppearanceAsync(Stream stream, GameSession session, ushort readiness, byte[] body)
    {
        // Valid movement after a dungeon return proves the local town actor is active.
        // Keep initial-login readiness unchanged: early entry positions may precede actor creation.
        bool exitMovement = session.NeedTownAvatarResend &&
            (readiness == 35 && body.Length == 7 || readiness == 623 && body.Length == 13);
        if ((!exitMovement && readiness is not (143 or 1715)) || !session.TownAvatarRefreshPending || session.Selected == null || session.Phase != "Town") return;
        // The room already exists after readiness. Refresh appearance without
        // sending area23/areausers24 again, which rebuild the local actor.
        await SendAsync(stream, session, 0, 2, UserInfo637For(session, 2), "initial-avatar-summary");
        await SendAsync(stream, session, 0, 2, TownUserInfo549For(session), "initial-avatar-details");
        await SendAvatarInventoryAsync(stream, session);
        await SendPetsAsync(stream,session);
        // Both clients discarded their dungeon actors. Replay peers after the
        // returning client is ready, even when party/town membership is unchanged.
        foreach(var peer in _online.Values.Distinct().Where(p=>p!=session&&p.Selected!=null&&p.Stream!=null&&SharesTown(session,p)))
        {
            await SendTownPeerInfoAsync(session,peer);
            if(peer.Phase=="Town"&&!peer.TownAvatarRefreshPending)await SendTownPeerInfoAsync(peer,session);
        }
        await RestoreTownPartyMembershipAsync(session);
        session.TownAvatarRefreshPending = false;
        session.NeedTownAvatarResend = false;
        _log.Write($"DIAG town-initial-avatar-ready id={session.Selected.Id} town={session.Town} area={session.Area}");
    }

	private async Task EnsureBackpackInitAsync(Stream stream, GameSession s)
	{
		if (!s.BackpackInitSent && (object)s.Selected != null && !(s.Phase != "Town"))
		{
			await EnsureLevel100MailAsync(s);
			await SendAsync(stream, s, 0, 2, TownUserInfo549For(s), "town-userinfo549-lazy");
			uint gold = (uint)Math.Max(0, CharStore.GetGold(s.Selected));
			List<(int Slot, long ItemId, long Count)> inv = CharStore.GetInventory(s.Selected);
			ushort extra = CharStore.GetExpansionExtraSlots(s.Selected);
			await SendAsync(stream, s, 0, 13, Packets.ItemMain13Town(gold, inv, extra, CharStore.GetUnsealed(s.Selected), CharStore.GetDurability(s.Selected)), "town-item13-main-lazy");
			await SendQuickbarReconcileAsync(stream, s);
            await SendJadesAsync(stream,s);
			await SendAsync(stream, s, 0, 19, SkillPacketFor(s), "town-skill19-lazy");
			s.BackpackInitSent = true;
			_log.Write($"DIAG backpack-init-lazy id={s.Selected?.Id} op2=dynamic op13 count={2 + inv.Count + ((!inv.Any(((int Slot, long ItemId, long Count) i) => i.ItemId == 8474)) ? 1 : 0)} gold={gold} extraSlots={extra} op19 sp={AvailableSp(s, s.Selected.Level)}");
		}
	}

    // C393 [target][tool]. Only the no-tool request has a known native path.
    private async Task HandleUnsealAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || body.Length!=4 || BitConverter.ToUInt16(body,2)!=ushort.MaxValue) return;
        int slot=BitConverter.ToUInt16(body,0);
        var saved=_store.UnsealEquipment(s.Selected!,slot);
        if (saved==null) return;
        ApplyTicketRow(s,saved);
        var item=CharStore.GetInventory(saved).Single(p=>p.Slot==slot);
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,item.ItemId,item.Count,
            CharStore.GetUnsealed(saved),CharStore.GetDurability(saved)),"unseal-item14");
        await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(saved)),"unseal-gold14");
    }

	// DIAG fix-slot507: quest completion ticket (op507 USE_STACKABLE_ACTION).
	// NOT op44 (USE_STACKABLE, generic consumables). Body 19B:
	// [U16 bagSlot][U8 0][U32 0][U32 action][U32 0][U32 0].
	// CompletionTickets.Pvf lists the verified 100CN slot and awakening routes.
	// Actions 119/122 are the two known awakening commands. 10314891 is
	// [third awaken clear] but its action number is not established here.
	// Keep the ticket intact until the native action can be identified.
	// Reply order: op507 ACK 8B -> noti 14 (remaining stack) -> noti 2
	// Mode1 full -> noti 561 / 342 / 21. Failure ACK is 10B
	// [0][U16 19][U16 slot][0][U32 action] (S100 format; the U16 19 error
	// code meaning was not found in the decompile).
	// Adventure shop slot tickets use the same PVF cooldown on C44 and C507.
	// A repeat after successful completion must not consume another ticket.
	private async Task HandleUseTicketAsync(Stream stream, GameSession s, byte[] body)
	{
		if (!CurrentPlayer(s)) { _log.Write("DIAG ticket507-unauth"); return; }
		if (body.Length != 19) { _log.Write($"DIAG ticket507-badbody len={body.Length}"); return; }
        if (await UseDestinyImageAsync(stream,s,body)) return;
        if (await HandleCloneAvatarFormAsync(stream,s,body)) return;
        if (await HandleHopeActionAsync(stream,s,body)) return;
        if (await HandleRevelationVoucherAsync(stream,s,body)) return;
        if (await UseElfSupplyAsync(stream,s,body,action:true)) return;
        Task<bool> air03=Task.FromResult(false);
        UseAirSupply03(stream,s,body,ref air03);
        if (await air03) return;
        Task<bool> joust507=Task.FromResult(false);
        UseJoustSupply03(stream,s,507,body,ref joust507);
        if (await joust507) return;
        if (await HandleGrowthItemActionAsync(stream,s,body)) return;
        if(await HandleBattlePassContractAsync(stream,s,body))return;
		int off = 0;
		ushort slot = Wire.ReadU16(body, ref off);
		byte zero0 = body[off++];
		uint zero1 = Wire.ReadU32(body, ref off);
		uint action = Wire.ReadU32(body, ref off);
		uint zero2 = Wire.ReadU32(body, ref off);
		uint zero3 = Wire.ReadU32(body, ref off);
		// Dispatch by the item actually occupying the requested slot.
		if (zero0 == 0 && CharStore.GetInventory(s.Selected).Any(i => i.Slot == slot && i.ItemId == CharStore.AirshipItem))
		{
			await BoardAirshipAsync(stream, s, slot, action, actionPacket: true);
			return;
		}
        if (CharStore.GetInventory(s.Selected).Any(i => i.Slot==slot && ChallengeFrames.Limit(i.ItemId)>0))
        {
            _log.Write($"DIAG challenge-frame action={action} pending registration");
            await SendTicket507FailAsync(stream,s,slot,action);
            return;
        }
        if (zero0 == 0 && zero1 == 0 && zero2 == 0 && zero3 == 0 && action is not (130 or 119 or 122) &&
            CharStore.GetInventory(s.Selected).Any(i => i.Slot == slot && CompletionTickets.Protect(i.ItemId)))
        {
            await SendTicket507FailAsync(stream,s,slot,action);
            return;
        }
		if (zero0 != 0 || zero1 != 0 || zero2 != 0 || zero3 != 0 || (action != 130 && action != 119 && action != 122))
		{
			_log.Write($"DIAG ticket507-badbody slot={slot} action={action} zeros={zero0}/{zero1}/{zero2}/{zero3}");
			return;
		}
		int charId = s.Selected!.Id;
		if (s.Phase != "Town")
		{
			_log.Write($"DIAG ticket507-notown char={charId} phase={s.Phase}");
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		var row = _store.FindCharacter(charId);
		if (row == null) return;
		var inv = CharStore.GetInventory(row);
		var item = inv.FirstOrDefault(i => i.Slot == slot);
		if (item.ItemId == 0 || inv.Count(i => i.Slot == slot) != 1 ||
			(AdventureRules.Product(item.ItemId) is { } timed &&
			(item.Count != 1 || !CharStore.AdventureItemUsable(row, slot, timed))))
		{
			_log.Write($"DIAG ticket507-noslot char={charId} slot={slot}");
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		// Awakening tickets (S100 QuestCompletionTicketCatalog: first -> 119,
		// second -> 122). One ticket clears the whole awakening chain and
		// advances grow_type; handled separately from the slot tickets.
        if (action == 130 && await UseGrowthTicketAsync(stream, s, row, slot, item.ItemId, 507, 0)) return;
		if (action == 119 || action == 122)
		{
			await HandleAwakeningTicketAsync(stream, s, slot, action, item.ItemId, charId, row);
			return;
		}
        // An unrelated item or a reserved ticket cannot be spent by action 130.
        await SendTicket507FailAsync(stream,s,slot,action);
	}

	// All applicable class/branch ticket chains and automatic skill floors are
    // extracted from this PVF. Keep the existing branch while advancing stage;
    // publish mode0, mode1 and skills after the single durable ticket commit.
	private async Task HandleAwakeningTicketAsync(Stream stream, GameSession s, ushort slot, uint action, long ticketItemId, int charId, CharRow row)
    {
        int stage=action==119?1:2;
        byte oldGrow=CharStore.GetGrowType(row);var profile=AwakeningProfiles.Get(row.Job,oldGrow&15,stage);
        if(!CompletionTickets.Active.TryGetValue(ticketItemId,out var rule) || rule.Stage!=stage ||
           row.Level<rule.Level || CharStore.LockedInBag(row,slot) ||
           profile==null || profile.Quests.Length==0 || (oldGrow>>4)!=stage-1 || row.Level<profile.MinLevel ||
           (DateTimeOffset.UtcNow-s.LastTicketUse).TotalMilliseconds<1000)
        {await SendTicket507FailAsync(stream,s,slot,action);return;}
        byte newGrow=(byte)((oldGrow&15)|(stage<<4));
        var route=AwakeningProfiles.TicketRoute(row,profile);
        if(route.Length==0){await SendTicket507FailAsync(stream,s,slot,action);return;}
        var committed=_store.CommitCompletionTicket(row,slot,ticketItemId,route,0,newGrow);
        if(committed.Row==null){await SendTicket507FailAsync(stream,s,slot,action);return;}
        ApplyTicketRow(s,committed.Row);s.LastTicketUse=DateTimeOffset.UtcNow;
        var ack=new byte[8];ack[0]=1;BitConverter.GetBytes(slot).CopyTo(ack,1);BitConverter.GetBytes(action).CopyTo(ack,4);
        await SendAsync(stream,s,1,507,ack,"ack-ticket507-awaken");
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,committed.Remaining>0?ticketItemId:4294967295L,committed.Remaining),"ticket507-awaken-item14");
        await ProjectCompletionTicketsAsync(stream,s,route);
        _log.Write($"DIAG ticket507-awaken-ok id={charId} job={row.Job} branch={oldGrow&15} stage={stage} grow={oldGrow}->{newGrow} remaining={committed.Remaining}");
    }

	private async Task SendTicket507FailAsync(Stream stream, GameSession s, ushort slot, uint action)
	{
		// Failure ACK 10B: [0][U16 19][U16 slot][0][U32 action].
		// The action echoes the request (130 slot / 119 1st awaken /
		// 122 2nd awaken); S100 UseCompletionTicket fails the same way.
		byte[] fail = new byte[10];
		fail[0] = 0;
		BitConverter.GetBytes((ushort)19).CopyTo(fail, 1);
		BitConverter.GetBytes(slot).CopyTo(fail, 3);
		fail[5] = 0;
		BitConverter.GetBytes(action).CopyTo(fail, 6);
		await SendAsync(stream, s, 1, 507, fail, "fail-ticket507");
	}

	// DIAG fix5-repair: C2S REPAIR_EQUIPMENT (S100 EquipmentRepairRequest.Read
	// + RepairEquipmentCommand.RequireSupported + EquipmentService.RepairEquipmentAt).
	// Body 7/8B: [U8 List][U16 Slot][U16 ToolSlot or 0xFFFF][U16 Automatic][U8 Quick?].
	// len==7 ⟺ Automatic==1 (auto-repair-all, premium daily free in S100);
	// len==8 ⟺ Automatic==0 (manual). Manual single: List 0=bag slot, 3=worn
	// actor slot. All: Slot==65535 (List must be 0). RequireSupported:
	// ToolSlot==65535, Automatic<=1, Quick<=1, Automatic==1 ⟹ List==0 &&
	// All && Quick==0; List ∈ {0,3}; All ⟹ List==0; !All && List==0 ⟹ Slot>=3.
	// Gold repair in town, at the clear screen or via the in-dungeon quick button. CN100 coupons have their own place policy. Durability: current from StateJson "durability" (canonical
	// key: bag=bare slot, worn=65536+EquipSlot), max from PVF [durability].
	// Read reinforcement from the same slot used to send the equipment.
	// 0301BEBA handles failure. 0301BEEA routes reason 17 to the common exit
	// without consuming extra fields. Keep background durability checks silent.
    private async Task DenyRepairAsync(Stream stream,GameSession s,string? message=null)
    {
        await SendAsync(stream,s,1,23,Packets.Fail(17),"repair-denied23");
        if (message!=null && CurrentPlayer(s))
            await ActivityFeedbackAsync(stream,s,message);
    }

	private async Task HandleRepairAsync(Stream stream, GameSession s, byte[] body)
	{
		if (!CurrentPlayer(s)) { _log.Write("DIAG fix5-repair-unauth"); return; }
		if (body.Length != 7 && body.Length != 8) { await DenyRepairAsync(stream,s); return; }
		byte list = body[0];
		ushort slot = (ushort)(body[1] | (body[2] << 8));
		ushort toolSlot = (ushort)(body[3] | (body[4] << 8));
		ushort automatic = (ushort)(body[5] | (body[6] << 8));
		byte quick = body.Length == 8 ? body[7] : (byte)0;
		bool all = slot == 65535;
		// len==7 ⟺ Automatic==1 (S100 EquipmentRepairRequest.Read).
		if ((body.Length == 7) != (automatic == 1)) { await DenyRepairAsync(stream,s); return; }
		if (toolSlot != ushort.MaxValue)
        {
            if (!all && automatic==0 && quick==0)
                await RepairWithToolAsync(stream,s,list,slot,toolSlot);
            else
                await DenyRepairAsync(stream,s,"使用修理券时，请单独选择一件需要修理的装备。");
            return;
        }
        if (automatic > 1 || quick > 1 || (automatic == 1 && (list != 0 || !all || quick != 0)))
		{ await DenyRepairAsync(stream,s); return; }
		if ((list != 0 && list != 3) || (all && list != 0) || (!all && list == 0 && slot < 3))
		{ await DenyRepairAsync(stream,s,"请选择背包内或已穿戴的装备。"); return; }
        if (automatic==1)
        {
            await RepairOnBreakAsync(stream,s,true);
            return;
        }
        bool inDungeon = s.Phase=="Dungeon" && s.DungeonId!=0 && s.MapId!=0 && !s.PlayerDead;
        if (s.Phase!="Town" && !(inDungeon && (quick==1 || s.SettlementPublished)))
        { await DenyRepairAsync(stream,s,"当前无法普通修理。请在城镇或通关结算后修理，战斗中可用紧急修理。"); return; }
		int charId = s.Selected!.Id;
		string account = s.Account!;
		var row = _store.FindCharacter(charId);
		if (row == null || row.AccountId != account) { await DenyRepairAsync(stream,s); return; }
		var inv = CharStore.GetInventory(row);
		var equip = CharStore.GetEquipment(row);
		// Resolve targets: (list, wireSlot, canonicalKey, itemId, equipSlot or -1).
		var targets = new List<(byte List, ushort WireSlot, int Key, int ItemId, int EquipSlot)>();
		if (!all)
		{
			if (list == 0)
			{
				var it = inv.FirstOrDefault(i => i.Slot == slot);
				if (it.ItemId <= 0) { await DenyRepairAsync(stream,s,"背包中没有这件装备，请重新选择。"); return; }
				targets.Add((0, slot, slot, (int)it.ItemId, -1));
			}
			else
			{
				int equipSlot = CharStore.InternalSlotForActorSlot(slot);
                if (CharStore.ActorSlotForEquipSlot(equipSlot)!=slot) { await DenyRepairAsync(stream,s,"请选择已穿戴的装备。"); return; }
				var eq = equip.FirstOrDefault(e => e.EquipSlot == equipSlot);
				if (eq.ItemId == 0) { await DenyRepairAsync(stream,s,"该部位没有穿戴装备，请重新选择。"); return; }
				targets.Add((3, slot, 65536 + equipSlot, (int)eq.ItemId, equipSlot));
			}
		}
		else
		{
			foreach (var e in equip)
			{
				if (e.ItemId == 0 || !RepairCatalog.IsRepairable((int)e.ItemId)) continue;
				targets.Add((3, (ushort)CharStore.ActorSlotForEquipSlot(e.EquipSlot), 65536 + e.EquipSlot, (int)e.ItemId, e.EquipSlot));
			}
			foreach (var it in inv)
			{
				if (it.Slot < 3 || it.Slot > 8 || it.ItemId <= 0) continue;
				if (!RepairCatalog.IsRepairable((int)it.ItemId)) continue;
				targets.Add((0, (ushort)it.Slot, it.Slot, (int)it.ItemId, -1));
			}
		}
		if (targets.Count == 0) { await DenyRepairAsync(stream,s,"没有可修理的装备。"); return; }
		// Only a repairable item already at full durability can succeed at no charge.
		var plans = new List<(byte List, ushort WireSlot, int Key, int ItemId, int EquipSlot, int Max, long Cost)>();
		var crafting = CharStore.GetCraftState(row);
		long total = 0;
		foreach (var t in targets)
		{
			var rule = RepairCatalog.Rule(t.ItemId);
			if (rule == null) { await DenyRepairAsync(stream,s,"该物品无法修理，请选择有耐久度的装备。"); return; }
			int cur = CharStore.GetDurabilityFor(row, t.ItemId, t.Key);
			if (cur >= rule.Value.Maximum) continue;
			byte upgrade = crafting.TryGetValue(t.Key,out var details) && details.Item==t.ItemId
				? (byte)Math.Clamp(details.Upgrade,0,byte.MaxValue) : (byte)0;
			long cost = RepairCatalog.Cost(t.ItemId, cur, upgrade, quick == 1);
			plans.Add((t.List, t.WireSlot, t.Key, t.ItemId, t.EquipSlot, rule.Value.Maximum, cost));
			total += cost;
		}
		if (plans.Count == 0)
		{
			// Everything already at full durability: Success with 0 cost.
			await SendAsync(stream, s, 1, 23, Packets.RepairSuccess((uint)Math.Max(0, CharStore.GetGold(row)), list, slot), "ack-repair23-full");
			_log.Write($"DIAG fix5-repair-ok id={charId} list={list} slot={slot} already-full total=0 gold={CharStore.GetGold(row)}");
			return;
		}
		int gold = CharStore.GetGold(row);
		if (gold < total)
		{ await DenyRepairAsync(stream,s,$"金币不足。修理需要 {total} 金币，当前持有 {gold} 金币。"); return; }
		var after = _store.CommitRepair(row,plans.Select(p=>(p.Key,p.Max)),total);
		if (after == null) { await DenyRepairAsync(stream,s,"本次修理未完成，请重新确认装备和金币。"); return; }
		ApplyTicketRow(s,after);
		int goldAfter = CharStore.GetGold(after);
		// ACK first (op507 order), then per-item updates, then gold.
		await SendAsync(stream, s, 1, 23, Packets.RepairSuccess((uint)Math.Max(0, goldAfter), list, slot), "ack-repair23");
		var unsealedNow = CharStore.GetUnsealed(after);
		var durNow = CharStore.GetDurability(after);
		foreach (var p in plans)
		{
			if (p.List == 3)
				await SendAsync(stream, s, 0, 14, Packets.WornUpdate14(p.WireSlot, p.EquipSlot, p.ItemId, unsealedNow, durNow), "repair23-worn14");
			else
				await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(p.WireSlot, p.ItemId, 1, unsealedNow, durNow), "repair23-item14");
		}
		await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)Math.Max(0, goldAfter)), "repair23-gold14");
		_log.Write($"DIAG fix5-repair-ok id={charId} list={list} slot={slot} plans={plans.Count} total={total} gold={goldAfter} quick={quick}");
	}

	private async Task SendQuickbarReconcileAsync(Stream stream, GameSession s)
	{
		if ((object)s.Selected == null)
		{
			return;
		}
		List<(int Slot, long ItemId, long Count)> quick = (from i in CharStore.GetInventory(s.Selected)
			where i.Slot >= 3 && i.Slot <= 8
			orderby i.Slot
			select i).ToList();
		foreach (var (slot, itemId, count) in quick)
		{
			await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, itemId, count), "town-quickbar-reconcile-op14");
		}
		if (quick.Count > 0)
		{
			_log.Write($"DIAG quickbar-reconcile id={s.Selected.Id} slots={string.Join(",", quick.Select(((int Slot, long ItemId, long Count) i) => $"{i.Slot}:{i.ItemId}x{i.Count}"))}");
		}
	}

	private static MoveOutcome MoveFail(string error)
	{
		return new MoveOutcome(Ok: false, error, 0L, 0u, 0, MainBagChanged: false, WornChanged: false, new List<int>());
	}

	// ---- op28 CHANGE_SKILLSLOT (S4 CmdPacketType; S100 SkillProtocolHandler.MoveSkillSlots / ClientRequests.SkillSlot) ----
	// 请求体 8~12B: [U8 tree 0/1/255][U8 src][U8 dst][U32 0xFFFFFFFF][U8 0](+4B 填充)。
	// 换槽：src 与 dst 槽位互换；dst=255 表示移出快捷栏；src=dst 不动。回 S2C op28 4B [1, tree, src, dst]。
	// DIAG fix-op28-skillslot
	private async Task HandleChangeSkillSlotAsync(Stream stream, GameSession s, byte[] body)
	{
		if ((object)s.Selected == null || !s.Authed || s.Account != s.Selected.AccountId)
		{
			await SendAsync(stream, s, 1, 28, Packets.Fail(20), "skillslot28-nochar");
			return;
		}
		if (body.Length < 8 || body.Length > 12)
		{
			await SendAsync(stream, s, 1, 28, Packets.Fail(20), "skillslot28-badbody");
			return;
		}
		byte tree = body[0];
		byte src = body[1];
		byte dst = body[2];
		bool treeOk = tree == 0 || tree == 1 || tree == 255;
		uint tail = BitConverter.ToUInt32(body, 3);
		if (!treeOk || tail != 0xFFFFFFFFu || body[7] != 0 || src == byte.MaxValue)
		{
			await SendAsync(stream, s, 1, 28, Packets.Fail(20), "skillslot28-badbody");
			return;
		}
		var skills = CharStore.GetSkills(s.Selected);
		// 找到 src / dst 槽上的技能（按 Slot 匹配）
		int srcSkill = -1, dstSkill = -1;
		foreach (var kv in skills)
		{
			if (kv.Value.Slot == src) srcSkill = kv.Key;
			if (dst != byte.MaxValue && kv.Value.Slot == dst) dstSkill = kv.Key;
		}
		if (srcSkill < 0 && dstSkill < 0)
		{
			// 两槽都空，无事可做，仍回 ACK 让客户端落位
			await SendAsync(stream, s, 1, 28, new byte[] { 1, tree, src, dst }, "skillslot28-ack-empty");
			return;
		}
		var updated = new Dictionary<int, (int Level, int Slot)>(skills);
		if (srcSkill >= 0 && dstSkill >= 0)
		{
			// 互换
			updated[srcSkill] = (updated[srcSkill].Level, dst);
			updated[dstSkill] = (updated[dstSkill].Level, src);
		}
		else if (srcSkill >= 0)
		{
			// The client uses 255 to mean "remove shortcut". Keep a unique
			// inventory position so removing a second skill cannot swap it back.
			int next = dst;
			if (dst == byte.MaxValue)
			{
				next = src >= 102 ? src : SkillCatalog.FreeListSlot(skills.Values.Select(v=>v.Slot).ToHashSet());
				if (next < 0)
				{
					await SendAsync(stream,s,1,28,Packets.Fail(20),"skillslot28-full");return;
				}
			}
			updated[srcSkill] = (updated[srcSkill].Level, next);
		}
		else
		{
			// 只有 dst 有技能、src 空：把 dst 的技能移到 src（等价于反向拖动）
			updated[dstSkill] = (updated[dstSkill].Level, src);
		}
		long spSpent = CharStore.GetSpSpent(s.Selected);
		var row = _store.CommitSkillPlan(s.Selected, updated, spSpent);
		if (row == null)
		{
			await SendAsync(stream, s, 1, 28, Packets.Fail(20), "skillslot28-persistfail");
			return;
		}
		s.Selected = row;
		int idx = s.Roster.FindIndex((CharRow c) => c.Id == row.Id);
		if (idx >= 0) s.Roster[idx] = row;
		_log.Write($"DIAG fix-op28-skillslot id={s.Selected.Id} tree={tree} src={src} dst={dst} srcSkill={srcSkill} dstSkill={dstSkill}");
		await SendAsync(stream, s, 1, 28, new byte[] { 1, tree, src, dst }, "skillslot28-ack");
	}

	private async Task HandleMoveItemspaceAsync(Stream stream, GameSession s, byte[] body)
	{
		if(s.Selected!=null)ApplyTicketRow(s,_store.NormalizeAvatarOptions(s.Selected)??s.Selected);
        byte srcList = body[0];
		int off = 1;
		ushort srcSlot = Wire.ReadU16(body, ref off);
		uint num = Wire.ReadU32(body, ref off);
		uint num2 = Wire.ReadU32(body, ref off);
		byte dstList = body[11];
		off = 12;
		ushort num3 = Wire.ReadU16(body, ref off);
		// DIAG fix5-cube: list 36 is the crystal-warehouse wire alias
		// (S100/A21). Cubes live at fixed main-bag slots 363-368 (wire)
		// in FreshRoot's inventory numbering, so route list 36 as list 0.
		// The ACK still echoes the original list values the client sent.
		// If a client ever sends the S100 internal 354-358, map +9 to wire.
		byte srcListOrig = srcList, dstListOrig = dstList;
		ushort srcSlotOrig = srcSlot, dstSlotOrig = num3;
		if (srcList == 36 && srcSlot >= 354 && srcSlot <= 358) srcSlot = (ushort)(srcSlot + 9);
		if (dstList == 36 && num3 >= 354 && num3 <= 358) num3 = (ushort)(num3 + 9);
		// The C19 compatibility offset is never used by the gift window.
		if (num==CharStore.GoldCube && srcList==36 && srcSlot==359) srcSlot=CharStore.GoldCubeSlot;
		if (num==CharStore.GoldCube && dstList==36 && num3==359) num3=CharStore.GoldCubeSlot;
		if (srcList == 36 || srcList == 37) srcList = 0;
		if (dstList == 36 || dstList == 37) dstList = 0;
		if (srcListOrig == 36 || dstListOrig == 36)
			_log.Write($"DIAG fix5-cube id={s.Selected?.Id} list36 src={srcListOrig}:{srcSlotOrig} dst={dstListOrig}:{dstSlotOrig} -> list0");
		uint value = Wire.ReadU32(body, ref off);
		uint value2 = Wire.ReadU32(body, ref off);
		uint value3 = Wire.ReadU32(body, ref off);
		_log.Write($"DIAG op19-move id={s.Selected?.Id} src={srcListOrig}:{srcSlotOrig} inst={num} count={num2} dst={dstListOrig}:{dstSlotOrig} dstInst={value} dstStack={value2} actor={value3}");
		if ((object)s.Selected == null || s.Account == null)
		{
			await SendAsync(stream, s, 1, 19, Packets.MoveItemspaceFail(2, srcListOrig, dstListOrig, num), "fail-op19-nochar");
			return;
		}
		if(srcList==12||dstList==12){await HandleAccountCargoMoveAsync(stream,s,srcList,srcSlot,dstList,num3,num2,num);return;}
        if(srcList==2||dstList==2){await HandlePersonalCargoMoveAsync(stream,s,srcList,srcSlot,dstList,num3,num2,num);return;}
        MoveOutcome outcome;
        if(srcList==38||dstList==38){outcome=MoveMedalItemspace(s,srcList,srcSlot,dstList,num3,num2,num);}
        else if(srcList==47||dstList==47||srcList==48||dstList==48){outcome=MoveMiangItemspace(s,srcList,srcSlot,dstList,num3,num2,num,value,value2);}
        else if(srcList==7 || dstList==7)
        {
            var pet = _store.MovePet(s.Selected,srcList,srcSlot,num,dstList,num3,value,num2);
            if (pet == null) outcome = MoveFail("pet position, category, quantity or save rejected");
            else
            {
                ApplyTicketRow(s, pet.Row);
                outcome = new MoveOutcome(true,"",pet.Item,num2,pet.Destination,false,false,new());
            }
        }
        else if (srcList == 1 || dstList == 1)
		{
			var move = _store.MoveAvatar(s.Selected, srcList, srcSlot, num, dstList, num3, value, num2);
            if (move == null) outcome = MoveFail("avatar position, option, expiry or save rejected");
            else
            {
                ApplyTicketRow(s, move.Row);
                outcome = new MoveOutcome(true, "", move.Item, num2, move.Destination, false, move.Worn, move.Changed);
            }
		}
		else if ((srcList==46 && dstList==46) || IsTalismanMove(srcList, srcSlot, dstList, num3))
		{
			outcome = MoveTalisman(s,srcList,srcSlot,num,dstList,num3,value,num2);
		}
		else if (IsWorn(srcList) != IsWorn(dstList) && (IsWorn(srcList) ? dstList : srcList) == 0)
		{
			outcome = MoveEquipmentItemspace(s, srcList, srcSlot, num, num3, value, num2);
		}
		else
		{
			outcome = ((srcList != 0 || dstList != 0 || srcSlot == num3) ? MoveFail($"unsupported route {srcList}->{dstList}") : MoveRearrangeItemspace(s, srcSlot, num, num3, value, num2));
		}
		if (!outcome.Ok)
		{
			_log.Write($"DIAG op19-move-reject id={s.Selected?.Id} src={srcList}:{srcSlot} dst={dstList}:{num3} reason={outcome.Error}");
			await SendAsync(stream, s, 1, 19, Packets.MoveItemspaceFail(2, srcListOrig, dstListOrig, num), "fail-op19-move");
			if (outcome.Error=="second myth equipment")
				await ActivityFeedbackAsync(stream,s,"神话装备只能同时穿戴一件。请先卸下其他部位的神话装备。");
			if (outcome.RefreshEquipment && CurrentPlayer(s))
			{
				var fresh = _store.FindCharacter(s.Selected.Id);
				if (fresh != null && fresh.AccountId == s.Account)
				{
					ApplyTicketRow(s, fresh);
					await SendAsync(stream, s, 0, 13, Packets.ItemMain13((uint)Math.Max(0, CharStore.GetGold(fresh)),
						CharStore.GetInventory(fresh), CharStore.GetExpansionExtraSlots(fresh), CharStore.GetUnsealed(fresh),
						CharStore.GetDurability(fresh)), "op19-resync-bag13");
					await SendAsync(stream, s, 0, 13, Packets.WornSnapshot13(fresh), "op19-resync-worn13");
				}
			}
			return;
		}
		CharRow refreshed = _store.ListCharacters(s.Account).FirstOrDefault((CharRow c) => c.Id == s.Selected.Id);
		if ((object)refreshed != null)
		{
			s.Selected = refreshed;
			int num4 = s.Roster.FindIndex((CharRow c) => c.Id == refreshed.Id);
			if (num4 >= 0)
			{
				s.Roster[num4] = refreshed;
			}
		}
		await SendAsync(stream, s, 1, 19, Packets.MoveItemspaceAck(srcListOrig, srcSlotOrig, outcome.MoveValue, dstListOrig, outcome.DstSlot), "ack-op19-move");
        if(srcListOrig==38||dstListOrig==38)await SendAsync(stream,s,0,13,MedalInventory(s.Selected),"medal-move-bag13");
        if(srcListOrig==47||dstListOrig==47)await SendJadesAsync(stream,s);
        if(srcListOrig==48||dstListOrig==48)await SendCompassesAsync(stream,s);
        if(srcList==7 || dstList==7)
        {
            await SendPetsAsync(stream,s);
            await SendJadesAsync(stream,s);
            if(s.Phase=="Town")
            {
                await SendAsync(stream,s,0,2,UserInfo637For(s,2),"pet-scene");
                await SendAsync(stream,s,0,2,TownUserInfo549For(s),"pet-actor");
                if(srcList==3 || dstList==3) await SendPetQuestsAsync(stream,s);
            }
        }
		if (outcome.MainBagChanged && (object)s.Selected != null)
		{
			uint gold = (uint)Math.Max(0, CharStore.GetGold(s.Selected));
			List<(int, long, long)> inventory = CharStore.GetInventory(s.Selected);
			ushort expansionExtraSlots = CharStore.GetExpansionExtraSlots(s.Selected);
			byte[] body2 = ((s.Phase == "Town") ? Packets.ItemMain13Town(gold, inventory, expansionExtraSlots, CharStore.GetUnsealed(s.Selected), CharStore.GetDurability(s.Selected)) : Packets.ItemMain13(gold, inventory, expansionExtraSlots, CharStore.GetUnsealed(s.Selected), CharStore.GetDurability(s.Selected)));
			await SendAsync(stream, s, 0, 13, body2, "op19-item13-main");
			if (outcome.WornChanged && (IsWorn(srcList) || IsWorn(dstList)))
			{
				int changedBagSlot = IsWorn(srcList) ? outcome.DstSlot : srcSlot;
				// Some client paths retain a row that is absent from the
				// full bag snapshot. Explicitly clear the vacated position.
				if (!inventory.Any(i => i.Item1 == changedBagSlot))
					await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(changedBagSlot, uint.MaxValue, 0),
						"op19-emptied-bag14");
			}
		}
		if (outcome.AvatarBagSlotsChanged.Count > 0 && (object)s.Selected != null)
		{
			List<(int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability)> av = CharStore.GetAvatarInventory(s.Selected);
			long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
			foreach (int slot in outcome.AvatarBagSlotsChanged)
			{
				(int, long, int, long, long, int) tuple = av.FirstOrDefault(((int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability) a) => a.Slot == slot);
				byte[] body3 = ((tuple.Item2 > 0) ? Packets.AvatarRow168(slot, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item6, now) : Packets.AvatarRow168(slot, 0L, 3, 0L, 0, now));
				body3 = AvatarTintRows.Bag(body3,CharStore.AvatarTints(s.Selected));
				await SendAsync(stream, s, 0, 14, body3, "op19-avatar14-delta");
			}
		}
		if (outcome.WornChanged && (object)s.Selected != null)
		{
            DiscardChangedBeast(s);
			int wornActorSlot = IsWorn(srcList) ? srcSlot : outcome.DstSlot;
			// 防具占角色槽 14..18，不在模式 0 的外观槽 0..13 中。保留当前角色，
			// 等装备明细和耐久都就位后，再用技能表触发本版客户端重算专精。
			bool armorChanged = outcome.MainBagChanged && wornActorSlot is >= 14 and <= 18;
			if (s.Phase == "Town" && !armorChanged)
                await SendAsync(stream, s, 0, 2, UserInfo637For(s, 2), "op19-town-avatar-summary637");
            byte[] body4 = ((s.Phase == "Town") ? TownUserInfo549For(s) : DungeonUserInfo549For(s));
			await SendAsync(stream, s, 0, 2, body4, "op19-userinfo549");
            if (s.Phase=="Town" && outcome.AvatarBagSlotsChanged.Count>0)
                await NotifyBeastPeersAsync(s);
			// DIAG fix-worn14: S100 sends UPDATE_ITEM_LIST (op14) worn-slot
			// delta on equip/unequip (InventoryMovementHandler 378/405-414).
			// FreshRoot only sent op13 + op2; on equip the item leaves the
			// bag (op13 carries no row for it) and the client computes the
			// equip delta from item lists only, so it saw delta 0 and showed
			// nothing. Equipment moves only (list 3/17); avatar/pet moves
			// also set WornChanged but have no worn equipment row.
			// The worn actor slot is outcome.DstSlot on equip (the server
			// computes it for auto-equip, request dstSlot is 0xFFFF) and
			// srcSlot on unequip.
			if (IsWorn(srcList) || IsWorn(dstList))
			{
				int wornEquipSlot = WornPacketSlot(wornActorSlot);
				var wornEq = CharStore.GetEquipment(s.Selected).FirstOrDefault(e => e.EquipSlot == wornEquipSlot);
				byte[] worn14 = (wornEq.ItemId > 0)
					? Packets.WornUpdate14(wornActorSlot, wornEquipSlot, wornEq.ItemId, CharStore.GetUnsealed(s.Selected), CharStore.GetDurability(s.Selected))
					: Packets.WornUpdate14(wornActorSlot, wornEquipSlot, 0, null);
				await SendAsync(stream, s, 0, 14, worn14, "op19-worn14");
				if (armorChanged)
				{
					byte[] skillInfo = SkillPacketFor(s);
					await SendAsync(stream, s, 0, 19, skillInfo, "op19-armor-skills19");
				}
				_log.Write($"DIAG op19-worn14 id={s.Selected.Id} actorSlot={wornActorSlot} equipSlot={wornEquipSlot} item={wornEq.ItemId}");
				// DIAG fix5-seal: worn seal canonical key 65536+EquipSlot.
				var sealNow = CharStore.GetUnsealed(s.Selected);
				if (sealNow.TryGetValue(65536 + wornEquipSlot, out var su))
					_log.Write($"DIAG fix5-seal id={s.Selected.Id} equipSlot={wornEquipSlot} key={65536 + wornEquipSlot} count={su.Count}");
				else if (sealNow.TryGetValue(wornEquipSlot, out var suLegacy))
					_log.Write($"DIAG fix5-seal id={s.Selected.Id} equipSlot={wornEquipSlot} legacy-bare-key count={suLegacy.Count}");
			}
		}
		if (srcListOrig==46 && dstListOrig==46 && s.Selected!=null)
        {
            await SendAsync(stream,s,0,13,TalismanInventory(s.Selected),"rune-move46");
            foreach(var t in CharStore.GetWornTalismans(s.Selected))
                if(srcSlotOrig>=320 && 34+(srcSlotOrig-320)/3==t.Slot ||
                   outcome.DstSlot>=320 && 34+(outcome.DstSlot-320)/3==t.Slot)
                    await SendAsync(stream,s,0,14,TalismanWorn14(t),"rune-move-worn14");
        }
        else if (IsTalismanMove(srcListOrig, srcSlotOrig, dstListOrig, dstSlotOrig) && (object)s.Selected != null)
		{
			// DIAG talisman-move-refresh: 成功后重发护石背包（op13/46）和穿戴增量（op14/3），对齐 Serve100。
			await SendAsync(stream, s, 0, 13, TalismanInventory(s.Selected), "op19-talisman13");
			int talismanWornSlot = (srcListOrig == 46) ? outcome.DstSlot : srcSlotOrig;
			var wornNow = CharStore.GetWornTalismans(s.Selected).FirstOrDefault(t => t.Slot == talismanWornSlot);
			byte[] talismanWorn14 = (wornNow != null) ? TalismanWorn14(wornNow) : TalismanWorn14Empty(talismanWornSlot);
			await SendAsync(stream, s, 0, 14, talismanWorn14, "op19-talisman-worn14");
			_log.Write($"DIAG op19-talisman-refresh id={s.Selected.Id} wornSlot={talismanWornSlot} item={(wornNow != null ? wornNow.Item : 0)}");
		}
		_log.Write($"DIAG op19-move-ok id={s.Selected?.Id} item={outcome.ItemId} value={outcome.MoveValue} src={srcList}:{srcSlot} dst={dstList}:{outcome.DstSlot}");
		static bool IsWorn(byte l)
		{
			if (l == 3 || l == 17)
			{
				return true;
			}
			return false;
		}
	}

	// C2S op44 (USE_STACKABLE, 15 字节): 使用消耗品（快捷栏 3..8 或消耗品栏）.
	// 请求 (Serve100 ClientRequests.UseStackable): [0..1] U16 slot, [2] U8 list, [3..6] U32 instance, [7..10] U32 itemCode, [11..14] U32 reserved.
	// ACK 44 (12 字节): [1][U16 slot][U8 list][U32 instance][U32 itemCode].
    // C44 的多个业务入口都可能拒绝操作。保留本次点击的栏位、实例和物品编号，
    // 只用于原会话的本次回复。失败回调 0302EDE3 仍读取 1+4+4，不能只发错误码。
    private readonly AsyncLocal<(GameSession Owner,byte[] Request)> _itemUse=new();

    private byte[] UseItemRejection(GameSession s,byte[] error)
    {
        var (owner,request)=_itemUse.Value;
        byte[] result=new byte[12];
        error.CopyTo(result,0);
        if (owner==s && request is { Length:>=11 })
            request.AsSpan(2,9).CopyTo(result.AsSpan(3));
        return result;
    }

    private async Task HandleUseStackableAsync(Stream stream, GameSession s, byte[] body)
    {
        // 03B80A08 先按物品编号找到格子，036BEA8F 只写格号、实例和物品编号。
        // 短请求没有列表号。仅在格子、物品号及蛋的定义全部吻合时走宠物栏。
        bool compact=body.Length==10;
        if (compact)
        {
            ushort slot=BitConverter.ToUInt16(body,0);
            uint code=BitConverter.ToUInt32(body,6);
            bool egg=CurrentPlayer(s) && slot<160 && PetProgress.Definition(code) is {Egg:true,Output:>0}
                && PetInventory.Read(s.Selected).Any(p=>p.Slot==slot && p.Item==code && p.Serial!=0);
            body=[body[0],body[1],(byte)(egg?7:0),..body.AsSpan(2),0,0,0,0];
        }
        var previous=_itemUse.Value;
        _itemUse.Value=(s,body);
        try
        {
            if (compact && (!CurrentPlayer(s) || BitConverter.ToUInt32(body,7)==0 ||
                            body[2]==0 && CharStore.LockedInBag(s.Selected,BitConverter.ToUInt16(body,0))))
            {
                await SendAsync(stream,s,1,44,Packets.Fail(20),"use-stackable-compact-denied44");
                return;
            }
            await UseStackableCoreAsync(stream,s,body);
        }
        finally { _itemUse.Value=previous; }
    }

	private async Task UseStackableCoreAsync(Stream stream, GameSession s, byte[] body)
	{
		if (s.Selected == null || s.Account == null || body.Length < 15)
		{
			await SendAsync(stream, s, 1, 44, Packets.Fail(20), "use-stackable-invalid44");
			return;
		}
		ushort slot = BitConverter.ToUInt16(body, 0);
		byte list = body[2];
		uint instance = BitConverter.ToUInt32(body, 3);
		uint itemCode = BitConverter.ToUInt32(body, 7);
        if (s.Grief!=null && itemCode is not (10160849 or 10160850))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"grief-item-restricted44");
            return;
        }
        if (s.Grave!=null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"grave-item-restricted44");
            return;
        }
        if(list==0 && s.MiangRun is {} instanceRun && (!instanceRun.AllowStackables || !instanceRun.Active(s)))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"miang-item-restricted44");
            return;
        }
        if (list == 7)
        {
            await UsePetItemAsync(stream,s,slot,list,instance,itemCode);
            return;
        }
		if (list != 0)
		{
			await SendAsync(stream, s, 1, 44, Packets.Fail(20), "use-stackable-list44");
			return;
		}
		var inv = CharStore.GetInventory(s.Selected);
		int idx = inv.FindIndex(i => i.Slot == slot && i.Count > 0);
		if (idx < 0)
		{
			await SendAsync(stream, s, 1, 44, Packets.Fail(20), "use-stackable-empty44");
			return;
		}
		var item = inv[idx];
		if (!CurrentPlayer(s) || (itemCode != 0 && itemCode != item.ItemId) || inv.Count(i => i.Slot == slot) != 1)
		{
			await SendAsync(stream, s, 1, 44, Packets.Fail(20), "use-stackable-mismatch44");
			return;
		}
        // 本版通过 C30 按格兑换。迟到的普通使用不能再次扣走同格的复活币道具。
        if(item.ItemId is 42 or 7180 or 7181 or 10098140)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"coin-refill-wrong-action44");
            await ActivityFeedbackAsync(stream,s,"请使用背包中的复活币兑换操作，未扣除道具。");
            return;
        }
        if(item.ItemId==GuildCN.Potion||GuildCN.Box(item.ItemId))
        {
            await GuildUseAsync(stream,s,44,body,slot,(int)item.ItemId);
            return;
        }
        if(item.ItemId is 36 or 898 or 10000844 or 490709218 or AeternaCN.Horn)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"ilrustrea-horn-input44");
            await ActivityFeedbackAsync(stream,s,item.ItemId==AeternaCN.Horn
                ? "请在永恒大陆频道打开喊话框发送消息，未扣喇叭。"
                : "请在城镇打开喊话框发送消息，未扣喇叭。");
            return;
        }
        if (AeternaCN.Capsule(item.ItemId)>0)
        {
            await UseExpeditionCapsuleAsync(stream,s,slot,instance,item.ItemId);
            return;
        }
        if (AeternaCN.UsableSupply(item.ItemId))
        {
            await UseExpeditionSupplyAsync(stream,s,slot,instance,item.ItemId);
            return;
        }
        if (item.ItemId==AttendanceStoneCN.Item)
        {
            await OpenAttendanceStoneAsync(stream,s,slot,body);
            return;
        }
        if (item.ItemId == AlicePerfume)
        {
            await UseAlicePerfumeAsync(stream,s,slot,instance,item.Count);
            return;
        }
        if (AvatarCraftCatalog.Tool(item.ItemId) is {} nativeTool)
        {
            if (s.Phase!="Town" || !CharStore.AllowedBagPosition(s.Selected,item.ItemId,slot) ||
                CharStore.LockedInBag(s.Selected,slot) || item.ItemId==490025683 && !VisibleTogether(4182) ||
                nativeTool.Need!=2 && (s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 || IsAnyRaidChannel(s)))
            {
                await SendAsync(stream,s,1,44,Packets.Fail(20),"avatar-window-rejected44");
                return;
            }
            var open=new List<byte>{1};
            Wire.PutU16(open,slot);
            open.Add(0);
            Wire.PutU32(open,instance);
            Wire.PutU32(open,(uint)item.ItemId);
            await SendAsync(stream,s,1,44,open.ToArray(),"avatar-window44");
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,item.ItemId,item.Count),"avatar-window-keep14");
            return;
        }
        if (item.ItemId==ElfResolveOrb.Ticket)
        {
            await OpenElfResolveTicketAsync(stream,s,slot,instance);
            return;
        }
        if (CharStore.AvatarExpansionTarget(item.ItemId) > 0)
        {
            await RedeemAvatarExpansionAsync(stream,s,slot,instance,item.ItemId,item.Count);
            return;
        }
        if (item.ItemId is 490710140 or 490710150 or 490710153)
        {
            await UseMonthlySupplyAsync(stream,s,slot,instance,item.ItemId);
            return;
        }
        if (!ExpertSupplies.CanUse(item.ItemId,s.Phase,s.DungeonId,s.PlayerDead))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"expert-summon-unavailable44");
            return;
        }
        if (item.ItemId is ElfRewards.ResearchItem or 490026072 && await UseElfSupplyAsync(stream,s,body,action:false)) return;
        if (ReservedTownEffect(item.ItemId))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"town-effect-wrong-use44");
            await ActivityFeedbackAsync(stream,s,"该道具不能当普通消耗品使用，未扣除道具。");
            return;
        }
        if (item.ItemId is 490009180 or 490009189)
        {
            Task<bool> joust44=Task.FromResult(false);
            UseJoustSupply03(stream,s,44,body,ref joust44);
            if (await joust44) return;
        }
        if (GuidanceItems.IsBox(item.ItemId))
        {
            await UseWatcherBoxAsync(stream,s,slot,item.ItemId,body);
            return;
        }
        if (FestivalSupplies.EventOf(item.ItemId)!=0 &&
            (!SupplyAvailable(s,item.ItemId) || !CharStore.AllowedBagPosition(s.Selected,item.ItemId,slot) ||
                CharStore.LockedInBag(s.Selected,slot)))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"festival-supply-unavailable44");
            return;
        }
        if (WatcherPursuit.Find(item.ItemId) is {} pursuit)
        {
            await UseWatcherPursuitAsync(stream,s,slot,instance,pursuit);
            return;
        }
        // The book is [unlimited waste]. Targeted tools are charged
        // only by the original confirmation, never by opening a window.
        if (item.ItemId is 490023497 or ForestFestival.Background or DestinyCN.DestinyImageVoucher ||
            MythConversion.Supports(item.ItemId) ||
            EquipmentAdjustments.MythBox(item.ItemId) || PurgatoryOptions.Blessing(item.ItemId))
        {
            if (s.Phase!="Town" || CharStore.LockedInBag(s.Selected,slot) ||
                item.ItemId==ForestFestival.Background && (!InForestShopTown(s) || DestinyCN.AtInn(s)) ||
                item.ItemId==DestinyCN.DestinyImageVoucher && (!DestinyInTown(s) || DestinyCN.AtInn(s)) ||
                !CharStore.AllowedBagPosition(s.Selected,item.ItemId,slot) ||
                ((MythConversion.Supports(item.ItemId) || PurgatoryOptions.Blessing(item.ItemId)) &&
                    !PurgatoryTown(s)))
            {
                await SendAsync(stream,s,1,44,Packets.Fail(20),"festival-window-closed44");
                return;
            }
            await SendGrowthUseAckAsync(stream,s,slot,(uint)item.ItemId,body);
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,item.ItemId,item.Count),"festival-window-retain14");
            return;
        }
        if (FestivalSupplies.QuickPotion(item.ItemId))
        {
            await UseQuickFestivalPotionAsync(stream,s,slot,instance,item.ItemId,item.Count);
            return;
        }
        if (item.ItemId==NeoDimensionCN.CareerBook)
        {
            await ShowCareerBookAsync(stream,s,slot,body);
            return;
        }
        if (item.ItemId==490025097)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"neo-keep-targeted44");
            await ActivityFeedbackAsync(stream,s,"增幅保护券在增幅窗口使用，已保留。");
            return;
        }
        if (LostLandCN.ExperiencePotion(item.ItemId))
        {
            await UseJoannPotionAsync(stream,s,slot,instance,item.ItemId);
            return;
        }
        if (LostLandCN.Ticket(item.ItemId))
        {
            await UseLandTicketAsync(stream,s,slot,instance,item.ItemId);
            return;
        }
        if (LostLandCN.Supply(item.ItemId))
        {
            await UseLandSupplyAsync(stream,s,slot,instance,item.ItemId);
            return;
        }
        if (item.ItemId==10316420)
        {
            await UseAbaddonTicketAsync(stream,s,slot,instance);
            return;
        }
        if (NeoDimensionCN.Jar(item.ItemId) || NeoDimensionCN.Tickets.ContainsKey(item.ItemId))
        {
            await OpenNeoRelicAsync(stream,s,slot,item.ItemId,body);
            return;
        }
        if (item.ItemId is 10317913 or 10317914)
        {
            // These charges are paid only when the three inputs are committed by C1650.
            await SendAsync(stream,s,1,44,Packets.Fail(20),"rune-tool-dedicated44");
            return;
        }
        if (item.ItemId==490708240)
        {
            await UsePrivilegeCapsuleAsync(stream,s,slot,instance);
            return;
        }
        if (item.ItemId==490711013)
        {
            await OpenDanjinItemAsync(stream,s,slot,item.ItemId,body);
            return;
        }
        if (item.ItemId==490711012 && (s.Phase!="Town" || s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 ||
            s.Selected.Level<1 || s.DanjinTownSpeedUntil>Environment.TickCount64 ||
            !CharStore.AllowedBagPosition(s.Selected,item.ItemId,slot)))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"danjin-town-speed-denied44");
            return;
        }
        if (item.ItemId == ElfForest.Spice)
        {
            await UseForestSpiceAsync(stream,s,slot,instance);
            return;
        }
        if (CharStore.SpecialTicket(item.ItemId))
        {
            long effect=ActivityResetCN.Effect(item.ItemId);
            string restored=effect switch
            {
                490709248=>"根特皇宫 6 次",
                490709249=>"记忆之地 3 次",
                490709250=>"无底坑道 3 次",
                490709251 or 490709601=>"暗黑神殿 2 次",
                490709252 or 490709602=>"痛苦地下室 2 次",
                490709253 or 490709603=>"荆棘乐园 1 次",
                490709254 or 490709604=>"德洛斯矿山外围 1 次",
                490709255 or 490709605=>"绝望摇篮 1 次",
                490709256 or 490709606=>"远古墓地 1 次",
                _=>null
            };
            var used=s.Phase=="Town" && s.SpecialRunPartyId==0 && s.SpecialRunKind==0 ?
                _store.UseSpecialTicket(s.Selected,slot,item.ItemId,DateTimeOffset.UtcNow) : null;
            if(used==null)
            {
                await SendAsync(stream,s,1,44,Packets.Fail(20),"special-ticket-unavailable44");
                if(restored!=null)
                    await ActivityFeedbackAsync(stream,s,"重置失败，券已保留。请用完对应地下城今日特殊奖励次数，再回城使用。");
                return;
            }
            ApplyTicketRow(s,used);
            var response=new List<byte>{1};
            Wire.PutU16(response,slot);
            response.Add(list);
            Wire.PutU32(response,instance);
            Wire.PutU32(response,(uint)item.ItemId);
            await SendAsync(stream,s,1,44,response.ToArray(),"special-ticket44");
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,item.Count>1?item.ItemId:uint.MaxValue,
                item.Count-1,CharStore.GetUnsealed(used),CharStore.GetDurability(used)),"special-ticket14");
            if(CharStore.HopeUseTicket(item.ItemId))
            {
                await RefreshHopeAsync(stream,s);
                return;
            }
            if(restored!=null)
                await ActivityFeedbackAsync(stream,s,$"今日特殊奖励次数已恢复 · {restored}");
            if(CharStore.ChesterTicket(effect))
            {
                await SendAsync(stream,s,0,1734,RewardCountsFor(used),"chester-ticket1734");
                if(effect is not (10314843 or 490709248))
                {
                    await SendAsync(stream,s,0,707,Array.Empty<byte>(),"adventure-ticket707");
                    foreach(var peer in OtherAdventureMembers(s))
                        await SendToSessionAsync(peer,0,707,Array.Empty<byte>(),"adventure-ticket-account707");
                }
                return;
            }
            await SendDungeonCountsAsync(stream,s);
            if(item.ItemId is >=10318001 and <=10318003 && !IsSpecialChannel(s,105))
                await SendExileCounts1947Async(stream,s);
            if(item.ItemId is 10313049 or 10313951 or 10315111 or 490709257 && !IsOculusChannel(s))
            {
                var c=CharStore.GetDungeonCounts(used,DateTimeOffset.UtcNow);
                await SendAsync(stream,s,0,1734,RewardCountsFor(used),"oculus-ticket-reward1734");
                await SendAsync(stream,s,0,1769,OculusRules.CountsPacket(c,(ushort)(item.ItemId==10315111?3:0)),"oculus-ticket-entry1769");
            }
            if((CharStore.CrowDailyTicket(effect) || item.ItemId is 10319668 or 10319669 or 490709260)
                && !IsSpecialChannel(s,107))
            {
                var c=CharStore.GetDungeonCounts(used,DateTimeOffset.UtcNow);
                await SendAsync(stream,s,0,537,BlackCrowRun.EntryCounts537(c),"blackcrow-ticket-entry537");
                await SendAsync(stream,s,0,1734,RewardCountsFor(used),"blackcrow-ticket-reward1734");
            }
            return;
        }
        if (RuneBook.Box(item.ItemId)!=null)
        {
            await OpenRuneBoxAsync(stream,s,slot,item.ItemId,body);
            return;
        }
        if (LegacyJars.Handles(item.ItemId))
        {
            await OpenLegacyJarAsync(stream,s,slot,item.ItemId,body);
            return;
        }
        if (await UseGrowthTicketAsync(stream, s, s.Selected, slot, item.ItemId, 44, instance)) return;
        if (await HandleGrowthItemUseAsync(stream,s,body)) return;
        // 490024725 is a booster. Only the existing gift transaction can open it.
        if (item.ItemId == AssaultGiftBox || (item.ItemId == AssaultPotion && !MayUseAssaultPotion(s)))
        {
            await SendAsync(stream, s, 1, 44, Packets.Fail(20), "assault-gift-restricted44");
            await ActivityFeedbackAsync(stream,s,!Activities.Enabled(320) ? "合金战士初上阵当前未开启，道具已保留。" :
                item.ItemId==AssaultGiftBox ? "请在城镇通过原礼盒窗口开启 AT-SO步行者的礼物。" :
                !AssaultPotionClass(s.Selected) ? "合金战士成长秘药限 1 至 99 级合金战士使用，未扣秘药。" :
                s.Phase!="Town" ? "请回到城镇后使用合金战士成长秘药。" :
                s.AssaultPotionClears>0 ? $"成长秘药还可加成 {s.AssaultPotionClears} 次通关，未重复使用。" :
                "成长秘药冷却中，未扣秘药。");
            return;
        }
        if (GiftCatalog.IsCreatureConsumable(item.ItemId))
        {
            await UsePetItemAsync(stream,s,slot,list,instance,itemCode);
            return;
        }
		if (item.ItemId == AdventureMastery.CapsuleId)
		{
			await UseMasteryCapsuleAsync(stream, s, slot, instance);
			return;
		}
		if (AdventureRules.Product(item.ItemId) is { } product)
		{
			await UseAdventureItemAsync(stream, s, slot, instance, product);
			return;
		}
		if (QuestCatalog.IsStoryItem(item.ItemId) || QuestCatalog.IsStoryItem(itemCode))
		{
			await UseStoryBookAsync(stream, s, slot, instance, itemCode, item.ItemId);
			return;
		}
		if (item.ItemId == CharStore.AirshipItem || itemCode == CharStore.AirshipItem)
		{
			if (item.ItemId != CharStore.AirshipItem || (itemCode != 0 && itemCode != CharStore.AirshipItem))
				await SendAsync(stream, s, 1, 44, Packets.Fail(20), "airship-slot-mismatch44");
			else await BoardAirshipAsync(stream, s, slot, 0, actionPacket: false, instance: instance);
			return;
		}
        if (ExpertJobs.IsTool(item.ItemId) && !ExpertJobs.CanExtract(s.Selected, item.ItemId))
        {
            await SendAsync(stream, s, 1, 44, Packets.Fail(20), "extractor-restricted44");
            return;
        }
        if (ExpertJobs.IsRecipe(item.ItemId))
        {
            await LearnExpertRecipeAsync(stream, s, slot, instance, (uint)item.ItemId);
            return;
        }
        bool avatarBox=AvatarChangeCN.Tool(item.ItemId)!=0;
        if (avatarBox && !PortableEquipmentReady(s,item.ItemId,slot))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"avatar-option-tool-denied44");
            await ActivityFeedbackAsync(stream,s,"请在普通城镇使用未锁定的装扮属性调整箱。");
            return;
        }
        if (item.ItemId==BrightEmblemCN.Ticket && !PortableEquipmentReady(s,item.ItemId,slot))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"bright-emblem-denied44");
            await ActivityFeedbackAsync(stream,s,"请在普通城镇或赛丽亚房间使用未锁定的玲珑徽章升级券。");
            return;
        }
        bool portableInherit=EquipmentInheritance.Device(item.ItemId);
        bool portableTexture=EquipmentInheritance.TextureTool(item.ItemId);
        if ((portableInherit || portableTexture) && !PortableEquipmentReady(s,item.ItemId,slot))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"equipment-tool-denied44");
            await ActivityFeedbackAsync(stream,s,portableInherit
                ? "请在普通城镇或赛丽亚房间，使用背包里未锁定的继承装置。"
                : "请在普通城镇或赛丽亚房间，使用背包里未锁定的材质转换器。");
            return;
        }
        bool portableForge=WeaponCraftCN.Furnace(item.ItemId);
        if (portableForge && !PortableForgeReady(s,item.ItemId,slot))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"forge-selection44");
            return;
        }
        bool portableAmplifier=CharStore.PortableAmplifier(item.ItemId);
        bool portableUpgrade=PortableReinforcement.Machine(item.ItemId);
        if (portableUpgrade && !PortableUpgradeReady(s,item.ItemId))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"portable-upgrade-denied44");
            if (LostLandCN.Machine(item.ItemId))
                await ActivityFeedbackAsync(stream,s,LostLandCN.UpgradeHint(item.ItemId));
            return;
        }
        if ((item.ItemId == CharStore.SewingMachine || portableAmplifier) &&
            (!(portableAmplifier ? CanUsePortableAmplifier(s,item.ItemId) : CanUseSewing(s)) ||
             !CharStore.AllowedBagPosition(s.Selected,item.ItemId,slot) ||
             CharStore.LockedInBag(s.Selected,slot)))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"equipment-select-denied44");
            if (item.ItemId == CharStore.SewingMachine)
                await ActivityFeedbackAsync(stream,s,SewingUnavailable(s));
            return;
        }
        if (AvatarDyes.IsMaterial(item.ItemId) && (s.Phase != "Town" ||
            !CharStore.AllowedBagPosition(s.Selected,item.ItemId,slot) || CharStore.LockedInBag(s.Selected,slot)))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"dye-window-rejected44");
            return;
        }
        bool adjustment = portableForge || item.ItemId==490710301 || AvatarDyes.IsMaterial(item.ItemId) || portableUpgrade || portableAmplifier || item.ItemId == CharStore.SewingMachine || CharStore.DaphneTool(item.ItemId) || HopeShops.Conversion(item.ItemId) || CharStore.RepairTool(item.ItemId) ||
            portableInherit || portableTexture || avatarBox || item.ItemId is 490026233 or 490026250 or 490026300 ||
            item.ItemId==490025101 || ReinforcementTickets.Active.ContainsKey(item.ItemId) ||
            EquipmentCraftCatalog.Data.Value.Tickets.ContainsKey(item.ItemId) ||
            item.ItemId==DanjinClassic.Jar || CharStore.GoldAmplificationBook(item.ItemId) ||
            DirectBeads.Active(item.ItemId) || ModCatalog.Data.Gifts.ContainsKey(item.ItemId) ||
            EquipmentCraftCatalog.Data.Value.Books.ContainsKey(item.ItemId) ||
            EquipmentCraftCatalog.Data.Value.Purify.ContainsKey(item.ItemId) ||
            ExpertJobs.IsTool(item.ItemId) || EquipmentAdjustments.Data.Value.Quality.ContainsKey(item.ItemId) || PetBeads.Rules.Value.ContainsKey(item.ItemId);
		long remaining = item.Count - (adjustment ? 0 : 1);
		// Selection windows do their own consumption when the player confirms.
		// Never consume an equipment row or a crafting book on an opening click.
        var saved = adjustment ? s.Selected : _store.UseBagConsumable(s.Selected,slot,item.ItemId,s.PotionReadyAt);
		if (saved == null)
		{
			await SendAsync(stream, s, 1, 44, Packets.Fail(20), "use-stackable-savefail44");
            if(item.ItemId==SummerFruit.EpicElixir)
                await ActivityFeedbackAsync(stream,s,SummerFruit.EpicFactor(s.Selected,DateTimeOffset.UtcNow)==2
                    ? "史诗Buff药剂仍在生效，不能叠加。未扣除药剂。"
                    : "史诗Buff药剂使用失败，请查看冷却和道具状态。未扣除药剂。");
            if(item.ItemId==AssaultPotion)
                await ActivityFeedbackAsync(stream,s,"成长秘药未使用，请检查道具锁和所在栏位。");
			return;
		}
		ApplyTicketRow(s, saved);
        if (item.ItemId==490711012) s.DanjinTownSpeedUntil=Environment.TickCount64+300_000;
        if (item.ItemId == AssaultPotion)
        {
            s.AssaultPotionClears = 3;
            s.AssaultPotionReadyAt = Environment.TickCount64 + 10_000;
        }
		var ack = new List<byte> { 1 };
		Wire.PutU16(ack, slot);
		ack.Add(list);
		Wire.PutU32(ack, instance);
		Wire.PutU32(ack, itemCode != 0 ? itemCode : (uint)item.ItemId);
		await SendAsync(stream, s, 1, 44, ack.ToArray(), "use-stackable-ok44");
		await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, remaining > 0 ? item.ItemId : uint.MaxValue, remaining, CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "use-stackable-update14");
        if(item.ItemId==AssaultPotion)
            await ActivityFeedbackAsync(stream,s,"合金战士成长秘药 · 接下来 3 次通关经验为 1.5 倍，重选角色或重登后失效。");
        if(item.ItemId==490026233)
            await ActivityTextAsync(stream,s,"+10 勋章强化券 · 确认后将覆盖原强化等级，请留意当前数值。",true);
        if(item.ItemId==490026250)
            await ActivityTextAsync(stream,s,"勋章强化器 · +7 至 +9 失败会下降 3 级，+10 及以上失败会损坏勋章，请确认后再强化。",true);
        if(item.ItemId==SummerFruit.EpicElixir)
            await ActivityFeedbackAsync(stream,s,"史诗Buff药剂已生效 10 分钟 · 智慧的引导和黑鸦周常领主的基础史诗掉率提高至 2 倍。");
        if(item.ItemId==SummerFruit.Elixir)
            await ActivityFeedbackAsync(stream,s,"远古精灵的超级秘药已生效 10 分钟 · 可获得的通关经验提升至 3 倍。");
        if (RegularPotions.Items.TryGetValue(item.ItemId, out var consumed) &&
            (s.AcceptedQuests.Contains(consumed.Title) ||
             (consumed.Second != 0 && s.AcceptedQuests.Contains(consumed.Second))))
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,saved),"consumable-title561");
		_log.Write($"DIAG op44-use id={s.Selected.Id} slot={slot} item={item.ItemId} remaining={remaining}");
	}

    private MoveOutcome MoveEquipmentItemspace(GameSession s, byte firstList, ushort firstSlot, uint firstCode,
        ushort secondSlot, uint secondCode, uint count)
    {
        if (count > 1) return MoveFail("equipment is not stackable");
        var row = s.Selected;
        var worn = CharStore.GetEquipment(row).ToList();
        var bag = CharStore.GetInventory(row);
        // The native UI may put the empty bag slot FIRST on unequip.
        // These are two positions for an exchange, not a transfer direction.
        bool wornFirst = firstList is 3 or 17;
        int bagSlot = wornFirst ? secondSlot : firstSlot;
        int actorSlot = wornFirst ? firstSlot : secondSlot;
        bool automatic = secondSlot == ushort.MaxValue;
        if (firstSlot == ushort.MaxValue) return MoveFail("missing first equipment slot");
        if (automatic && wornFirst)
        {
            bagSlot = CharStore.FreeEquipmentSlot(row);
            if (bagSlot < 0) return MoveFail("backpack is full");
        }
        if (bagSlot < 3 || bagSlot > 40 + CharStore.GetExpansionExtraSlots(row) ||
            bag.Count(i => i.Slot == bagSlot) > 1)
            return MoveFail("invalid or ambiguous bag slot");
        var inBag = bag.FirstOrDefault(i => i.Slot == bagSlot);
        int fits = inBag.ItemId > 0 ? CharStore.WornSlotForEquipment(inBag.ItemId) : -1;
        if (automatic && !wornFirst)
        {
            if (fits < 0) return MoveFail("no equipment in the requested bag slot");
            actorSlot = CharStore.ActorSlotForEquipSlot(fits);
        }
        int equip = CharStore.InternalSlotForActorSlot(actorSlot);
        if (((equip < 11 || equip > 23) && equip != CharStore.OffHandSlot) ||
            CharStore.ActorSlotForEquipSlot(equip) != actorSlot || worn.Count(i => i.EquipSlot == equip) > 1)
            return MoveFail("invalid or ambiguous worn slot");
        var onBody = worn.FirstOrDefault(i => i.EquipSlot == equip);
        if (onBody.ItemId == 0 && inBag.ItemId == 0) return MoveFail("both positions are empty");

        // The two op19 values are the pre-move item codes (0 = empty).
        // A duplicate click must not reverse the move we just saved. Only
        // an automatically chosen destination has no client-side snapshot.
        static long Item(uint code) => code == uint.MaxValue ? 0L : code;
        if (Item(firstCode) != (wornFirst ? onBody.ItemId : inBag.ItemId) ||
            (!automatic && Item(secondCode) != (wornFirst ? inBag.ItemId : onBody.ItemId)))
            return MoveFail("equipment positions changed") with { RefreshEquipment = true };
        if (inBag.ItemId > 0 && (inBag.Count != 1 || inBag.ItemId >= uint.MaxValue || fits < 0 ||
            (equip != CharStore.OffHandSlot && fits != equip) || !_store.CanPutOn(row, inBag.ItemId, equip)))
            return MoveFail("equipment cannot be placed in that slot");

        if (CharStore.SecondMyth(worn,inBag.ItemId,equip))
            return MoveFail("second myth equipment") with { RefreshEquipment = true };
        if (inBag.ItemId > 0) bag.Remove(inBag);
        if (onBody.ItemId > 0) worn.Remove(onBody);
        if (onBody.ItemId > 0) bag.Add((bagSlot, onBody.ItemId, 1L));
        if (inBag.ItemId > 0) worn.Add((equip, (uint)inBag.ItemId));
        var saved = _store.CommitEquipmentMove(row, worn, bag, bagSlot, equip);
        if (saved == null) return MoveFail("equipment save rejected") with { RefreshEquipment = true };
        ApplyTicketRow(s, saved);
        return new MoveOutcome(true, "", inBag.ItemId > 0 ? inBag.ItemId : onBody.ItemId, 1u,
            (ushort)(wornFirst ? bagSlot : actorSlot), true, true, new List<int>());
    }

	private MoveOutcome MoveRearrangeItemspace(GameSession s, ushort srcSlot, uint srcCode, ushort dstSlot, uint dstCode, uint moveCount)
	{
		CharRow selected = s.Selected;
		List<(int, long, long)> inventory = CharStore.GetInventory(selected);
		(int, long, long) item = inventory.FirstOrDefault(((int Slot, long ItemId, long Count) i) => i.Slot == srcSlot);
		(int, long, long) item2 = inventory.FirstOrDefault(((int Slot, long ItemId, long Count) i) => i.Slot == dstSlot);
		if (item.Item2 <= 0 && item2.Item2 <= 0)
		{
			return MoveFail("both inventory move slots are empty");
		}
		if (inventory.Count(i => i.Item1 == srcSlot) > 1 || inventory.Count(i => i.Item1 == dstSlot) > 1)
			return MoveFail("ambiguous bag slot");
		if ((srcCode == uint.MaxValue ? 0u : srcCode) != item.Item2 ||
			(dstCode == uint.MaxValue ? 0u : dstCode) != item2.Item2)
			return MoveFail("bag positions changed") with { RefreshEquipment = true };
		if (srcSlot < 3 || dstSlot < 3 || CharStore.LockedInBag(selected,srcSlot) || CharStore.LockedInBag(selected,dstSlot))
			return MoveFail("reserved backpack position");
		bool gear = IsGear(item.Item2) || IsGear(item2.Item2);
		bool individual = gear || CharStore.SeparateCopies(item.Item2) || CharStore.SeparateCopies(item2.Item2);
		if (individual && (moveCount > 1 || (CharStore.SeparateCopies(item.Item2) && item.Item3 > 1) ||
			(CharStore.SeparateCopies(item2.Item2) && item2.Item3 > 1)))
			return MoveFail("this item is not stackable");
		if (item.Item2 > 0 && !CharStore.AllowedBagPosition(selected,item.Item2,dstSlot))
		{
			return MoveFail($"item {item.Item2} cannot move to slot {dstSlot}");
		}
		if (item2.Item2 > 0 && !CharStore.AllowedBagPosition(selected,item2.Item2,srcSlot))
		{
			return MoveFail($"item {item2.Item2} cannot move to slot {srcSlot}");
		}
		uint moveValue;
		// An equipment move exchanges slots even when both template IDs
		// are equal. Stacking would merge two independent sets of attributes.
		if (moveCount == 0 || individual)
		{
			if (item.Item2 > 0) inventory.Remove(item);
			if (item2.Item2 > 0) inventory.Remove(item2);
			if (item.Item2 > 0)
			{
				inventory.Add((dstSlot, item.Item2, item.Item3));
			}
			if (item2.Item2 > 0)
			{
				inventory.Add((srcSlot, item2.Item2, item2.Item3));
			}
			moveValue = item2.Item2 > 0 ? 0u : moveCount;
		}
		else
		{
			if (item.Item2 <= 0)
			{
				return MoveFail("cannot split an empty slot");
			}
			if (moveCount > item.Item3)
			{
				return MoveFail("invalid item move quantity");
			}
			if (item2.Item2 > 0 && item2.Item2 != item.Item2)
			{
				return MoveFail("cannot merge different items");
			}
			inventory.Remove(item);
			long num = item.Item3 - moveCount;
			if (num > 0)
			{
				inventory.Add((srcSlot, item.Item2, num));
			}
			if (item2.Item3 > int.MaxValue - (long)moveCount)
				return MoveFail("stack limit exceeded");
			if (item2.Item2 > 0) inventory.Remove(item2);
			long item3 = item2.Item3 + moveCount;
			inventory.Add((dstSlot, item.Item2, item3));
			moveValue = moveCount;
		}
		if (_store.CommitBagMove(selected, inventory, srcSlot, dstSlot, gear, moveCount>0 && !individual) == null)
		{
			return MoveFail("persist failed");
		}
		long itemId = ((item.Item2 > 0) ? item.Item2 : item2.Item2);
		return new MoveOutcome(Ok: true, "", itemId, moveValue, dstSlot, MainBagChanged: true, WornChanged: false, new List<int>());
		static bool IsGear(long id) => id > 0 && (CharStore.CategoryRange(id).Start == 9
			|| CharStore.WornSlotForEquipment(id) >= 0);
	}

    // N473 is independent from the premium list. Only the two QQ grades have a
    // PCbang_Buff in chn_qqpcroompremium.etc. N474 removes the last grade only.
    private async Task SendPcRoomBuffAsync(Stream stream,GameSession s,string label,DateTimeOffset now)
    {
        uint buff = s.Perks.RoomType switch { 128 => 1249u, 129 => 1250u, _ => 0u };
        if (s.PcRoomBuff != 0 && s.PcRoomBuff != buff)
        {
            var remove = new List<byte>(5) { 1 };
            Wire.PutU32(remove,s.PcRoomBuff);
            await SendAsync(stream,s,0,474,remove.ToArray(),"pcroom-end474");
            s.PcRoomBuff=0;
        }
        if (buff == 0) return;
        // The captured N473 had an absolute 06:00 China expiry. Reissue at daily
        // refresh for a continuing session, using the same day as PC rewards.
        var cn=now.ToOffset(TimeSpan.FromHours(8));
        var reset=new DateTimeOffset(cn.AddHours(-6).Date.AddDays(1).AddHours(6),cn.Offset);
        var packet = new List<byte>(17) { 1 };
        Wire.PutU32(packet,buff);
        Wire.PutU32(packet,checked((uint)reset.ToUnixTimeSeconds()));
        Wire.PutU32(packet,0);
        Wire.PutU32(packet,1);
        await SendAsync(stream,s,0,473,packet.ToArray(),label);
        s.PcRoomBuff=buff;
    }

	private async Task TownBurstAsync(Stream stream, GameSession s, bool entering = false)
	{
        await SendOzmaDraftAsync(stream,s);
        await RecoverRaidCardsAsync(stream,s);
        await RecoverHopeCardAsync(stream,s);
        await RecoverStoryCardsAsync(stream,s);
        await DeliverCompassReturnsAsync(s);
        await DeliverStoryCardMailAsync(s);
        await FlushAradMailAsync(s);
        await DeliverDevilHelpersAsync(s);
        if(s.Selected is {} visitor && visitor.AccountId==s.Account)
            ApplyTicketRow(s,_store.CollectLegacyFragments(visitor));
        if(s.Selected!=null){ApplyTicketRow(s,_store.NormalizeDenseOre(s.Selected));ApplyTicketRow(s,_store.MigrateMedals(s.Selected));ApplyTicketRow(s,_store.SyncAccountQuests(s.Selected));}
		byte[] array = Packets.UserArea((uint)(s.Selected?.Id ?? 0), s.Town, s.Area, s.X, s.Y, s.Dir);
		_log.Write($"DIAG op23-layout id={s.Selected?.Id} town={s.Town} area={s.Area} x={s.X} y={s.Y} bytes={BitConverter.ToString(array)}");
		await SendAsync(stream, s, 0, 23, array, "town-area23");
		await SendAsync(stream, s, 0, 24, Packets.AreaUsersSelf(s.Town, s.Area, (uint)(s.Selected?.Id ?? 0), s.X, s.Y, s.Dir), "town-areausers24");
		if (s.PartyId == 0) await SendAsync(stream, s, 0, 9, NativePartyInfo(s), "town-party9");
		await SendAsync(stream, s, 0, 105, S100LogBytes.TownParty105.ToArray(), "town-party105");
		await SendAsync(stream, s, 0, 2, UserInfo637For(s, 2), "town-userinfo637");
		if (s.Selected != null && s.Account == s.Selected.AccountId) _store.NoteAdventureLogin(s.Selected);
		await PublishAdventureAsync(stream, s, s, reply: false);
		await SendElitePartiesAsync(stream, s);
		await SendMasteryIfChangedAsync(stream, s, force: true);
		await SendAsync(stream, s, 0, 13, Packets.ItemHead13(), "town-item13-head");
		await SendAsync(stream, s, 0, 1437, S100LogBytes.Town1437.ToArray(), "town-1437");
		await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(47u), "town-item13-c47");
        // 穿戴有技能要求的光剑时，先同步实际已学技能，避免首轮校验请求卸剑。
        bool earlySkills=s.Selected is {} equipped && CharStore.WearsLearnedLightSword(equipped);
        if (earlySkills)
            await SendAsync(stream,s,0,19,SkillPacketFor(s),"town-skill19");
		await SendAsync(stream, s, 0, 2, TownUserInfo549For(s), "town-userinfo549");
		await EnsureLevel100MailAsync(s);
		uint townGold = (((object)s.Selected != null) ? ((uint)Math.Max(0, CharStore.GetGold(s.Selected))) : 0u);
		List<(int Slot, long ItemId, long Count)> townInv = (((object)s.Selected == null) ? new List<(int, long, long)>() : CharStore.GetInventory(s.Selected));
		ushort townExtra = (ushort)(((object)s.Selected != null) ? CharStore.GetExpansionExtraSlots(s.Selected) : 0);
		await SendAsync(stream, s, 0, 13, Packets.ItemMain13Town(townGold, townInv, townExtra, CharStore.GetUnsealed(s.Selected), CharStore.GetDurability(s.Selected)), "town-item13-main");
		s.BackpackInitSent = true;
        await SendNpcFavorAsync(stream,s);
		await SendQuickbarReconcileAsync(stream, s);
		_log.Write($"DIAG town-item13-main id={s.Selected?.Id} count={2 + townInv.Count + ((!townInv.Any(((int Slot, long ItemId, long Count) i) => i.ItemId == 8474)) ? 1 : 0)} gold={townGold} extraSlots={townExtra} (no equip rows, equipped stays in op2)");
        await SendAvatarInventoryAsync(stream, s);
        await SendPetsAsync(stream,s);
		// Pet bag has already been restored above.
		await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(31u), "town-item13-c31");
		await InitializeAradAsync(stream, s);
		await SendAsync(stream, s, 0, 13, MedalInventory(s.Selected), "town-item13-c38");
		await SendAsync(stream, s, 0, 13, TalismanInventory(s.Selected), "town-item13-c46");
		if (s.Selected != null)
		{
			foreach (var wt in CharStore.GetWornTalismans(s.Selected))
			{
				await SendAsync(stream, s, 0, 14, TalismanWorn14(wt), "town-talisman-worn14");
			}
		}
		await SendJadesAsync(stream, s);
		await SendCompassesAsync(stream, s);
		ushort num = (ushort)(((object)s.Selected == null) ? 8 : CharStore.GetCargoCapacity(s.Selected));
        await SendAsync(stream,s,0,13,Packets.PersonalCargo13(s.Selected),"town-item13-c2");
		await SendAsync(stream, s, 0, 13, AccountCargo13(s), "town-item13-c12");
		await SendAsync(stream, s, 0, 205, ExpertJobs.Details(s.Selected), "town-205");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_0.ToArray(), "town-537-0");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_1.ToArray(), "town-537-1");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_2.ToArray(), "town-537-2");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_3.ToArray(), "town-537-3");
		if (s.Selected != null)
		{
			var townCounts = CharStore.GetDungeonCounts(s.Selected, DateTimeOffset.UtcNow);
            await PublishAltarEntriesAsync(stream,s);
            if(CharStore.HopeUnlocked(s.Selected))
                await SendAsync(stream,s,0,537,CharStore.HopeEntryCounts(s.Selected,DateTimeOffset.UtcNow),"town-hope537");
			await SendAsync(stream, s, 0, 537, BlackCrowRun.EntryCounts537(townCounts), "town-blackcrow-537");
			await SendAsync(stream, s, 0, 1734, RewardCountsFor(s.Selected), "town-reward-counts1734");
			await SendRaidEntranceInfoAsync(stream, s);
		}
		await SendAsync(stream, s, 0, 1947, s.Selected==null?S100LogBytes.Town1947.ToArray():ExileCounts1947(s.Selected,DateTimeOffset.UtcNow), "town-1947");
		if(s.SpecialRunKind==7&&s.Exile!=null)await SendExileProgressAsync(stream,s);
		await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14A(), "town-item14a");
		await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14B(), "town-item14b");
        await SendPremiumContractsAsync(stream,s);
		await SendAsync(stream, s, 0, 1617, S100LogBytes.Town1617.ToArray(), "town-1617");
		byte[] array2 = S100LogBytes.Town86.ToArray();
		array2[1] = (byte)s.Selected.Id;
		await SendAsync(stream, s, 0, 86, array2, "town-86");
		await SendAsync(stream, s, 0, 251, S100LogBytes.Town251.ToArray(), "town-251");
		await PublishSkinsAsync(stream,s);
        if (!earlySkills)
            await SendAsync(stream, s, 0, 19, SkillPacketFor(s), "town-skill19");
		await SendAsync(stream, s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "town-noti120");
        await EpicMachineInfoAsync(stream,s);
        await SendEpicPieceListAsync(stream,s);
		await SendSwitchInventoryAsync(stream,s,"town-1361");
		await SendAsync(stream, s, 0, 172, S100LogBytes.Town172.ToArray(), "town-172");
		await SendAsync(stream, s, 0, 174, S100LogBytes.Town174.ToArray(), "town-174");
		await SendAsync(stream, s, 0, 528, S100LogBytes.Town528.ToArray(), "town-528");
		await SendPcRoomBuffAsync(stream,s,"town-473",DateTimeOffset.UtcNow);
        await PublishAuctionServicesAsync(stream,s);
		s.Phase = "Town";
        s.TownAvatarRefreshPending = false;
        await GuildLoginAsync(stream,s);
        await PublishRoleFriendsAsync(s);
        if(s.Selected!=null)await RefreshFriendPresenceAsync(s.Selected.Id);
        await SyncFestivalRaidReceiptsAsync(s);
        await SaveRecommendedClear03Async(s,booked:true,entering:true);
        await RefreshForestSpiceAsync(stream,s,FestivalDay(DateTimeOffset.UtcNow));
        await LoadElfRingAsync(s);
        await RecordTreeFactAsync(s,login:true);
        await UpdateJourneyAsync(s,JourneyFact.Login);
        await RecordWeeklyActionAsync(s,WeekEvent.Login);
        await PublishPrivilegeAsync(stream,s);
        await PublishAbaddonAsync(stream,s);
        await PublishGraveAsync(stream,s,true);
        await PublishDazzlementAsync(stream,s);
        await PublishLandCountAsync(stream,s);
        await PublishDarkWorldAsync(stream,s);
        await PublishFestivalTownAsync(stream,s);
        await PublishJarsAsync(stream,s);
        await PublishJourneyAsync(stream,s);
        await RecordFestivalTimeAsync(s);
        await PublishBattlePassAsync(stream,s);
        await PublishAccelerationEntryAsync(stream,s,reopen:entering);
        await PublishBladeSongAsync(stream,s); // 成长加速作战进城 noti1589+2085（活动关着不发）
	}

    private bool CanRetryWisdom(GameSession s) => s.Selected != null && s.Account == s.Selected.AccountId &&
        (WatcherDungeons.Handles(s.DungeonId)
            ? CharStore.CanEnterWatcher(s.Selected, s.DungeonId, s.DungeonDifficulty, FestivalDiscount(s),Activities,JewelDungeonBonus(s,s.DungeonId,18))
            : CharStore.CanEnterWisdom(s.Selected, s.DungeonDifficulty, FestivalDiscount(s),Activities,JewelDungeonBonus(s,s.DungeonId,18)));
    private async Task DispatchAsync(Stream stream,GameSession s,string remote,ushort op,byte[] body){
        if (op == 37) s.RoomLoad?.Received();
        if (op is 4 or 7 or 42) s.RoomLoad = null;
        if (_testCommandContext.Value) { await DispatchTestSerializedAsync(stream,s,remote,op,body); return; }
        await _testCommandGate.WaitAsync();
        _testCommandContext.Value = true;
        try { await DispatchTestSerializedAsync(stream,s,remote,op,body); }
        finally { _testCommandContext.Value = false; _testCommandGate.Release(); }
    }
    private async Task DispatchTestSerializedAsync(Stream stream,GameSession s,string remote,ushort op,byte[] body,RubyFloor03.Run rubyFrom72=null){
        using var rateScope=GmPanelRates.Begin();
        if (await HandleCareerPreviewAsync(stream,s,op,body)) return;
        await ObserveTownTitleAsync(stream,s);
        var before=s.Selected;
        // C21 / C680 等会在成功回执时更新本地计数。记录交易前的共享余额，
        // 在对应回执之后用已提交的绝对值收尾，包括已耗尽的最后一个材料。
        FestivalMaterials? walletBefore = op is 21 or 44 or 95 or 680 or 681 && CurrentPlayer(s)
            ? _store.AdventureMaterials(s.Account).Festival : null;
        if (op is 4 or 7) { s.SeriaEntryTown=0; s.SeriaDoorSentUntil=0; }
        await DispatchCoreAsync(stream,s,remote,op,body,rubyFrom72);
#if CN100_SHORTCUTS
        if (op == 37 && s.Phase == "Dungeon") NoteShortcutRoomLoad(s);
#endif
        await ObserveTownTitleAsync(stream,s);
        await UpdateTownRestAsync(stream,s);
        if (s.Phase == "Town" && s.Selected is { } actor && _clocks03.TryGetValue(s, out var growthClock) &&
            growthClock.Character == actor.Id && growthClock.AccelerationOffered &&
            (actor.Level >= 100 || growthClock.AccelerationPending &&
                growthClock.AccelerationEligible != CanOfferAcceleration(s)))
            await PublishAccelerationEntryAsync(stream,s,refreshActor:actor.Level >= 100);
        await MaybeRefreshDevilAsync(stream,s);
        if (s.Phase=="Town" && (op is 42 or 72 || !ReferenceEquals(before,s.Selected)))
        {
            await RecoverRaidCardsAsync(stream,s);
            await RecoverHopeCardAsync(stream,s);
            await RecoverStoryCardsAsync(stream,s);
        }
        await MaybeAutomaticCardAsync(stream,s,DateTimeOffset.UtcNow);await MaybePublishOculusAsync(s,DateTimeOffset.UtcNow);await MaybePublishExileAsync(s,DateTimeOffset.UtcNow);
        // Track actual fatigue spent on this entry even when there is no pet.
        if(op is 16 or 45 or 1858 && before!=null && s.Selected?.Id==before.Id &&
           s.Phase is "DungeonSelect" or "Dungeon" && (GmPanelRates.FreeFatigue || CharStore.GetFatigue(before)>CharStore.GetFatigue(s.Selected)))
            s.MaterialRunPaid=true;
        if (op is 16 or 45 or 1858 && before != null && s.Selected?.Id == before.Id &&
            s.EntryPetSerial != 0 && s.Phase is "DungeonSelect" or "Dungeon" &&
            s.EntryPetSerial == PetProgress.Equipped(s.Selected)?.Serial)
        {
            int paid = CharStore.GetFatigue(before) - CharStore.GetFatigue(s.Selected);
            if (paid > 0) s.PetFatiguePaid += paid;
        }
        if ((op is 45 or 1858 || op==16 && s.SpecialRunKind!=11) && before!=null)
            await EventFatigueAsync(stream,s,before,DateTimeOffset.UtcNow);
        if (s.FestivalSample is {} sample && Environment.TickCount64-sample.Tick>=60_000)
            await RecordFestivalTimeAsync(s);
        if (before is { Level: < 100 } && s.Selected?.Id == before.Id && s.Selected.Level >= 100 && CurrentPlayer(s))
            await EnsureLevel100MailAsync(s);
        if (before!=null && s.Selected?.Id==before.Id && s.Selected.Level>before.Level && CurrentPlayer(s) &&
            ExpertJobs.Current(before)!=0 && ExpertJobs.State(before)?["level"]?.GetValue<int>() !=
                ExpertJobs.State(s.Selected)?["level"]?.GetValue<int>())
            await SendAsync(stream,s,0,205,ExpertJobs.Details(s.Selected),"expert-level205");
        await SyncAdventureAfterCommandAsync(stream, s, before, op);
        if (walletBefore is {} prior && CurrentPlayer(s) && s.Selected.Id==before.Id &&
            _store.AdventureMaterials(s.Account) is {} balance && balance.Festival!=prior &&
            (s.AdventureOwner!=s.Selected.Id || op is 21 or 680 or 681 || balance!=s.Adventure.Materials))
            await SendAsync(stream,s,0,13,Packets.AradInventory(balance),"festival-settled44-13");
        if (op!=1421 && before!=null && s.Selected?.Id==before.Id && s.Phase=="Town" &&
            before.StateJson!=s.Selected.StateJson && SkillSwitchCN.Has(before))
            await SyncSwitchChangesAsync(stream,s,before);
        // Explicit manual turn-ins use a town interaction. Only a committed,
        // previously accepted quest on this character can create one fact.
        // Exclude story-step resume, ordinary speech and all practice rounds.
        bool townHandIn=op==17 && before!=null && s.Selected?.Id==before.Id &&
            !ReferenceEquals(s.Selected,before) && s.Phase=="Town" && CurrentPlayer(s) &&
            CharStore.GetCompletedQuests(s.Selected).Except(CharStore.GetCompletedQuests(before))
                .Any(q=>(q is 12374 or 20737 or 20738 or >=8737 and <=8743 || SoulTournament.Lesson(q)) &&
                    CharStore.GetAcceptedQuests(before).Contains(q));
        if (townHandIn || op is 19 or 34 or 507 || (op == 44 && before?.Id == s.Selected?.Id && before != null &&
            CharStore.GetEquipSlotStat(before) != CharStore.GetEquipSlotStat(s.Selected)) ||
            (before is { Level: < 100 } && s.Selected?.Level >= 100))
            await UpdateBladeSongTownMissionsAsync(stream,s,before,townHandIn ? (ushort)34 : op);
        if(before==null||s.Selected?.Id!=before.Id||!CurrentPlayer(s)||!BattlePassOpen()||op is 1767 or 1768 or 1772)return;
        if(op is 34 or 507 || townHandIn)
        {
            if(!_store.PostgresUp)await RefreshPassViewAsync(stream,s);
            else
            {
                int completed=townHandIn ? 1 :
                    CharStore.GetCompletedQuests(s.Selected).Except(CharStore.GetCompletedQuests(before)).Count();
                if(completed>0)await BattlePassFactAsync(stream,s,13,completed);
            }
        }
        if(op==23 && before.StateJson!=s.Selected.StateJson)
        {
            if(_store.PostgresUp)await BattlePassFactAsync(stream,s,18,1);
            else await RefreshPassViewAsync(stream,s);
        }
        if(op==64){long spent=CharStore.GetCera(before)-CharStore.GetCera(s.Selected);if(spent>0){var pass=_store.GetBattlePass(s.Account);BattlePassRefresh(pass);BattlePassGainExperience(pass,(int)Math.Min(int.MaxValue,spent*BattlePassCatalog.Value.CeraConsumptionPercent/100));if(SaveBattlePass(s,pass)&&s.Phase=="Town")await SendBattlePassProjectionAsync(stream,s,pass);}}
    }
    // CN100 C33. The client compares type 11 score data at 02CDD86B
    // (exact 985 / min 888 / back attack) and type 19 event 6536 at
    // 02CDDE1A (five simultaneous misses). Never derive these from a kill.
    private async Task HandleCombatTitleAsync(Stream stream,GameSession s,ushort quest,byte[] body)
    {
        Task Reject()=>SendAsync(stream,s,1,33,Packets.Fail(7),"combat-title-invalid33");
        if(!CurrentPlayer(s) || s.Selected is not {} row || row.Level<10 ||
            !s.AcceptedQuests.Contains(quest) || s.Phase!="Dungeon" || s.DungeonId==0 ||
            s.MapId==0 || s.DungeonEnteredAt==default || s.PlayerDead || s.SettlementStarted ||
            s.SettlementPublished || s.SoulTournament is {Practice:true} ||
            body.Length!=6 || body[4]!=0 || body[5]!=0)
        { await Reject(); return; }
        s.KilledByMap.TryGetValue(s.MapId,out var dead);
        int targets=RoomMonstersFor(s).Count(m=>m.Item2 is not (0 or 56718) && m.Item5!=1 &&
            !Packets.IsExtendedFriend(s.MapId,m.Item1) && dead?.Contains(m.Item1)!=true);
        if(targets<(quest==6536 ? 5 : 1)) { await Reject(); return; }
        var run=(row.Id,s.DungeonId,s.DungeonEnteredAt);
        if(s.CombatTitleRun!=run) { s.CombatTitleRun=run; s.CombatTitleReports.Clear(); }
        var key=(quest,s.TrialSequence);
        if(!s.CombatTitleReports.Contains(key))
        {
            if(_store.RecordCombatTitle(row,quest) is not {} saved) { await Reject(); return; }
            ApplyTicketRow(s,saved);
            s.CombatTitleReports.Add(key);
            row=saved;
        }
        var ack=new List<byte>{1};
        Wire.PutU16(ack,quest);
        Wire.PutU32(ack,CharStore.QuestRemaining(row,quest));
        await SendAsync(stream,s,1,33,ack.ToArray(),"combat-title33");
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),"combat-title561");
    }

    private async Task SendDungeonProfileAsync(Stream stream,GameSession s)
    {
		var dungeonPermission = S100LogBytes.DungeonOp5.ToArray();
		System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dungeonPermission.AsSpan(2), s.DungeonId);
		await SendAsync(stream, s, 0, 5, dungeonPermission, "dungeon-op5");
		await SendAsync(stream, s, 0, 105, new byte[1], "dungeon-105");
		await SendAsync(stream, s, 0, 2, DungeonUserInfo637For(s), "dungeon-userinfo637");
		await SendAsync(stream, s, 0, 13, Packets.ItemHead13(), "dungeon-item13-head");
		await SendAsync(stream, s, 0, 1437, S100LogBytes.Town1437.ToArray(), "dungeon-1437");
		await SendJadesAsync(stream, s);
		await SendAsync(stream, s, 0, 2, DungeonUserInfo549For(s), "dungeon-userinfo549");
		uint sid = (((object)s.Selected != null) ? ((uint)Math.Max(0, CharStore.GetGold(s.Selected))) : 0u);
		List<(int Slot, long ItemId, long Count)> dungeonInv = (((object)s.Selected == null) ? new List<(int, long, long)>() : CharStore.GetInventory(s.Selected));
		ushort noti = (ushort)(((object)s.Selected != null) ? CharStore.GetExpansionExtraSlots(s.Selected) : 0);
		await SendAsync(stream, s, 0, 13, Packets.ItemMain13(sid, dungeonInv, noti, CharStore.GetUnsealed(s.Selected), CharStore.GetDurability(s.Selected)), "dungeon-item13-main");
		s.BackpackInitSent = true;
		_log.Write($"DIAG dungeon-item13-main id={s.Selected?.Id} count={2 + dungeonInv.Count} gold={sid} extraSlots={noti} (no equip rows, equipped stays in op2)");
		await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(7u), "dungeon-item13-c7");
		await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(31u), "dungeon-item13-c31");
		await SendAsync(stream, s, 0, 13, MedalInventory(s.Selected), "dungeon-item13-c38");
		await SendAsync(stream, s, 0, 13, TalismanInventory(s.Selected), "dungeon-item13-c46");
        foreach(var wt in CharStore.GetWornTalismans(s.Selected))await SendAsync(stream,s,0,14,TalismanWorn14(wt),"dungeon-talisman-worn14");
        await RefreshJewelForge03Async(stream,s,entered:true);
		await SendCompassesAsync(stream, s);
		await SendAsync(stream, s, 0, 205, ExpertJobs.Details(s.Selected), "dungeon-205");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_0.ToArray(), "dungeon-537-0");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_1.ToArray(), "dungeon-537-1");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_2.ToArray(), "dungeon-537-2");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_3.ToArray(), "dungeon-537-3");
        if(Ekern.OnRoute(s)) await PublishEkernCountsAsync(stream,s);
        if(s.Altar!=null) await PublishAltarEntriesAsync(stream,s);
		await SendAsync(stream, s, 0, 1947, s.Selected==null?S100LogBytes.Town1947.ToArray():ExileCounts1947(s.Selected,DateTimeOffset.UtcNow), "dungeon-1947");
		await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14A(), "dungeon-item14a");
		await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14B(), "dungeon-item14b");
		await SendAsync(stream, s, 0, 1617, S100LogBytes.Town1617.ToArray(), "dungeon-1617");
		byte[] array = S100LogBytes.Town86.ToArray();
		array[1] = (byte)s.Selected.Id;
		await SendAsync(stream, s, 0, 86, array, "dungeon-86");
		await SendAsync(stream, s, 0, 251, S100LogBytes.Town251.ToArray(), "dungeon-251");
		await PublishSkinsAsync(stream,s);
    }

    private async Task DispatchCoreAsync(Stream stream, GameSession s, string remote, ushort op, byte[] body,RubyFloor03.Run rubyFrom72=null,SoulTournament lesson=null)
	{
        using var commandScope=new NativeCommandScope(_nativeCommandSession,s);
        // The old socket may still drain a queued request after replacement.
        // Every selected-character command shares the same live owner boundary;
        // keep only login, roster/selection teardown and transport heartbeats
        // available before the new native selection is registered.
        if(s.Selected!=null && !CurrentPlayer(s) && op is not (1 or 4 or 7 or 8 or 469 or 1715))
        {
            await SendAsync(stream,s,1,op,Packets.Fail(20),"retired-native-character-command");
            return;
        }
        if(await TryPlayerTradeAsync(stream,s,op,body))return;
        if(await TryNativeAuctionAsync(stream,s,op,body))return;
        await MaybeAutomaticCardAsync(stream,s,DateTimeOffset.UtcNow);
        if(await HandleOculusMovieAsync(stream,s,remote,op,body))return;
        if(await RouteSpecialPartyAsync(stream,s,remote,op,body))return;
        if(await RouteOrdinaryPartyAsync(stream,s,remote,op,body))return;
        if (await TryGuildAsync(stream,s,op,body)) return;
        if (op is 4 or 36 or 37) _terraniumWindows.Remove(s);
        if (op is 21 or 707 or 885 && await TryTerraniumAsync(stream,s,op,body)) return;
        if (op==17 && await TryEarringTradeAsync(stream,s,body)) return;
        if (op==17 && await TryGrowthRegistrationAsync(stream,s,body)) return;
        if (op==17 && await TryStormChatAsync(stream,s,body)) return;
        if (op==17 && await TrySoloLessonAsync(stream,s,remote,body)) return;
        if(op is 17 or 416 && body.Length!=0 && body[0] is 11 or 12 or 61 or 62 or 77)
        {
            await SendHornSpeechAsync(stream,s,op,body);
            return;
        }
		if(op>=650&&op<=662){await HandleAntonOpAsync(stream,s,op,body);return;}
		switch (op)
		{
        case 1015 or 1016 or 1017 or 1018:
            await HandleCollectBoxAsync(stream,s,op,body);
            break;
        case 17 when RequestStoryResume(body):
            await RequestStoryStepAsync(stream,s);
            break;
        case 21: await RouteFestivalShopAsync(stream,s,body);break;
        case 25: await HandleAssemblyAsync(stream,s,body);break;
        case 806: await HandleNpcFavorAsync(stream,s,body);break;
        case 17 when ChestTownFavorInput(s,body):
            await ChestTownFavorAsync(stream,s,remote,body);
            break;
        case 17 when PriestRequest(s,body):
            await SpeakToPriestAsync(stream,s,remote,body);
            break;
        case 272: await HandlePetBeadAsync(stream,s,body);break;
        case 1956: await HandleDanjinJarAsync(stream,s,body);break;
        case 1724: await SelectRosterImageAsync(stream,s,body);break;
        case 1786: await HandleBeastAsync(stream,s,body);break;
        case 1782: case 1783: case 1784: case 1822: case 1823: case 1891: await HandleMiangPacketAsync(stream,s,remote,op,body);break;
        case 780: await MakeCatalogEpicAsync(stream,s,body);break;
        case 1409: case 1411: case 1412: await EpicMachineAsync(stream,s,op,body);break;
        case 1421: await SetSwitchAsync(stream,s,body);break;
        case 874: await HandleOzmaChangeAsync(stream,s,body);break;
        case 1902: await HandleOzmaPatternsAsync(stream,s,body);break;
        case 1903: await HandleOzmaCompoundAsync(stream,s,body);break;
        case 1901: await HandleBidAsync(stream,s,body);break;
        case 17 when LocalBid(s,body,out int offerRaid):
            await HandleBidAsync(stream,s,body,offerRaid);break;
        case 17 when TrialTurnInInput(s,body):
            await ManualTrialHandInAsync(stream,s);
            break;
        case 17:
            await HandleNativeChatAsync(stream,s,body);
            break;
        case 290: case 291:
            await ChangeRoleFriendAsync(stream,s,op,body);
            break;
        case 1405: await ClaimAssaultGiftAsync(stream,s,true,body.Length==0);break;
        case 202: await DisjointAvatarAsync(stream,s,body);break;
        case 251: await TownEffect251Async(stream,s,body);break;
        case 256: await CompoundEmblemsAsync(stream,s,body);break;
        case 823: await HandleMedalGemAsync(stream,s,op,body);break;
        case 907: case 908: await HandleEquipmentEmblemAsync(stream,s,op,body);break;
        case 1788: await HandleBrightEmblemAsync(stream,s,body);break;
        case 81: case 1538: case 1733: case 1826: await HandleAdjustmentAsync(stream,s,op,body);break;
        case 1632: await ReceivePrivilegeAsync(stream,s,body); break;
        case 1633: await TravelPrivilegeAsync(stream,s,body); break;
        case 1769: await RentPrivilegeAsync(stream,s,body); break;
        case 680:
        case 1107:
        case 1285:
        case 1286:
        case 1287:
        case 1288:
        case 1953:
        case 1954:
        case 1955:
        {
            // Keep the native daily gift and both growth HUDs independent
            // from other events sharing an opcode.
            if (op==680 && body.Length>=4 && BitConverter.ToUInt32(body,0) is 312 or 389)
            {
                await HandleJourneyAsync(stream,s,680,body);
                break;
            }
            if (op==680 && body.Length>=4 && BitConverter.ToUInt32(body,0)==615)
            {
                await HandleJarShopAsync(stream,s,body);
                break;
            }
            if (op==680 && body.Length>=4 && BitConverter.ToUInt32(body,0) is 320 or 368 or 851 or 2107)
            {
                if (!await HandleAssaultGiftRequestAsync(stream,s,body))
                    await HandleBladeSongRewardAsync(stream,s,body);
                break;
            }
            Task<bool> event03=Task.FromResult(false);
            if (CurrentPlayer(s)) HandleEvent03(stream,s,op,body,ref event03);
            if (await event03) break;
            // 680 的旧窗口也会等待回调。未命中活动时只拒绝该操作，不改进度。
            if (op==680)
            {
                uint key=body.Length>=4 ? BitConverter.ToUInt32(body,0) : 0;
                await SendAsync(stream,s,1,680,[..Packets.Fail(19),..BitConverter.GetBytes(key)],"event-unhandled680");
            }
            break;
        }
        case 613:
        case 614:
        {
            Task<bool> claim03=Task.FromResult(false);
            if (CurrentPlayer(s)) ClaimActivity03(stream,s,op,body,ref claim03);
            if (!await claim03)
                await SendAsync(stream,s,1,op,Packets.Fail(1),"event-claim-rejected"+op);
            break;
        }
        case 520 when s.Land!=null:await LandSummonAsync(stream,s,body);break;
        case 1892:case 1893:await EndGraveAsync(stream,s,body,op==1893);break;
        case 1894:await FinishDestinyAsync(stream,s,body);break;
        case 1895:await WearDestinyAsync(stream,s,body);break;
        case 1896:DestinyChoice(s,body);break;
        case 1920:await PrepareDestinyAsync(stream,s,body);break;
        case 1921:await ReportDestinyAsync(stream,s,body);break;
        case 1593: case 1594:await HandleAccelerationEntryAsync(stream,s,op,body);break;
        case 681:await RouteFestivalRequestAsync(stream,s,body);break;
        case 1919:await ClaimWeeklyButtonAsync(stream,s,body);break;
        case 1938:await HandleNeoAsync(stream,s,1938,body);break;
        case 1939:await HandleNeoAsync(stream,s,1939,body);break;
        case 1940:await HandleNeoAsync(stream,s,1940,body);break;
        case 1941:await HandleNeoAsync(stream,s,1941,body);break;
        case 1942:await HandleNeoAsync(stream,s,1942,body);break;
        case 1767:await HandleBattlePassMissionAsync(stream,s,body);break;
        case 1768:await HandleBattlePassRewardAsync(stream,s,body);break;
        case 1772:await HandleBattlePassCommunityAsync(stream,s,body);break;
        case 1721:await HandleEquipmentCarvingAsync(stream,s,body);break;
        case 1722:await HandleEquipmentInheritanceAsync(stream,s,body);break;
        case 1561: await HandleQuestExchangeAsync(stream,s,body);break;
        case 1738: case 1739: case 1740: await HandleAmalgamationAsync(stream,s,op,body);break;
        case 204:
            await HandlePurifyAsync(stream,s,body);break;
        case 205:
            await HandleAmplifyBookAsync(stream,s,body);break;
        case 80:
            await HandleEquipmentUpgradeAsync(stream,s,body);break;
        case 430:
            await HandleForgeWeaponAsync(stream,s,body);break;
        case 208:
            await HandleSewingUseAsync(stream,s,body);break;
        case 1644: case 1736:
            await StartSpecialDungeonAsync(stream,s,remote,op,body);break;
        case 1816:
            await StartExileAsync(stream,s,remote,body);break;
        case 1851:
            await StartBlackCrowAsync(stream,s,remote,body);break;
        case 1852:
        case 1853:
            await CrowActionAsync(stream,s,op,body);break;
        case 1734:
            await HandleRemodelAsync(stream,s,body);break;
        case 1908:
            await ConvertMythAsync(stream,s,body);break;
        case 1937:
            await ChooseDanjinEpicAsync(stream,s,body);break;
        case 1854:
            await HandleRandomChangeAbilityAsync(stream,s,body);break;
        case 1855:
            await HandleSetChangeAbilityAsync(stream,s,body);break;
        case 1856:
            await HandleLightUpgradeAsync(stream,s,body);break;
        case 1857:
            await HandleProductConversionAsync(stream,s,body);break;
        case 1859:
            await ClaimExpeditionLevelAsync(stream,s,body);break;
        case 1860:
            await ClaimExpeditionDailyAsync(stream,s,body);break;
        case 1861:
            await ExpeditionWorkshopAsync(stream,s,body);break;
        case 1862:
            await ClaimExpeditionBookAsync(stream,s,body);break;
        case 1923:
            await HandleSelectChangeAbilityAsync(stream,s,body);break;
        case 1924:
            await HandleTransferChangeAbilityAsync(stream,s,body);break;
		case 0:
			await SendAsync(stream, s, 1, 0, Packets.Ack(), "ack-check");
			break;
		case 65534:
			if (body.Length == 20)
			{
				byte[] array7 = new byte[32]
				{
					83, 80, 79, 49, 1, 0, 2, 0, 3, 0,
					0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
					0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
					0, 0
				};
				uint sid = (uint)(s.Selected?.Id ?? 0);
				array7[12] = (byte)(sid & 0xFF);
				array7[13] = (byte)((sid >> 8) & 0xFF);
				array7[14] = (byte)((sid >> 16) & 0xFF);
				array7[15] = (byte)((sid >> 24) & 0xFF);
				Array.Copy(new byte[16]
				{
					9, 116, 202, 192, 113, 66, 196, 75, 183, 181,
					18, 208, 133, 132, 169, 97
				}, 0, array7, 16, 16);
				await SendAsync(stream, s, 1, 65534, array7, "spo1-32");
				_log.Write($"DIAG spo1-32 id={sid}");
			}
			else if (body.Length == 28)
			{
				_log.Write("DIAG spo1-28 echo (no reply)");
			}
			else if (body.Length == 30)
			{
				await SendAsync(body: new byte[12]
				{
					83,
					80,
					79,
					49,
					1,
					0,
					8,
					0,
					body[24],
					body[25],
					body[26],
					body[27]
				}, stream: stream, s: s, cls: 1, op: 65534, what: "spo1-12");
				_log.Write($"DIAG spo1-12 counter={body[24] | (body[25] << 8) | (body[26] << 16) | (body[27] << 24)}");
			}
			else
			{
				_log.Write($"op65534 unexpected body={body.Length} (no reply)");
			}
			break;
		case 27:
            await HandleGuideTalismanBoxAsync(stream,s,body);break;
		case 1650:
            await HandleCompoundRuneAsync(stream,s,body);break;
		case 1651:
        case 1652:
            await HandleEquipRuneAsync(stream,s,op,body);break;
        case 1766:
        case 1818:
        case 1819:
        case 1820:
            await HandleRuneWorkshopAsync(stream,s,op,body);break;
		case 1817:
            await HandleAutomaticCompoundRuneAsync(stream,s,body);break;
		case 44:
            await HandleUseStackableAsync(stream,s,body);break;
        case 211:
            await SelectExpeditionDisguiseAsync(stream,s,body);break;
        case 212:
            if(body.Length==0) await ClearExpeditionDisguiseAsync(stream,s);break;
        case 1551:
            await DisplayEmoteAsync(stream,s,body);break;
        case 1443:
            await PrayDustAsync(stream,s,body);break;
        case 1565:
            await SelectSkinAsync(stream,s,body);break;
        case 1584:
            await TakeDazzlementAsync(stream,s,body);break;
		case 1542:
		case 1629:
            await HandlePcRoomRewardAsync(stream, s, op);
            break;
		case 2:
		{
            // Some channels reconnect via C2 then C4 without C585.
            var udpEndpoint = body.Length is 19 or 31 ? PartyUdp.ParseReport(body) : null;
            if (udpEndpoint != null && BindChannel(s, remote,
                body.Length == 31 ? Encoding.ASCII.GetString(body, 19, 12) : null))
                await FinishLoginListAsync(stream, s);
			if (body.Length == 31 || (udpEndpoint != null && s.Authed && s.Mac == string.Empty))
			{
				if (udpEndpoint != null)
				{
					s.UdpEndpoint = udpEndpoint;
					_log.Write($"DIAG udp-report account={s.Account} char={s.Selected?.Id} net={udpEndpoint.NetworkType} addr0={udpEndpoint.Address0} addr1={udpEndpoint.Address1} port={udpEndpoint.PortWord} mtu={udpEndpoint.NativeSize}");
					await RefreshPartyEndpointsAsync(s);
				}
				else
				{
					_log.Write($"DIAG udp-report-bad body={body.Length} (no endpoint stored)");
				}
				await EnsureBackpackInitAsync(stream, s);
				await SendAsync(stream, s, 1, 2, new byte[1] { 1 }, $"ack-op2-{body.Length}");
			}
			else
			{
				_log.Write($"op2 unexpected body={body.Length} (no reply)");
			}
			break;
		}
		case 20:
            await HandleSortInventoryAsync(stream,s,body);break;
        case 19:
			if (body.Length != 28)
			{
				_log.Write($"op19 unexpected body={body.Length} (no reply)");
			}
			else
			{
				await HandleMoveItemspaceAsync(stream, s, body);
			}
			break;
		case 23:
			// DIAG fix5-repair: C2S REPAIR_EQUIPMENT (S100). Body 7/8B.
			// (S2C op23 town-transition is the other direction; no clash.)
			await HandleRepairAsync(stream, s, body);
			break;
		case 857:
            await HandlePetSkinUnlockAsync(stream,s,body,false);break;
        case 305:
            await CreateAccountCargoAsync(stream,s,body);break;
        case 306:
            await UpgradeAccountCargoAsync(stream,s,body);break;
        case 549:
            await UseAttendanceStoneAsync(stream,s,body);break;
        case 462:
            await AuraTravelAsync(stream,s,body);
            break;
        case 682:
			_log.Write("DIAG op682 give-up-signal (no reply, S100 behaviour)");
			break;
        case 469:
            await SendAsync(stream,s,0,402,new byte[1],"inform-notice402");
            break;
        case 495:
            await HandleSecondNoticeAsync(stream,s,body);
            break;
		case 475:
		{
			await SendAsync(stream, s, 1, 475, new byte[1] { 1 }, "ack-op475");
			int lvl475 = s.Selected?.Level ?? 1;
			int previous475 = lvl475;
			ulong totExp475 = 0uL;
			if ((object)s.Selected != null && s.Account != null)
			{
				int level2 = s.Selected.Level;
				ulong expDelta475 = 0uL;
				if (TutorialCatalog.IsTutorial(s.DungeonId) && level2 < 2)
				{
					ulong targetExp475 = CharStore.TotalExpForLevel(2);
					ulong curExp475 = CharStore.GetExp(s.Selected);
					if (targetExp475 > curExp475) expDelta475 = targetExp475 - curExp475;
				}
				(lvl475, totExp475) = _store.AddExp(s.Account, s.Selected.Id, expDelta475);
				var refreshed475 = _store.ListCharacters(s.Account).FirstOrDefault((CharRow c) => c.Id == s.Selected.Id);
				if (refreshed475 != null) ApplyTicketRow(s, refreshed475);
				if (lvl475 != level2)
				{
					_log.Write($"DIAG exp-levelup id={s.Selected.Id} level={level2}->{lvl475} totalExp={totExp475}");
				}
			}
			await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)lvl475, totExp475, (ushort)AvailableSp(s, lvl475)), "op475-exp37");
			if (lvl475 > previous475) await SendLevelUpSkillsAsync(stream, s);
			if (s.Selected != null)
				await SendAsync(stream, s, 0, 21, Packets.QuestList(lvl475, QuestCatalog.Available(s.Selected, Activities)), "op475-levelup21");
			_log.Write($"DIAG op475 level={lvl475} totalExp={totExp475} sp={AvailableSp(s, lvl475)}");
			break;
		}
		case 191:
			if (body.Length >= 2 && CurrentPlayer(s) && s.Phase is "Town" or "DungeonSelect" or "Dungeon")
			{
				ushort noti = (ushort)s.Selected.Id;
				byte[] body2 = new byte[4]
				{
					(byte)(noti & 0xFF),
					(byte)((noti >> 8) & 0xFF),
					body[0],
					body[1]
				};
				await SendAsync(stream, s, 0, 170, body2, "ack-op191-170");
				if (body[0] == 1)
				{
					if (s.ForestRun is { } currentForest)
					{
						await PublishForestUserStateAsync(stream,s,currentForest);
					}
					// Same native 399446A AV guard as finish-op3 (case 37): non-7115 tutorials
					// crash if USER_STATE=1 (op3) is replayed after tutorial bootstrap.
					else if (s.DungeonId == 7115 || !TutorialCatalog.IsTutorial(s.DungeonId))
					{
						await SendAsync(stream, s, 0, 3, new byte[4]
						{
							1,
							(byte)(noti & 0xFF),
							(byte)((noti >> 8) & 0xFF),
							1
						}, "ack-op191-op3");
					}
					else
					{
						await CompleteNativeTutorialRoomAsync(stream, s);
					}
				}
				_log.Write($"DIAG op191 body={body[0]:X2}{body[1]:X2} id={s.Selected.Id}");
			}
			else
			{
				_log.Write($"op191 unexpected body={body.Length} (no reply)");
			}
			break;
		case 1:
		{
			LoginRequest loginRequest;
			try
			{
				loginRequest = LoginRequest.Parse(body);
			}
			catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException) ? true : false)
			{
				_log.Write($"auth login-parse-fail {ex2.Message} body={body.Length}");
				await SendAsync(stream, s, 1, 1, Packets.Fail(1), "fail-login-parse");
				break;
			}
            if ((!s.Authed && !BindSolo(s, requested: loginRequest.MidText)) ||
                !string.Equals(s.Account, loginRequest.MidText, StringComparison.Ordinal) ||
                (s.Selected != null && s.Selected.AccountId != loginRequest.MidText))
            {
                await SendAsync(stream, s, 1, 1, Packets.Fail(1), "fail-login-unconfirmed");
                await LoginRetryAsync(stream, s);
                throw new InvalidDataException("Game login account was not confirmed");
            }
			await SendAsync(stream, s, 1, 1, Packets.LoginBody(s.Peer, _cfg.PublicAddress, _cfg.RelayPort, LoginChannelType(s)), "login54-mid");
            await FinishLoginListAsync(stream, s);
			break;
		}
        case 1422:
        case 1449:
            await HandlePastQuestsAsync(stream, s, op, body);
            break;
        case 11:
            await HandlePartyReplyAsync(stream, s, body);
            break;
        case 10:
            await HandlePlayerMenuAsync(stream, s, body);
            break;
        case 8:
            await LoginListAsync(stream, s);
            break;
        case 637:
            // 02FEC1B1 / 02FEE8F7 在选角时查询大区迁入的隐藏角色。02FEAB75
            // 先取一字节条数，0 条直接结束。单机没有跨区迁入队列，正常名单仍由 C8/N2 提供。
            if (s.Authed && !string.IsNullOrEmpty(s.Account) && s.Phase=="CharacterList" &&
                s.Selected==null && body.Length==0)
                await SendAsync(stream,s,1,637,new byte[]{1,0},"transfer-roster-empty637");
            else
                await SendAsync(stream,s,1,637,Packets.Fail(1),"transfer-roster-rejected637");
            break;
		case 3:
		{
			// EXIT: body[0] is the reason (S100: body fixed length 1).
			// reason==1 means channel switch: retire the session and issue a
			// one-time handoff ticket (the original login was already consumed).
			// reason==0 (or empty body) means a normal exit: no ticket.
			int reason = body.Length >= 1 ? body[0] : 0;
			if (reason == 1 && s.Account != null && s.Mac != null && _handoff != null)
			{
				foreach(int removed in UnregisterOnline(s))await RefreshFriendPresenceAsync(removed);
				await SyncTownPresenceAsync(s, 0, Array.Empty<byte>(), disconnected: true);
				s.Phase = "CharacterList";
				s.Selected = null;
				_handoff.Grant(s.Account, s.Mac, remote, s.LoginClient);
				_log.Write("DIAG channel-handoff ttl=30s one-use");
			}
			await SendAsync(stream, s, 1, 3, new byte[5] { 1, 0, 0, 0, 0 }, "ack-exit");
			_log.Write("exit account=" + s.Account + " reason=0" + reason);
			throw new IOException("client exit (op3)");
		}
		case 5:
		{
			if (!s.Authed || s.Account == null)
			{
                await SendAsync(stream, s, 1, 5, Packets.Fail(1), "fail-unconfirmed5");
                await LoginRetryAsync(stream, s);
				break;
			}
			if (body.Length < 9)
			{
				await SendAsync(stream, s, 1, 5, Packets.Fail(20), "fail-create-short");
				break;
			}
			int job = body[0];
            if(job > 15) { await SendAsync(stream,s,1,5,Packets.Fail(20),"fail-create-job"); break; }
            var occupied = _store.ListCharacters(s.Account).Select(c=>c.Slot).ToHashSet();
            int slot511 = Enumerable.Range(0, _cfg.RosterSlots).FirstOrDefault(i=>!occupied.Contains(i), -1);
            if(slot511 < 0) { await SendAsync(stream,s,1,5,Packets.Fail(20),"fail-create-full"); break; }
			int off10 = 1;
			int num43 = (int)Wire.ReadU32(body, ref off10);
			if (num43 < 0 || num43 > body.Length - off10 - 4)
			{
				await SendAsync(stream, s, 1, 5, Packets.Fail(20), "fail-create-namelen");
				break;
			}
			if (!TryDecodeClientName(body, off10, num43, CharacterNameBytes, out var name2))
			{
				await SendAsync(stream, s, 1, 5, Packets.Fail(20), "fail-create-name");
				break;
			}
			off10 += num43;
			// The first byte is job. The U32 after name belongs to the creation options, not job.
			byte grow;
            try { grow=CharStore.ReadCreationBranch(body.AsSpan(off10)); }
            catch(InvalidDataException){
                _log.Write($"DIAG character-create-options job={job} options={Convert.ToHexString(body.AsSpan(off10))}");
                await SendAsync(stream,s,1,5,Packets.Fail(20),"create-options-unsupported");break;
            }
            // The two single-career jobs use [growtype 1] (saved branch 0).
            grow = CharStore.NormalizeCareer(job,grow);
            if (!SkillBranches.HasBranch(job, grow))
            {
                await SendAsync(stream,s,1,5,Packets.Fail(20),"create-branch-unavailable");break;
            }
            _log.Write($"DIAG character-create-decoded job={job} grow={grow} slot={slot511} nameBytes={num43}");
            CharRow charRow2 = _store.CreateCharacter(s.Account, name2, job, slot511,grow);
			if ((object)charRow2 == null)
			{
				await SendAsync(stream, s, 1, 5, Packets.Fail(20), "fail-create");
				break;
			}
            // 成长加速作战只在收到明确指定请求后绑定，普通创建不占用资格。
            List<byte> list11 = new List<byte> { 1 };
			// 本版 C5 回执的 u16 是新角色在下一帧名单中的位置。活动创角会原样带入 C681。
            var createdRoster = _store.ListCharacters(s.Account);
            int createdIndex = createdRoster.FindIndex(c => c.Id == charRow2.Id);
            if (createdIndex < 0 || createdIndex >= ushort.MaxValue)
            {
                await SendAsync(stream,s,1,5,Packets.Fail(1),"create-roster-missing");
                await SendRosterAsync(stream,s,createdRoster);
                break;
            }
            Wire.PutU16(list11, (ushort)createdIndex);
			byte[] bytes = Encoding.GetEncoding(54936).GetBytes(charRow2.Name);
			Wire.PutU32(list11, (uint)bytes.Length);
			list11.AddRange(bytes);
			await SendAsync(stream, s, 1, 5, list11.ToArray(), "ack-create");
			await SendRosterAsync(stream, s, createdRoster);
			break;
		}
		case 6:
			if (s.Authed)
			{
                if(body.Length<6) {
                    await SendAsync(stream,s,1,6,Packets.Fail(20),"delete-truncated6");break;
                }
				int off2 = 0;
				Wire.ReadU16(body, ref off2);
				int num24 = (int)((body.Length >= off2 + 4) ? Wire.ReadU32(body, ref off2) : 0);
				string name = ((num24 > 0 && off2 + num24 <= body.Length) ? Encoding.GetEncoding(54936).GetString(body, off2, num24) : "");
				// DIAG blade-song-delete: 活动期间活动角色禁删（CharStore 另有兜底）。
				CharRow deleteTarget = string.IsNullOrEmpty(name) ? null : _store.ListCharacters(s.Account).FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));
				bool bladeDeleteBlocked = deleteTarget != null && (BladeSongRestrictions.IsRestricted(deleteTarget, BladeSongEventEnded())
                    || (BladeSongOpen() && _store.GetBladeSong(s.Account, deleteTarget.Id).CharId == deleteTarget.Id));
				if (bladeDeleteBlocked) _log.Write($"DIAG blade-song-delete-blocked op6 char={deleteTarget.Id} name={name} level={deleteTarget.Level}");
				int? deletedId = (string.IsNullOrEmpty(name) || bladeDeleteBlocked ? ((int?)null) : _store.DeleteCharacterByName(s.Account, name));
				if (!deletedId.HasValue)
				{
					await SendAsync(stream, s, 1, 6, Packets.Fail(20), "fail-delete");
				}
				else
				{
					List<byte> list3 = new List<byte> { 1 };
					Wire.PutU16(list3, (ushort)deletedId.Value);
					await SendAsync(stream, s, 1, 6, list3.ToArray(), "ack-delete");
					_log.Write($"DIAG delete-char name={name} id={deletedId.Value} account={s.Account}");
				}
				await SendRosterAsync(stream, s);
			}
			break;
		case 4:
		{
			if (!s.Authed || s.Account == null)
			{
                await SendAsync(stream, s, 1, 4, Packets.Fail(1), "fail-unconfirmed4");
                await LoginRetryAsync(stream, s);
				break;
			}
			if(body.Length<2) {
                await SendAsync(stream,s,1,4,Packets.Fail(20),"select-truncated4");break;
            }
			int off8 = 0;
			ushort num32 = Wire.ReadU16(body, ref off8);
			if (num32 >= s.Roster.Count || s.Roster[num32].AccountId != s.Account)
			{
				await SendAsync(stream, s, 1, 4, Packets.Fail(20), "fail-select");
				break;
			}
            if(!await PrepareSelectionSharedStateAsync(stream,s))break;
			s.KnownTownActors.Clear();
            s.EntryQuestSyncPending = false;
            s.AuctionSearchRequest = null;
            s.Beast=null;
#if CN100_SHORTCUTS
            if (_rosterReturn is { } notice && notice.Source.TryGetTarget(out var source) && source == s)
                _rosterReturn=null;
#endif
			s.Selected = s.Roster[num32];
            s.RecentSkins.Clear();
            s.LastExpeditionSpeech=null;
            s.Expedition=null;
            s.ExpeditionView=null;
            s.TicketProjectionCharacter = 0;
            // DIAG blade-song-channel: 选角先做满100/活动结束转换；仍限制中的活动角色
            // 不能进特殊频道（etc [system constraints] [move special channel]）。
            // 普通频道放行，专属城镇落点由核心线处理。
            {
                var (convertedRow, convertedChanged, _) = _store.BladeSongConvertIfNeeded(s.Selected, BladeSongEventEnded());
                if (convertedChanged && convertedRow != null) { s.Selected = convertedRow; s.Roster[num32] = convertedRow; }
                if (ExpeditionChannel(s) && !AeternaStory.Open(s.Selected,0))
                {
                    s.Selected=null;
                    await SendAsync(stream,s,1,4,Packets.Fail(20),"ilrustrea-quest-required4");
                    break;
                }
                if (NeoChannel(s) && !_store.CanSelectNeo(s.Selected))
                {
                    s.Selected=null;
                    await SendAsync(stream,s,1,4,Packets.Fail(20),"neo-quest-required4");
                    break;
                }
                if(RevelationChannel(s) && !CharStore.RevelationUnlocked(s.Selected))
                {
                    s.Selected=null;
                    await SendAsync(stream,s,1,4,Packets.Fail(20),"revelation-quest-required4");
                    break;
                }
                bool specialChannel = ExpeditionChannel(s) || NeoChannel(s) || RevelationChannel(s) || SpecialPartyKind(s) != 0 || IsAntonChannel(s)
                    || IsSpecialChannel(s,109) || IsSpecialChannel(s,110) || IsSpecialChannel(s,113)
                    || IsSpecialChannel(s,114) || IsSpecialChannel(s,115);
                if (specialChannel && BladeSongRestricted(s))
                {
                    _log.Write($"DIAG blade-song-channel-rejected char={s.Selected.Id} level={s.Selected.Level} port={s.GamePort}");
                    s.Selected = null;
                    await SendAsync(stream, s, 1, 4, Packets.Fail(20), "blade-song-special-channel-rejected");
                    break;
                }
            }
			foreach(int removed in UnregisterOnline(s))await RefreshFriendPresenceAsync(removed);
			RegisterOnline(s);
			if ((object)s.Selected != null && s.Account != null)
			{
				var (charRow, flag2) = _store.EnsureStarterEquipment(s.Account, s.Selected.Id);
				if ((object)charRow != null)
				{
					s.Selected = charRow;
				}
				if (flag2)
				{
					_log.Write($"DIAG equip-grant id={s.Selected.Id} job={s.Selected.Job} weapon={CharStore.StarterWeaponForJob(s.Selected.Job)} slots=11-16");
				}
				int expectedLv = CharStore.LevelForTotalExp(CharStore.GetExp(s.Selected));
				if (expectedLv > s.Selected.Level)
				{
					_store.AddExp(s.Account, s.Selected.Id, 0uL);
					var leveledRow = _store.ListCharacters(s.Account).FirstOrDefault(c => c.Id == s.Selected.Id);
					if (leveledRow != null) { s.Selected = leveledRow; s.Roster[num32] = leveledRow; }
					_log.Write($"DIAG login-level-reconcile id={s.Selected.Id} level={s.Selected.Level} exp={CharStore.GetExp(s.Selected)}");
				}
			}
            ApplyTicketRow(s,_store.ReconcileGrowthAtSelection(s.Selected));
            ApplyTicketRow(s,_store.RepairMissingGuideReward(s.Selected));
			s.AcceptedQuests = CharStore.GetAcceptedQuests(s.Selected);
            if (EpicQuests.AddNextSteps(s.AcceptedQuests,CharStore.GetCompletedQuests(s.Selected)))
                PersistAcceptedQuests(s);
            var retained=QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests,retainUnequippedPet:true).ToList();
            if(!retained.SequenceEqual(s.AcceptedQuests)) {
                var cleaned=_store.CommitQuestList(s.Selected,retained);
                if(cleaned==null)throw new IOException("Quest reconciliation failed");
                s.Selected=cleaned;s.AcceptedQuests=retained;s.Roster[num32]=cleaned;
                _log.Write($"DIAG login-quest-reconcile char={cleaned.Id} active={string.Join(",",retained)}");
            }
            ApplyTicketRow(s,_store.ResumeStoryHuntEvents(s.Selected));
            s.Perks = SoloPerks.Read(_store.StateDir);
            ApplyTicketRow(s, _store.ApplyRoomAndDiamond(s.Selected, s.Perks, DateTimeOffset.UtcNow));
            _log.Write($"DIAG select-quests id={s.Selected.Id} accepted=[{string.Join(",", s.AcceptedQuests)}]");
			byte[] array5 = S100LogBytes.SelectAck246.ToArray();
			ushort noti = (ushort)(s.Selected?.Id ?? 0);
			array5[9] = (byte)(noti & 0xFF);
			array5[10] = (byte)(noti >> 8);
			if ((object)s.Selected != null)
			{
				int fatigue = CharStore.GetFatigue(s.Selected);
				int fatigueLimit = CharStore.GetFatigueLimit(s.Selected);
				int num33 = fatigueLimit - fatigue;
				array5[11] = (byte)(num33 & 0xFF);
				array5[12] = (byte)(num33 >> 8);
				array5[13] = (byte)(fatigueLimit & 0xFF);
				array5[14] = (byte)(fatigueLimit >> 8);
			}
			long num34 = (((object)s.Selected == null) ? 0 : CharStore.GetCreated(s.Selected));
			if (num34 > 0)
			{
				uint num35 = (uint)num34;
				array5[5] = (byte)(num35 & 0xFF);
				array5[6] = (byte)((num35 >> 8) & 0xFF);
				array5[7] = (byte)((num35 >> 16) & 0xFF);
				array5[8] = (byte)((num35 >> 24) & 0xFF);
			}
            array5 = BuildNativeEntryState(array5, s.Selected);
            // Select ACK and the two town notifications must agree on the same starting town.
            if(s.Selected!=null)SetChannelEntryTown(s);
            s.InLoginRoom = s.Town==38 && s.Area==1 && LoginChannelType(s)==22;
            if(IsOculusChannel(s))BitConverter.GetBytes(81u).CopyTo(array5,215);
            else if(NeoChannel(s))BitConverter.GetBytes(NeoDimensionCN.Town).CopyTo(array5,215);
            else if(ExpeditionChannel(s))BitConverter.GetBytes(AeternaStory.Town).CopyTo(array5,215);
            else if(IsSpecialChannel(s,111))BitConverter.GetBytes(67u).CopyTo(array5,215);
            else if(DarkShip(s))BitConverter.GetBytes(79u).CopyTo(array5,215);
            else if(IsSpecialChannel(s,105))BitConverter.GetBytes(93u).CopyTo(array5,215);
            else if(IsSpecialChannel(s,107))BitConverter.GetBytes(85u).CopyTo(array5,215);
            else if(IsSpecialChannel(s,110))BitConverter.GetBytes(40u).CopyTo(array5,215);
            else if(IsSpecialChannel(s,115))BitConverter.GetBytes(57u).CopyTo(array5,215);
            else if(IsSpecialChannel(s,114))BitConverter.GetBytes(59u).CopyTo(array5,215);
            else if(IsSpecialChannel(s,113))BitConverter.GetBytes(83u).CopyTo(array5,215);
            else if(IsSpecialChannel(s,109))BitConverter.GetBytes(98u).CopyTo(array5,215);
            else if(s.Selected!=null && LoginChannelType(s)==22)BitConverter.GetBytes(s.Town).CopyTo(array5,215);

			_log.Write($"DIAG select-ack246 id={noti} created={num34} char={s.Selected?.Id} name={s.Selected?.Name}");
            array5 = SelectPerks(array5,s.Perks);
			await SendAsync(stream, s, 1, 4, array5, "ack-select246");
			await SelectBurstAsync(stream, s);
            if (s.Selected != null)
            {
                s.ChannelEntryAreaPending = s.ChannelReconnect;
                s.ChannelReconnect = false;
                s.Phase = "Town";
                s.BackpackInitSent = false;
                s.TownAvatarRefreshPending = false;
                await TownBurstAsync(stream, s, entering:true);
                await SendAsync(stream, s, 0, 1, ChannelOp1For(s), "channel-reconnect-ready");
                if(ExpeditionChannel(s)) await PublishExpeditionAsync(stream,s);
                // Reapply the saved quest snapshot after the client processes entry initialization.
                s.EntryQuestSyncPending = true;
                break;
            }

			break;
		}
		case 7:
            bool returnFromRaid = CurrentPlayer(s) && s.IsLoopback && IsAnyRaidChannel(s);
            byte priorRaidType = returnFromRaid ? LoginChannelType(s) : (byte)0;
            LeaveExpedition(s);
            s.AuctionSearchRequest = null;
            s.EntryQuestSyncPending = false;
            s.KnownTownActors.Clear();
            s.ChannelEntryAreaPending = false;
            RememberPublicTown(s);
            await RecordFestivalTimeAsync(s,leaving:true);
            s.FestivalSample=null;
            s.WeeklyView=null;
            s.BattlePassView=null;
            s.JarsShown=null;
            s.JourneyShown=null;
            s.ElfDefensePlay=Guid.Empty;
            s.ElfDefenseNotice=Guid.Empty;
            _destinySeats.Remove(s);
            s.KnightTrip=null;
            s.Beast=null;
            await ClearPartyOnDisconnectAsync(s);
            s.TownAvatarRefreshPending = false;
            s.BackpackInitSent=false;s.DungeonId=0;s.MapId=0;s.Room=0;s.Kills=0;s.Op43Count=0;s.Op31Sent=false;s.PickedDrops.Clear();s.RoomKills.Clear();s.KilledByMap.Clear(); s.LoadedRooms.Clear(); s.PendingRoom = null;
            s.GrowthRun=null;
            s.AccelerationRun=null;
            s.ForestRun=null;
            if (returnFromRaid)
            {
                // C7 归还的是旧角色的队伍和战局。实扣门票、次数和结算原样保留。
                LeaveClassicRaidMap(s);
                s.Anton=null; s.RaidWaiting=false; s.AntonVisitToken=Guid.Empty;
                s.Sirocco=null; s.Ozma=null; s.Prey=null; s.CosmoFiend=null;
                s.SpecialRunKind=0; s.SpecialRunPartyId=0; s.SpecialRunMembers=0; s.SpecialPartyMode=0;
                s.SiroccoRewards=s.OzmaRewards=s.PreyRewards=s.CosmoFiendRewards=Array.Empty<(uint,uint)>();
            }
            s.SoulTournament=null;
            s.DestroyedQuestObjects.Clear();
            s.PendingStoryObject = null;
            s.StoryCinematicQuest = 0;
            if(s.SpecialRunKind==6&&s.Oculus!=null)foreach(var group in s.Oculus.Killed.GroupBy(k=>k.Map))s.KilledByMap[group.Key]=group.Select(k=>k.Actor).ToHashSet();s.SettlementStarted=false;
			s.Selected = null;
			s.AdventureOwner = 0;
			s.Adventure = default;
			s.AradRefreshAt = 0;
			s.AradRegion = 0;
			s.EliteOwner = 0;
			s.LoadedEliteParty = null;
			s.ChallengeRows = null;
			s.LastChallengeState = null;
			s.FeaturedChallenge = 0;
			s.ChallengeAwardPending = false;
			s.Phase = "CharacterList";
			foreach(int removed in UnregisterOnline(s))await RefreshFriendPresenceAsync(removed);
			// The return-to-roster callback always consumes a U32. The local build
			// has no external session to report, so use its explicit zero value.
			await SendAsync(stream, s, 1, 7, Packets.AckU32(0), "ack-return");
            if (returnFromRaid && _table?.DirectoryEndpoints.FirstOrDefault(e=>e.Def.Type==22 && e.Def.Group==99) is {} lobby)
            {
                // 单机内沿用已认证连接，只重新选择逻辑城镇。切换频道的 C3 不走此分支。
                s.GamePort=lobby.Port;
                s.ChannelReconnect=false;
                await SendAsync(stream,s,0,1,ChannelOp1For(s),"raid-return-town1");
#if CN100_SHORTCUTS
                _rosterReturn=new(new(s),priorRaidType);
#endif
            }
			await SendRosterAsync(stream, s);
			break;
		case 63:
		{
			await SendAsync(stream, s, 1, 63, new byte[1] { 1 }, "ack-63");
			int num26 = (((object)s.Selected != null) ? CharStore.GetCera(s.Selected) : 0);
			_log.Write($"DIAG cera53 id={s.Selected?.Id} cera={num26}");
			await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(num26), "noti-53");
            await CompleteEntryQuestSyncAsync(stream, s);
			break;
		}
		case 64:
		{
            if(await HandleSewingBasketAsync(stream,s,body))break;
			await EnsureBackpackInitAsync(stream, s);
            if (await TryNativeCashCartAsync(stream,s,body)) break;
            if (await BuyCollectionBasketAsync(stream,s,body)) break;
            if (await BuyDevilBasketAsync(stream,s,body)) break;
            if (await BuyDanjinAsync(stream,s,body)) break;
			int num44 = 0;
			uint num45 = 0u;
			bool flag4 = body.Length < 4 || body[1] != 0 || body[3] != 0 || body[2] < 1 || body[2] > 32 || body.Length < 4 + 15 * body[2];
			if (!flag4)
			{
				num44 = body[2];
				int off14 = 7;
				num45 = Wire.ReadU32(body, ref off14);
				for (int num46 = 1; num46 < num44; num46++)
				{
					int off15 = 4 + 15 * num46 + 3;
					if (Wire.ReadU32(body, ref off15) != num45)
					{
						flag4 = true;
						break;
					}
				}
			}
			int lvl475 = (((object)s.Selected != null) ? CharStore.GetCera(s.Selected) : 0);
			if (flag4)
			{
				_log.Write($"DIAG buy-cerashop64-malformed id={s.Selected?.Id} body={body.Length} count={num44} commodity={num45} -> Rejected(20)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-malformed");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			CashShopCatalog.Offer offer64 = null;
			int period64 = 0;
			int ability64 = 0;
			bool isAvatar64 = false;
			CashShopCatalog.AvatarOffer offer66;
			if (CashShopCatalog.TryGet(num45, out CashShopCatalog.Offer offer65) && (object)offer65 != null)
			{
				offer64 = offer65;
			}
			else if (CashShopCatalog.TryGetAvatar(num45, out offer66) && (object)offer66 != null)
			{
				int num47 = body[5];
				int num48 = body[6];
				bool flag5 = num48 < 1 || num48 > 3 || offer66.Period != num48 || num47 == 255;
				if (!flag5)
				{
					for (int num49 = 1; num49 < num44; num49++)
					{
						int num50 = 4 + 15 * num49;
						if (body[num50 + 1] != num47 || body[num50 + 2] != num48)
						{
							flag5 = true;
							break;
						}
					}
				}
				if (flag5)
				{
					_log.Write($"DIAG buy-cerashop64-avatar-period id={s.Selected?.Id} commodity={num45} rowPeriod={offer66.Period} reqPeriod={num48} ability={num47} -> Rejected(20)");
					await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-avatar-period");
					await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
					break;
				}
				offer64 = new CashShopCatalog.Offer(offer66.Item, 1L, offer66.Cera);
				period64 = num48;
				ability64 = num47;
				isAvatar64 = true;
			}
			if ((object)offer64 == null)
			{
				_log.Write($"DIAG buy-cerashop64-unknown id={s.Selected?.Id} commodity={num45} count={num44} cera={lvl475} -> Rejected(20)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-unknown");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			if (!isAvatar64 && num45==105773)
            {
                await BuyKingBoxAsync(stream,s,num44);
                break;
            }
            if (!isAvatar64 && num45==ElfResolveOrb.Product)
            {
                await BuyElfResolveTicketAsync(stream,s,num44,body.Length);
                break;
            }
            if (!isAvatar64 && await BuySeasonServiceAsync(stream,s,num45,num44,body)) break;
            if (!isAvatar64 && await BuyGoldContractAsync(stream,s,num45,num44)) break;
            if (!isAvatar64 && await BuyAppearanceAsync(stream,s,num45,num44,offer64)) break;
            if (offer64.Cera <= 0)
			{
				_log.Write($"DIAG buy-cerashop64-no-cera-price id={s.Selected?.Id} commodity={num45} item={offer64.Item} count={offer64.Count} cera={offer64.Cera} -> Rejected(20)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-noprice");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
            if(await BuyAccountCargoAsync(stream,s,num45,num44,offer64))break;
            if(await HandleBattlePassPurchaseAsync(stream,s,body,num45,num44,offer64))break;
			long num51 = offer64.Cera * num44;
			if (num51 > lvl475)
			{
				_log.Write($"DIAG buy-cerashop64-insufficient id={s.Selected?.Id} commodity={num45} item={offer64.Item} count={num44} price={offer64.Cera} total={num51} cera={lvl475} -> Rejected(11)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(11, num45), "buy-cerashop64-rejected-insufficient");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			int num52 = num45 switch
			{
				101098u => 0, 
				102046u => 1, 
				102531u => 2, 
				_ => -1, 
			};
			bool isExpansion64 = num52 >= 0 && (object)s.Selected != null;
			if (isExpansion64 && num44 != 1)
			{
				_log.Write($"DIAG buy-cerashop64-expansion-count id={s.Selected?.Id} commodity={num45} count={num44} -> Rejected(20)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-expansion-count");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			if (isExpansion64 && CharStore.GetExpansionStage(s.Selected) != num52)
			{
				_log.Write($"DIAG buy-cerashop64-expansion-stage id={s.Selected?.Id} commodity={num45} stage={CharStore.GetExpansionStage(s.Selected)} want={num52} -> Rejected(20)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-expansion-stage");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			int num53 = num45 switch
			{
				100063u => 0, 
				100064u => 1, 
				100065u => 2, 
				100066u => 3, 
				100067u => 4, 
				100068u => 5, 
				100069u => 6, 
				101062u => 7, 
				101063u => 8, 
				103662u => 9, 
				103663u => 10, 
				103664u => 11, 
				104889u => 12, 
				104890u => 13, 
				104891u => 14, 
				104892u => 15, 
				_ => -1, 
			};
			bool isCargo64 = num53 >= 0 && (object)s.Selected != null;
			if (isCargo64 && num44 != 1)
			{
				_log.Write($"DIAG buy-cerashop64-cargo-count id={s.Selected?.Id} commodity={num45} count={num44} -> Rejected(20)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-cargo-count");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			if (isCargo64 && CharStore.GetCargoStage(s.Selected) != num53)
			{
				_log.Write($"DIAG buy-cerashop64-cargo-stage id={s.Selected?.Id} commodity={num45} stage={CharStore.GetCargoStage(s.Selected)} want={num53} -> Rejected(20)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-cargo-stage");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			var purchase64 = CurrentPlayer(s) ? _store.PurchaseItem(s.Selected,offer64,num44,num52,num53,
				isAvatar64,period64,ability64,DateTimeOffset.UtcNow.ToUnixTimeSeconds()) : null;
			if (purchase64 == null)
			{
				await SendAsync(stream,s,1,64,Packets.CashShopRejected(20,num45),"buy-cerashop64-inventory-rejected");
				await SendAsync(stream,s,0,53,Packets.CeraWallet53(lvl475),"buy-cerashop64-noti53");
				break;
			}
			ApplyTicketRow(s,purchase64.Row);
			int newCera64 = CharStore.GetCera(purchase64.Row);
			int grantSlot64 = purchase64.Slot;
			long grantCount64 = purchase64.Count;
			bool grantIsNew64 = purchase64.IsNew;
			long grantPurchasedAt64 = purchase64.Timestamp;
			int expansionNewStage64 = CharStore.GetExpansionStage(purchase64.Row);
			int expansionExtra64 = CharStore.GetExpansionExtraSlots(purchase64.Row);
			int cargoNewStage64 = CharStore.GetCargoStage(purchase64.Row);
			int cargoNewCapacity64 = CharStore.GetCargoCapacity(purchase64.Row);
			_log.Write($"DIAG buy-cerashop64 id={s.Selected?.Id} commodity={num45} item={offer64.Item} itemCount={offer64.Count} count={num44} price={offer64.Cera} total={num51} cera={lvl475}->{newCera64} -> Purchased");
			if (isExpansion64)
			{
				_log.Write($"DIAG buy-cerashop64-expansion-granted commodity={num45} stage={num52}->{expansionNewStage64} extraSlots={expansionExtra64}");
			}
			else if (isCargo64)
			{
				_log.Write($"DIAG buy-cerashop64-cargo-granted commodity={num45} stage={num53}->{cargoNewStage64} capacity={cargoNewCapacity64}");
			}
			else if (isAvatar64)
			{
				var (value6, value7) = Packets.AvatarExpiry(period64, grantPurchasedAt64, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
				_log.Write($"DIAG buy-cerashop64-avatar-granted commodity={num45} item={offer64.Item} period={period64} ability={ability64} slot={grantSlot64} slotCount={grantCount64} isNew={grantIsNew64} avatarValue={value6} expiresAt={value7}");
			}
			else
			{
				_log.Write($"DIAG buy-cerashop64-item-granted commodity={num45} item={offer64.Item} count={offer64.Count * num44} slot={grantSlot64} slotCount={grantCount64} isNew={grantIsNew64}");
			}
			int total = ((num44 != 1) ? num44 : 0);
			int completed = ((num44 != 1) ? num44 : 0);
			await SendAsync(stream, s, 1, 64, Packets.CashShopPurchased(num45, total, completed), "buy-cerashop64-purchased");
			if (isExpansion64)
			{
				if (expansionNewStage64 >= 1)
				{
					await SendAsync(stream, s, 0, 66, Packets.InventoryExpanded66((ushort)expansionExtra64), "buy-cerashop64-noti66-expanded");
				}
			}
			else if (isCargo64)
			{
				if (cargoNewStage64 >= 1)
				{
					await SendAsync(stream, s, 0, 66, Packets.CargoExpanded66((ushort)cargoNewCapacity64), "buy-cerashop64-noti66-cargo-expanded");
				}
			}
			else if (isAvatar64 && num44 > 1)
			{
				await SendAvatarInventoryAsync(stream,s);
			}
            else if (!isAvatar64 && CharStore.ShopPetEgg(offer64.Item))
            {
                await SendPetsAsync(stream,s);
            }
			else if (MedalDaphne.Dedicated(offer64.Item))
			{
				await SendAsync(stream,s,0,13,MedalInventory(s.Selected),"buy-medal13");
			}
			else if (offer64.Count * num44 > 1 && CharStore.SeparateCopies(offer64.Item))
			{
				await SendItemMain13Async(stream,s);
			}
			else if (grantSlot64 >= 0)
			{
				if (isAvatar64)
				{
					long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
					if (!grantIsNew64)
					{
						await SendAsync(stream, s, 0, 14, Packets.UpdateAvatar14(grantSlot64, offer64.Item, period64, grantPurchasedAt64, ability64, nowUnix), "buy-cerashop64-noti14-avatar");
					}
					else
					{
						await SendAsync(stream, s, 0, 916, Packets.NewAvatar916(grantSlot64, offer64.Item, period64, grantPurchasedAt64, ability64, nowUnix), "buy-cerashop64-noti916-avatar");
					}
				}
				else if (!grantIsNew64)
				{
					await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(grantSlot64, offer64.Item, grantCount64), "buy-cerashop64-noti14");
				}
				else
				{
					await SendAsync(stream, s, 0, 916, Packets.NewItem916(grantSlot64, offer64.Item, grantCount64), "buy-cerashop64-noti916");
				}
			}
			await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(newCera64), "buy-cerashop64-noti53");
			break;
		}
        case 160:
        case 510:
            await OpenGiftAsync(stream, s, body, op);
            break;
        case 118: case 119: case 1530:
            await EditSocialBlocksAsync(stream,s,op,body);break;
		case 120:
            await SendSocialBlocksAsync(stream,s);
            await BeginTutorialIfPendingAsync(stream,s);
			break;
        case 777:
            await ChangeLowLevelCareerAsync(stream,s,body);break;
		case 1880:
            await ChangeBranchAsync(stream,s,body);break;
        case 494:
            await UseCareerBookAsync(stream,s,body);break;
        case 483:
            await HandleSkillResetAsync(stream,s,body);
            break;
        case 485:
            if(body.Length>0 && body[0]==1)
            {
                await RentPcWeaponAsync(stream,s,body);
                break;
            }
		{
			await SendAsync(stream, s, 0, 19, SkillPacketFor(s), "skill19-on-485");
			break;
		}
		case 28:
			await HandleChangeSkillSlotAsync(stream, s, body);
			break;
        case 331:
            await HandleSkillCommandsAsync(stream,s,body);
            break;
        case 29:
            await HandleSkillTrainingAsync(stream,s,body);
            break;
        case 30:
            await RefillRevivalAsync(stream,s,body);
            break;
		case 31:
		{
			if (body.Length < 4 || !CurrentPlayer(s))
			{
				await SendAsync(stream, s, 1, 31, Packets.Fail(20), "quest-accept31-no-character");
				break;
			}
			// DIAG fix-exit-avatar2: client is fully in town now (it sends op31
			// as part of town entry). Re-send UserInfo so the fashion cleared
			// on dungeon entry comes back. Fires once per dungeon exit.
			if (s.NeedTownAvatarResend)
			{
				s.NeedTownAvatarResend = false;
				await SendAsync(stream, s, 0, 2, TownUserInfo549For(s), "town-avatar2-resend31");
				_log.Write($"DIAG fix-exit-avatar2 id={s.Selected?.Id} resent op2 on op31 in town");
			}
			int off13 = 2;
			ushort noti = Wire.ReadU16(body, ref off13);
            if (noti is 20737 or 20738 && !s.AcceptedQuests.Contains(noti) && !AtWeddingPriest(s))
            {
                await SendAsync(stream,s,1,31,Packets.Fail(7),"priest-visit31");
                await ActivityFeedbackAsync(stream,s,"请到赫顿玛尔广场大司祭旁接取考验。");
                break;
            }
            if (FactionQuests.Handles(noti) && s.Phase!="Town")
            { await SendAsync(stream,s,1,31,Packets.Fail(7),"faction-choice-rejected31");break; }
            // DIAG blade-song-quests: 专属任务只有活动角色可接；限制中只能接 acceptable list；
            // 12486-12497 无原文不可接。
            if (s.Selected != null && !BladeSongRestrictions.CanAcceptQuest(s.Selected,noti,BladeSongEventEnded()))
            {
                _log.Write($"DIAG blade-song-quest-rejected char={s.Selected.Id} quest={noti} blade={BladeSongRestrictions.IsBladeSongChar(s.Selected)} restricted={BladeSongRestricted(s)}");
                await SendAsync(stream,s,1,31,Packets.Fail(20),"blade-song-quest31-rejected");
                break;
            }
            if (s.Selected == null || (!PastQuests.CanAcceptKnownQuest(s.Selected,noti)||!QuestCatalog.CharacterEligible(s.Selected,noti)))
            {
                await SendAsync(stream,s,1,31,Packets.Fail(20),"quest-accept31-ineligible");
                break;
            }
			if (s.Selected != null && CharStore.GetCompletedQuests(s.Selected).Contains(noti))
			{
				// DIAG fix-op31-completed: 已完成的任务不再回成功 ACK（否则客户端以为接取成功、引导反复恢复）。
				// 只从已接里去掉并持久化，然后回 Fail 让客户端自动取消该引导；手册刷新（345/561/342/21）照常发。
				s.AcceptedQuests.Remove(noti);
				PersistAcceptedQuests(s);
				_log.Write($"DIAG fix-op31-completed id={s.Selected?.Id} quest={noti} already-completed -> Fail, guide auto-cancel");
				await SendAsync(stream, s, 1, 31, Packets.Fail(20), "quest-accept31-completed");
				await SendAsync(stream, s, 0, 345, new byte[20], "quest-zero345");
				await SendQuestSnapshotAsync(stream, s, s.Selected, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected),
				    "quest-active561", "quest-snapshot342");
				await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, s.Selected==null?Array.Empty<uint>():QuestCatalog.Available(s.Selected, Activities)), "quest-list21");
				break;
			}
            if (!QuestCatalog.CanAccept(s.Selected, noti, Activities) ||
                (NeoDimensionCN.QuestBit(noti)!=0 && !NeoConversation(s,noti,accepting:true)))
            {
                await SendAsync(stream,s,1,31,Packets.Fail(20),"quest-accept31-requirements");
                break;
            }
			bool alreadyAccepted31 = s.AcceptedQuests.Contains(noti);
            var priorChalice=noti==5654 && !alreadyAccepted31 ? s.Selected : null;
			if (!alreadyAccepted31) s.AcceptedQuests.Add(noti);
            EpicQuests.AddNextSteps(s.AcceptedQuests, CharStore.GetCompletedQuests(s.Selected));
			if (!PersistAcceptedQuests(s))
			{
				await SendAsync(stream, s, 1, 31, Packets.Fail(20), "quest-accept31-not-saved");
				break;
			}
            if (priorChalice!=null)
                await SendQuestInventoryChangesAsync(stream,s,priorChalice,s.Selected);
            if (noti is 20737 or 20738 && !alreadyAccepted31)
                await ExplainWeddingAsync(stream,s,noti);
			if (noti==17004 && CurrentPlayer(s))
                ApplyTicketRow(s,_store.SyncAccountQuests(s.Selected));
            await SendAsync(stream, s, 1, 31, Packets.AcceptQuestAck(noti), "ack-accept31");
            if (noti==2636) await ActivityFeedbackAsync(stream,s,"穿戴耳环 · 在黑市南瓜球身边用普通聊天输入“耳环询价”，确认后可补齐精炼的时空石。");
            if (SoulTournament.Lesson(noti) && !alreadyAccepted31)
                await ActivityFeedbackAsync(stream,s,"单人对练 · "+LessonHint(s.Selected,noti));
            if (noti==2941 && !alreadyAccepted31)
                await ActivityFeedbackAsync(stream,s,"冒险传说 · 从中央公园往下走，去魔界集结地找休亚。");
            if (!alreadyAccepted31 && RaidMissionGuide(noti) is {Length:>0} routeTip)
                await ActivityFeedbackAsync(stream,s,routeTip);
            if (noti==SiroccoTrials.Parent && PendingTrialHandIn(s)!=0)
                await ActivityFeedbackAsync(stream,s,"希洛克的试炼 · 已有达标子任务。可在城镇普通聊天输入“交付试炼”，每次交付一项。");
            // 3273 starts with sharing the three doses obtained at 3270.
            bool shared = noti == 3273 && await FinishStoryEventAsync(stream,s,5149);
            uint step31 = alreadyAccepted31 && s.Phase=="Town" ? LevelStory.PendingHunt(s.Selected,noti) : 0u;
            if (step31!=0) shared = await FinishStoryEventAsync(stream,s,step31);
            if (alreadyAccepted31 && !shared && noti!=3273 && step31==0)
                shared=await ResumeStoryEventAsync(stream,s,noti,refresh:false);
			if (alreadyAccepted31 && !shared) break;
			await SendAsync(stream, s, 0, 345, new byte[20], "quest-zero345");
			_log.Write($"DIAG accept-quest561 id={s.Selected?.Id} quest={noti} active=[{string.Join(",", s.AcceptedQuests)}]");
			await SendQuestSnapshotAsync(stream, s, s.Selected, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected),
			    "quest-active561", "quest-snapshot342");
			await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, s.Selected==null?Array.Empty<uint>():QuestCatalog.Available(s.Selected, Activities)), "quest-list21");
			break;
		}
		case 32:
		{
			if ((object)s.Selected == null || s.Account == null)
			{
				await SendAsync(stream, s, 1, 32, Packets.Fail(20), "fail-giveup32-noselect");
				break;
			}
			int num37;
			if (body.Length >= 4)
			{
				num37 = body[2] | (body[3] << 8);
			}
			else
			{
				if (body.Length < 2)
				{
					await SendAsync(stream, s, 1, 32, Packets.Fail(20), "fail-giveup32-short");
					break;
				}
				num37 = body[0] | (body[1] << 8);
			}
			if (num37 <= 0 || num37 >= 30000)
			{
				await SendAsync(stream, s, 1, 32, Packets.Fail(20), "fail-giveup32-range");
				break;
			}
            if(num37==CharStore.EnlightenmentQuest||AwakeningDialogue.Handles((uint)num37)){await SendAsync(stream,s,1,32,Packets.Fail(7),"scroll-cant-giveup32");break;}
            var abandoned = s.Account == s.Selected.AccountId ? _store.AbandonRegularQuest(s.Selected, (uint)num37) : null;
            if (abandoned == null)
            {
                await SendAsync(stream, s, 1, 32, Packets.Fail(7), "quest-giveup-rejected32");
                break;
            }
            var priorAbandon=s.Selected;
            ApplyTicketRow(s, abandoned);
            if (num37==5654)
                await SendQuestInventoryChangesAsync(stream,s,priorAbandon,abandoned);
            s.PendingStoryWalk=null;
            _log.Write($"DIAG giveup-quest32 id={s.Selected.Id} quest={num37} active=[{string.Join(",",s.AcceptedQuests)}]");
			await SendAsync(stream, s, 1, 32, Packets.GiveupQuestAck((uint)num37), "ack-giveup32");
			await SendAsync(stream, s, 0, 345, new byte[20], "giveup-quest-zero345");
			await SendQuestSnapshotAsync(stream, s, s.Selected, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected),
			    "giveup-quest-active561", "giveup-quest-snapshot342");
			await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected.Level, QuestCatalog.Available(s.Selected, Activities)), "giveup-quest-list21");
			break;
		}
		case 33:
		{
			if (body.Length is not (6 or 7) || body[0] != 33 || body[1] != 0) break;
			ushort quest = BitConverter.ToUInt16(body,2);
            if(quest is >=6533 and <=6536)
            {
                await HandleCombatTitleAsync(stream,s,quest,body);
                break;
            }
            if(quest is >=6400 and <=6403)
            {
                await DazzlementTaskAsync(stream,s,quest,body);
                break;
            }
            s.InteractionTraceCounts.TryGetValue(33,out int questTrace);if(questTrace<12){s.InteractionTraceCounts[33]=questTrace+1;_log.Write($"DIAG quest-trigger quest={quest} port={s.GamePort} xy={s.X},{s.Y} body={Convert.ToHexString(body)}");}
            // Includes the Dark Dimension ship, Wisdom, and the two
            // range substeps otherwise classified as simple triggers.
            if(SirocoQuestChain.IsRangeQuest(quest)){await HandleSirocoRangeAsync(stream,s,quest,body);break;}
            if (SoulTournament.Match(quest))
            {
                if (!CurrentPlayer(s) || !SoulTournament.EligibleLesson(s.Selected,quest))
                { await SendAsync(stream,s,1,33,Packets.Fail(7),"solo-lesson-inactive33"); break; }
                var drillStatus=new List<byte>{1};
                Wire.PutU16(drillStatus,quest);
                Wire.PutU32(drillStatus,CharStore.QuestRemaining(s.Selected,quest));
                await SendAsync(stream,s,1,33,drillStatus.ToArray(),"solo-lesson-progress33");
                break;
            }
            if(quest==7006)
            {
                if(!CurrentPlayer(s) || !s.AcceptedQuests.Contains(7006u) || body[4]!=0 ||
                    body[5]!=0 || (body.Length==7 && body[6]!=0) ||
                    _store.RecordFiendCounter(s) is not {} credited)
                {
                    await SendAsync(stream,s,1,33,Packets.Fail(7),"fiend-counter-invalid33");
                    break;
                }
                ApplyTicketRow(s,credited);
                var ack=new List<byte>{1};
                Wire.PutU16(ack,quest);
                Wire.PutU32(ack,CharStore.QuestRemaining(credited,quest));
                await SendAsync(stream,s,1,33,ack.ToArray(),"fiend-counter33");
                await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
                    QuestCatalog.EffectiveAccepted(credited,s.AcceptedQuests),credited),"fiend-counter561");
                break;
            }
            if(SiroccoTrials.Handles(quest)){
                await HandleTrialEventAsync(stream,s,quest,body);
                break;
            }
            if(quest==CharStore.EnlightenmentQuest){await HandleEnlightenmentNpcAsync(stream,s,body);break;}
            if(AwakeningDialogue.Handles(quest)){await HandleRoyDialogueAsync(stream,s,quest,body);break;}
            if(NpcQuests.Handles(quest)){await HandleQuestNpcAsync(stream,s,quest,body);break;}
            if(quest==CharStore.BoardAirshipQuest||EpicQuests.IsSimpleTrigger(quest) && !QuestCollectionDrops.Handles(quest)){
              bool reached=quest!=CharStore.BoardAirshipQuest || (s.Phase=="Town" && s.Town==76 && s.Area==0
                  && s.Selected!=null && CharStore.UsedAirshipItem(s.Selected) && body[^1]==0);
              var scene=StoryScene.For(quest);
              if(scene!=null) reached=scene.CanReportCinematic(s);
              // Original town scenes 121 and 122 have [MAP] -1. The
              // separate replay maps 7159/7161 run 124/125 instead.
              if(quest is 3158 or 3187)
                  reached=s.Phase=="Town" && s.Town==39 && s.Area==(quest==3158 ? 0u : 1u);
              // Both answer lists refer to NPC 331, including the
              // AT SWORDMAN path. Keep selection on the existing branch.
              if(quest is 3868 or 3869)
                  reached=s.Phase=="Town" && s.Town==22 && s.Area==3;
              if(quest==AeternaStory.Descent)
                  reached=CurrentPlayer(s) && AeternaStory.DescentReported(s,body);
              // 3817 is an intermediate substep, not the route ending.
              // Astray Alsor's 2123 plays in 91597. 91599 uses 2125.
              if(quest==3817)
                  reached=s.Phase=="Dungeon" && s.DungeonId==163 && s.MapId==91597 &&
                      s.ActiveDungeonRoute is { Quest:3494, Dungeon:163 } &&
                      s.AcceptedQuests.Contains(3494u) && s.Selected!=null &&
                      EpicQuests.NextStep(3494,CharStore.GetCompletedQuests(s.Selected))==3817;
              var ready=reached&&s.Authed&&s.Selected!=null&&s.Account==s.Selected.AccountId&&s.AcceptedQuests.Contains(quest)?_store.SetWisdomReady(s.Selected,quest,true):null;
              if(ready==null){await SendAsync(stream,s,1,33,Packets.Fail(7),"epic-simple-rejected33");break;}
              ApplyTicketRow(s,ready);var ack=new List<byte>{1};Wire.PutU16(ack,quest);Wire.PutU32(ack,0);
              await SendAsync(stream,s,1,33,ack.ToArray(),"epic-simple33");
              await FinishStoryEventAsync(stream,s,quest);
              await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"epic-simple561");
              if(scene!=null){
                s.StoryCinematicQuest=quest;
                await FinishStorySceneAsync(stream,s,scene);
              }
              break;
            }
            if (body.Length==6 && body[4]==0 && body[5]==0 &&
                await ResumeStoryEventAsync(stream,s,quest))
            {
                var stepAck=new List<byte>{1};
                Wire.PutU16(stepAck,quest);
                Wire.PutU32(stepAck,CharStore.QuestRemaining(s.Selected,quest));
                await SendAsync(stream,s,1,33,stepAck.ToArray(),"story-parent-resumed33");
                break;
            }
                        if(quest==12196){
              var ready=s.Authed&&s.Selected!=null&&s.Account==s.Selected.AccountId&&s.Phase=="Town"&&s.Town==76&&s.Area==0&&s.AcceptedQuests.Contains(quest)&&body[^1]==0?_store.SetWisdomReady(s.Selected,quest,true):null;
              if(ready==null){await SendAsync(stream,s,1,33,Packets.Fail(7),"bilar-ui-rejected33");break;}
              ApplyTicketRow(s,ready);var ack=new List<byte>{1};Wire.PutU16(ack,quest);Wire.PutU32(ack,0);await SendAsync(stream,s,1,33,ack.ToArray(),"bilar-ui33");await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,ready),"bilar-ui561");break;
            }
			if (s.Selected == null || !s.AcceptedQuests.Contains(quest) || !(TitleBook.Handles(quest) || PetProgress.Steps.ContainsKey(quest) || ExpertJobs.Route(quest) != null || QuestCatalog.ReadyOnAccept(quest) || CharStore.WisdomReady(s.Selected,quest) || quest==SirocoStory.Quest&&CharStore.SirocoStoryReady(s.Selected) || QuestCollectionDrops.Handles(quest) || EpicQuests.IsHunt(quest) || EpicQuests.ClearObjective(quest)!=null || (EpicQuests.IsQuestClear(quest) && EpicQuests.QuestClearReady(s.Selected,quest))))
			{ await SendAsync(stream,s,1,33,Packets.Fail(7),"quest-trigger33-unproven"); break; }
			uint rem33 = CharStore.QuestRemaining(s.Selected, quest);
			var response=new List<byte>{1};Wire.PutU16(response,quest);Wire.PutU32(response,rem33);
			await SendAsync(stream,s,1,33,response.ToArray(),"hunt-quest-trigger33");
			break;
		}
		case 34:
		{
            if (body.Length < 4) { await SendAsync(stream,s,1,34,Packets.Fail(7),"quest-short34"); break; }
            ushort id = BitConverter.ToUInt16(body, 2);
            ushort choice = body.Length >= 6 ? BitConverter.ToUInt16(body, 4) : ushort.MaxValue;
            if (await ResumeStoryEventAsync(stream,s,id) && CharStore.QuestRemaining(s.Selected,id)!=0)
            {
                await SendAsync(stream,s,1,34,Packets.Fail(7),"story-next-step34");
                await ActivityTextAsync(stream,s,"上一项剧情目标已保存，请按更新后的任务栏完成下一步。");
                break;
            }
            if (id == CharStore.EnlightenmentQuest) await FinishEnlightenmentScrollAsync(stream, s, body);
            else if (AwakeningDialogue.Handles(id)) await FinishRoyDialogueAsync(stream, s, id, body);
            else if (id == SirocoStory.Quest) await FinishSirocoStoryQuestAsync(stream, s);
            else await FinishRegularQuestAsync(stream, s, id, choice);
            break;
		}
		case 35:
        case 623:
            if ((op == 35 && body.Length != 7) || (op == 623 && body.Length != 13)) break;
            // C35/C623 proves the client has started normal movement in the
            // entered scene. Its next C36 is a portal transition, not replay.
            if (s.ChannelEntryAreaPending && s.Phase == "Town")
            {
                s.ChannelEntryAreaPending = false;
                _log.Write($"DIAG channel-entry-movement-ready char={s.Selected?.Id} op={op}");
            }
			if (body.Length >= 5)
			{
				int off = 0;
                int x=Wire.ReadU16(body, ref off), y=Wire.ReadU16(body, ref off);
                if (LateSeriaStep(s,x,y)) break;
                s.X=x; s.Y=y;
                bool storyStep=s.PendingStoryWalk!=null;
                if (storyStep) await RetryStoryWalkAsync(stream,s);
				if (body.Length > off)
				{
					s.Dir = body[off];
				}
                if (!storyStep && AtSeriaDoor(s))
                {
                    await ExitSeriaDoorAsync(stream,s);
                    break;
                }
			}
            if (CurrentPlayer(s) && s.Selected.Level>=35 && BesideAisha(s) && s.AishaHintCharacter!=s.Selected.Id)
            {
                s.AishaHintCharacter=s.Selected.Id;
                await ActivityTextAsync(stream,s,"爱莎 · 想单人对练，请在我旁边用普通聊天输入“爱莎指引”。");
            }
			break;
		case 745:
            await PrecheckTownAreaAsync(stream,s,body);
            break;
		case 36:
		{
            s.PendingStoryWalk=null;
			if ((object)s.Selected == null)
			{
                // 03026E73、03026E86，拒绝时也要带上所请求的城镇与区域。
                byte[] area=body.Length>=5 ? body[..5] : new byte[5];
                await SendAsync(stream, s, 1, 36, [..Packets.Fail(20),..area], "fail-area-noselect");
				break;
			}
            if (body.Length < 9) break;
            if (LateSeriaDoor(s,body)) break;
            s.SeriaDoorSentUntil=0;
            bool visitPassHall=false;
            if (s.ChannelEntryAreaPending)
            {
                // The first C36 on channel handoff replays the old channel's
                // area. Keep the room sent by entry N23 authoritative once.
                s.ChannelEntryAreaPending = false;
                SetChannelEntryTown(s);
                _log.Write($"DIAG channel-entry-area-reset char={s.Selected.Id}");
            }
            else
            {
                uint prevTown = s.Town, prevArea = s.Area; int prevX = s.X, prevY = s.Y;
                byte prevDir = s.Dir;
                if (BitConverter.ToUInt32(body, 0) == OrdinaryPrey.Town &&
                    (body[4] != 0 || !CurrentPlayer(s) || !OrdinaryPrey.Access(s.Selected)))
                {
                    await ActivityFeedbackAsync(stream,s,"普通普雷需要达到95级并完成亚瑟的前置剧情。");
                    await SendTownAreaAsync(stream,s);
                    break;
                }
                if (WulingAreaDenial(s.Selected,BitConverter.ToUInt32(body,0),body[4]) is { } moveDenied)
                {
                    await ActivityFeedbackAsync(stream,s,moveDenied);
                    await SendTownAreaAsync(stream,s);
                    break;
                }
                int off12 = 0;
                s.Town = Wire.ReadU32(body, ref off12);
                s.Area = body[off12++];
                s.X = Wire.ReadU16(body, ref off12);
                s.Y = Wire.ReadU16(body, ref off12);
                if (body.Length > off12) s.Dir = body[off12];
                ResolveLoginRoomExit(s,prevTown,prevArea,body);
                CheckGrowthCommandArea(s, prevTown, prevArea, prevX, prevY, prevDir, body);
                CheckDestinyArea(s,prevTown,prevArea,prevX,prevY,prevDir,body);
                if (NeoChannel(s) && (s.Town!=NeoDimensionCN.Town || s.Area>4))
                    SetChannelEntryTown(s);
                else if (!NeoChannel(s) && s.Town==NeoDimensionCN.Town)
                {
                    s.Town=prevTown; s.Area=prevArea; s.X=prevX; s.Y=prevY; s.Dir=prevDir;
                    await ActivityFeedbackAsync(stream,s,"请完成船长鲁特的引导任务，通过魂·异界专属频道登船。");
                }
                if (ExpeditionChannel(s) && s.Town!=AeternaStory.Town)
                    SetChannelEntryTown(s);
                if (s.Town == AeternaStory.Town && ExpeditionAreaDenial(s) is {} expeditionReason)
                {
                    s.Town = prevTown; s.Area = prevArea; s.X = prevX; s.Y = prevY; s.Dir = prevDir;
                    await ActivityFeedbackAsync(stream,s,expeditionReason);
                }
                if (s.Town==Sanctuary.Town && (s.Area>2 || !SanctuaryAccess(s)))
                {
                    string sanctuaryGate=!Activities.Enabled(Sanctuary.Event) ? "圣域活动未开启" :
                        s.Selected.Level<100 ? "角色达到100级后可参与" :
                        !CharStore.GetCompletedQuests(s.Selected).Contains(17000u) ? "请先完成巴恩的引导任务" :
                        "请从普通频道的圣域入口进入";
                    if (prevTown==Sanctuary.Town)
                    {
                        s.Town=38; s.Area=1; s.X=450; s.Y=234; s.Dir=5;
                    }
                    else
                    {
                        s.Town=prevTown; s.Area=prevArea; s.X=prevX; s.Y=prevY; s.Dir=prevDir;
                    }
                    await ActivityFeedbackAsync(stream,s,"教团前哨基地："+sanctuaryGate);
                }
                // Arwen's enter-town2 exit can replay the event town as destination.
                // The native C36 tail carries source town/area and the exit NPC.
                if (prevTown == 156 && body.Length >= 20 && BitConverter.ToUInt32(body,16) == 500000173)
                {
                    s.Town=38; s.Area=1; s.X=450; s.Y=234; s.Dir=5;
                    _log.Write($"DIAG elven-town-return char={s.Selected.Id} target=38/1");
                }

                // DIAG blade-song-town: 限制中的活动角色城镇白名单接入点。
                // 专属城镇 town id 在 PVF 没查到，blade-shop.json AllowedTowns 为空时不拦截、只记日志；
                // 核心线定下城镇后填配置即生效，越界移动纠正回原城镇。
                if (BladeSongRestricted(s) && !BladeSongRestrictions.TownAllowed(s.Town))
                {
                    _log.Write($"DIAG blade-song-town-rejected char={s.Selected.Id} target={s.Town}/{s.Area} keep={prevTown}/{prevArea}");
                    s.Town = prevTown; s.Area = prevArea; s.X = prevX; s.Y = prevY;
                }
                else if (BladeSongRestricted(s))
                    _log.Write($"DIAG blade-song-town-move char={s.Selected.Id} town={s.Town}/{s.Area} whitelist={(BladeSongRestrictions.AllowedTowns.Length == 0 ? "unset" : "set")}");
                s.SeriaEntryTown=s.Town==38 && s.Area==1 ? prevTown : 0;
                visitPassHall=(s.Town!=prevTown || s.Area!=prevArea) &&
                    (s.Town==8 && s.Area==0 || s.Town==39 && s.Area==4);
            }
			if(DarkShip(s)&&(s.Town!=79||s.Area>1)||IsOculusChannel(s)&&s.Town!=81||IsSpecialChannel(s,111)&&s.Town!=67||IsSpecialChannel(s,107)&&s.Town!=85||RevelationChannel(s)&&CharStore.RevelationUnlocked(s.Selected)&&s.Town!=94){SetChannelEntryTown(s);_log.Write($"DIAG special-portal-route char={s.Selected.Id} target={s.Town}/{s.Area} xy={s.X},{s.Y}");}
            _log.Write($"DIAG op36-set-area id={s.Selected?.Id} town={s.Town} area={s.Area} x={s.X} y={s.Y} dir={s.Dir}");
            RememberPublicTown(s);
			await SendTownAreaAsync(stream, s);
            if (GuildHall(s)) await GuildVisitAsync(stream,s);
            if (visitPassHall && s.Town==BitConverter.ToUInt32(body,0) && s.Area==body[4])
                await RecordPassHallVisitAsync(stream,s);
            if (s.Town==AeternaStory.Town) await PublishExpeditionAsync(stream,s);
            if (s.Town==Sanctuary.Town) await PublishSanctuaryDoorsAsync(stream,s);
            if(s.Town==SiroccoChallengeDungeons.WaitingTown&&(s.Area==SiroccoChallengeDungeons.WaitingArea||s.Area==SiroccoChallengeDungeons.ReturnArea))await SendSiroccoChallengeSequentialAsync(stream,s);
            if(SpecialPartyKind(s)==6&&s.PartyId!=0)await RestoreTownPartyMembershipAsync(s);
            if(SpecialPartyKind(s)==11&&s.PartyId!=0)await SendToSessionAsync(s,0,9,NativePartyInfo(s,refresh:true),"blackcrow-area-party9");
			break;
		}
		case 132:
			if ((object)s.Selected != null)
			{
				await SendTownAreaAsync(stream, s);
			}
			break;
		case 143:
            if (await HandleTutorialPotionAsync(stream,s,body)) break;
			if (body.Length == 6)
			{
				uint flagRaw143 = BitConverter.ToUInt32(body, 1);
				_log.Write($"DIAG cutscene-flag143-raw scope={body[0]} flag={flagRaw143} b5={body[5]} char={s.Selected?.Id}");
			}
			if (body.Length == 6 && body[0] == 0 && body[5] == 1 && s.Selected != null)
			{
				uint flag143 = BitConverter.ToUInt32(body, 1);
				if (flag143 <= 102)
				{
					var seen143 = _store.MarkCutsceneSeen(s.Selected, (byte)flag143);
					if (seen143 != null)
					{
						s.Selected = seen143;
						int ri143 = s.Roster.FindIndex(c => c.Id == seen143.Id);
						if (ri143 >= 0) s.Roster[ri143] = seen143;
					}
					_log.Write($"DIAG cutscene-flag143 char={s.Selected.Id} flag={flag143}");
				}
			}
			if (body.Length == 6 && body[0] == 1 && body[5] == 1 && s.Selected != null && s.Account != null)
			{
				uint flagS1 = BitConverter.ToUInt32(body, 1);
				if (flagS1 < 16)
				{
					bool addedS1 = _store.SetAccountFlag(s.Account, (byte)flagS1);
					_log.Write($"DIAG cutscene-flag143-scope1 account={s.Account} flag={flagS1} added={addedS1}");
				}
			}
			await SendAsync(stream, s, 1, 143, new byte[2] { 1, 0 }, "ack-tutorial-flag143");
			break;
		case 15:
            if (await HandleRaidSelectionAsync(stream,s)) break;
            if(s.Selected!=null && s.Phase=="Selected" && !CharStore.IsTutorialFinished(s.Selected))s.Phase="TutorialPreview";
			if(await HandleAntonSelectEnterAsync(stream,s))break;
            if (s.Town==79 && !AtDarkGate(s))
            {
                await SendAsync(stream,s,1,15,Packets.Fail(20),"dark-gate-denied15");
                break;
            }
            await SyncSkyCastleGateAsync(stream,s);
            await SyncStoryGateAsync(stream,s);
            if(s.Town==35 && s.Area==1) await PublishEkernCountsAsync(stream,s);
            if(s.Town==38 && s.Area==5) await PublishAltarEntriesAsync(stream,s);
            if(s.Town==22 && s.Area==4) await SendLukeNormalAsync(stream,s);
            if(AtAbaddon(s)) await PublishDazzlementAsync(stream,s);
            await PublishSoulRushAsync(stream,s);
            if(AtJoann(s)) await PublishLandCountAsync(stream,s);
            if (NeoChannel(s)) await PublishNeoAsync(stream,s);
            if (ExpeditionChannel(s)) await PublishExpeditionAsync(stream,s);
            if(RevelationChannel(s) && CurrentPlayer(s) && CharStore.RevelationUnlocked(s.Selected))
                await SendAsync(stream,s,0,537,_store.RevelationCounts(s.Selected),"revelation-gate537");
            await SendAsync(stream, s, 1, 15, new byte[3] { 1, 1, 0 }, "ack-enter-dungeon15");
			await SendAsync(stream,s,0,27,await GriefSelectorAsync(stream,s),"dungeon-list27");
            if(IsSpecialChannel(s,110)||(s.Town==SiroccoChallengeDungeons.WaitingTown && s.Area is not (4 or 7)))await SendSiroccoChallengeSequentialAsync(stream,s);
			break;
        case 1858:
		case 16:
		{
            long entryStart = System.Diagnostics.Stopwatch.GetTimestamp();
            AeternaCN.Run expeditionEntry=null;
            string expeditionReason="当前区域的挑战已变化";
            if(op==1858)
            {
                expeditionEntry=SelectExpedition(s,body,out expeditionReason);
                if(expeditionEntry==null)
                {
                    await DenyExpeditionAsync(stream,s,expeditionReason);
                    break;
                }
                body=expeditionEntry.Selection();
            }
			if (body.Length < 5 || body[4] > 4)
			{
				_log.Write($"DIAG dungeon-select-invalid length={body.Length}");
				await SendAsync(stream, s, 1, 16, new byte[] { 0, 0, 0 }, "reject-dungeon-difficulty16");
				break;
			}
			            if(body.Length>=5 && s.Selected!=null && (s.Phase=="Selected"||s.Phase=="TutorialPreview") && !CharStore.IsTutorialFinished(s.Selected)){
                uint reqTutDungeon=BitConverter.ToUInt32(body,0);
                bool validTutRoute=TutorialCatalog.Routes.Any(x=>x.Job==s.Selected.Job&&x.Dungeon==reqTutDungeon);
                if(!validTutRoute){await SendAsync(stream,s,1,16,Packets.Fail(20),"tutorial-route-mismatch16");break;}
                s.Phase="Town";
            }
            // Both kinds of direct continuation validate against a saved clear.
            // Luke can only advance one step on today's already-selected branch.
            var priorRuby=RubyFloor03.Find(s);
            if (rubyFrom72!=null && (priorRuby!=rubyFrom72 || s.Phase!="Dungeon"))
            {
                await DenyRubyEntry03Async(stream,s,rubyFrom72,"ruby-stale16");
                break;
            }
            if (s.Phase!="Town" && !(op==16 && ConquestNext(s,BitConverter.ToUInt32(body,0))) && !(op==16 && LukeNormal.Continuing(s) &&
                LukeNormal.At(s.Selected,LukeNormal.Now).Next==BitConverter.ToUInt32(body,0)))
            {
                if (priorRuby==null || !RubyFloor03.Managed(BitConverter.ToUInt32(body,0))) break;
                if (s.Phase=="DungeonSelect" && s.MapId==priorRuby.Route.First &&
                    BitConverter.ToUInt32(body,0)==priorRuby.Route.Dungeon && !s.SettlementStarted &&
                    CurrentPlayer(s) && s.Selected is {} entering && CharStore.RubyReceipt03(entering,priorRuby,false))
                {
                    var reply=new List<byte>{1,3};
                    Wire.PutU16(reply,(ushort)entering.Id);
                    await SendAsync(stream,s,1,16,reply.ToArray(),"ruby-select-replay16");
                    break;
                }
                uint next=RubyNextPaidFloor(s);
                uint request=BitConverter.ToUInt32(body,0);
                if ((next==0 || request!=next) && !RubyMayEnterTomb(s,priorRuby,request))
                {
                    await DenyRubyEntry03Async(stream,s,rubyFrom72,"ruby-wrong-next16");
                    break;
                }
            }
            if(s.SpecialRunKind==6 && (s.Oculus==null || s.Oculus.Completed || s.Oculus.Expired(DateTimeOffset.UtcNow) ||
               s.Oculus.Rules.Dungeon!=BitConverter.ToUInt32(body,0) || s.Oculus.Rules.Mode!=s.SpecialPartyMode ||
               !CharStore.OculusPaid(s.Selected,s.Oculus,open:true)))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"oculus-entry-denied16");
                break;
            }
            if(s.SpecialRunKind==11 && (s.BlackCrow==null || !s.BlackCrow.CanEnter(BitConverter.ToUInt32(body,0)) ||
               !CharStore.CrowPaid(s.Selected,s.BlackCrow,open:true) ||
               BlackCrowRun.IsDailyDungeon(s.BlackCrow.EntryDungeon) && s.BlackCrow.Difficulty!=body[4]))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"blackcrow-unrelated-map16");
                break;
            }
            if (s.SpecialRunKind is 5 or 7)
            {
                uint requested=BitConverter.ToUInt32(body,0);
                bool permitted=s.SpecialRunKind==5
                    ? s.Evildom?.CanEnter(requested,DateTimeOffset.UtcNow)==true && CharStore.EvildomPaid(s.Selected,s.Evildom)
                    : s.Exile?.CanEnterMap(requested,DateTimeOffset.UtcNow)==true && CharStore.ExilePaid(s.Selected,s.Exile);
                if(!permitted)
                {
                    await SendAsync(stream,s,1,16,Packets.Fail(20),"operation-unrelated-map16");
                    break;
                }
            }
            // Check the paid roster before any unrelated entry path can spend its own materials.
            if (s.SpecialRunKind is 8 or 9 or 10 or 12 &&
                ActiveAdmission(s)?.Allows(BitConverter.ToUInt32(body,0))!=true)
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"raid-unrelated-map16");
                break;
            }
            // Expedition entries originate from a live map point in C1858. A generic
            // selection cannot identify that point or its associated monster group.
            if(expeditionEntry==null && (ExpeditionChannel(s) || AeternaStory.Linked(BitConverter.ToUInt32(body,0))!=null))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"ilrustrea-requires-point16");
                if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"请在永恒大陆专属频道选择区域中的怪物。");
                break;
            }
            if (NeoChannel(s)!=NeoDimensionCN.Dungeon(BitConverter.ToUInt32(body,0)) ||
                (NeoChannel(s) && !AtNeoGate(s)))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"neo-channel-denied16");
                if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"魂·异界请在专属频道从船尾的次元门单人进入。");
                break;
            }
            if(await HandleAntonEnterAsync(stream,s,body))break;
            uint trialDungeon = BitConverter.ToUInt32(body, 0);
            SoulRushCN.Run rushEntry=null;
            if(s.SoulRush!=null || trialDungeon==SoulRushCN.Dungeon)
            {
                if(s.SoulRush!=null || !MayEnterSoulRush(s,body[4]) ||
                   CharStore.SoulRushState(s.Selected,SoulRushCN.Today()) is not {} rushState)
                {
                    await SendAsync(stream,s,1,16,Packets.Fail(20),"soul-rush-denied16");
                    if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"灵魂之冢 · 请在亡者峡谷单人进入。普通需95级并完成紧急求助，困难另需100级并完成邪恶的冤魂。");
                    break;
                }
                rushEntry=new SoulRushCN.Run(s.Selected,body[4],rushState);
            }
            var gatheringEntry=trialDungeon==GatheringRun.Dungeon ? await SelectGatheringAsync(stream,s,body[4]) : null;
            if (trialDungeon==GatheringRun.Dungeon && gatheringEntry==null) break;
            // Use Roy's episode gate and the fixed difficulty before
            // changing the active dungeon or spending entry fatigue.
            if (trialDungeon==AwakeningTrial.Dungeon &&
                (!CurrentPlayer(s) || s.SpecialRunKind!=0 || !AtAwakeningRoy(s) ||
                 !AwakeningDialogue.Eligible(s.Selected,6422)))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"awakening-trial-entry-rejected16");
                break;
            }
            if(s.Land!=null || (trialDungeon==LostLandCN.Dungeon && !MayEnterLand(s)))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"land-gate16");
                if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,s.Land!=null ?
                    "遗忘之地 · 请先返回城镇。" : "遗忘之地 · 达到25级后请从西海岸乔安处单人进入。");
                break;
            }
            if(trialDungeon==GraveTowerCN.Dungeon && !AtGraveGate(s))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"grave-gate16");
                if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"冥灵之塔需达到100级，解锁亡者峡谷后在当地单人进入。");
                break;
            }
            bool dazzleRequest=DazzlementCN.Handles(trialDungeon);
            if(s.Dazzle!=null || dazzleRequest && (trialDungeon!=DazzlementCN.Lobby || !DazzleGate(s)))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"dazzlement-gate16");
                if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"请用 95 级以上角色在亡者峡谷单人选择眩惑之塔。");
                break;
            }
            var pit=AbaddonCN.Resolve(trialDungeon,body[4]);
            if(AbaddonCN.Is(trialDungeon) && (pit==null || !AtAbaddon(s)))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"abaddon-selection-denied16");
                break;
            }
            if(pit!=null) trialDungeon=pit.Dungeon;
            var ruby03=RubyFloor03.Managed(trialDungeon) ? SelectRuby03(s,trialDungeon) : null;
            if (RubyFloor03.Managed(trialDungeon) && ruby03==null)
            {
                await DenyRubyEntry03Async(stream,s,rubyFrom72,"ruby-entry-denied16");
                break;
            }
            if (ruby03!=null) trialDungeon=ruby03.Route.Dungeon;
            if (s.SpecialRunKind == 0 && (trialDungeon is 10u or 11u) &&
                SkyCastleEntryReason(s, trialDungeon, body[4]) is { } skyDenial)
            {
                _log.Write($"DIAG story-entry16 dungeon={trialDungeon} gate=185 reason={skyDenial}");
                await SendAsync(stream, s, 1, 16, Packets.Fail(20), "sky-requirements16");
                if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,skyDenial switch
                {
                    "level" => "天空之城 · 需要 17 级。",
                    "difficulty" => "天空之城 · 请在前两档难度中选择。",
                    "area-quest" => "天空之城 · 请先交付「如何进入天空之城」。",
                    "pass" => "天空之城 · 普通入口需要先交付「获得通行证」。进行剧情时请走任务指引入口。",
                    _ => "天空之城 · 剧情入口需要接取「进入天空之城」或「探索天空之城」。"
                });
                break;
            }
            if (Ekern.Is(trialDungeon) && !await CheckEkernEntryAsync(stream,s,trialDungeon)) break;
            if (LukeNormal.Is(trialDungeon) && !await CheckLukeNormalAsync(stream,s,trialDungeon)) break;
            if (KurunCN.Is(trialDungeon) && (s.SpecialRunKind!=0 || s.Town!=18 || s.Area!=0))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"kurun-gate16");
                break;
            }
            // Ordinary CN100 story selection only, before any entry debit or side effects.
            var storyDoor = s.SpecialRunKind == 0 ? StoryEntry.ForSelection(s.Selected, trialDungeon) : null;
            // WDM prerequisites also cover variants with dedicated rooms and prices.
            var admission = storyDoor ?? (s.SpecialRunKind == 0 ? StoryEntry.Linked(trialDungeon) : null);
            if (!HasMinePartyPass(s,admission))
            {
                await SendAsync(stream, s, 1, 16, Packets.Fail(20), "mine-member-requirements16");
                break;
            }
            if (admission != null && StoryEntry.Check(s, admission,
                s.PartyId == 0 ? 1 : _parties.Members(s.PartyId).Count, body[4]) is { } storyDenial)
            {
                _log.Write($"DIAG story-entry16 dungeon={trialDungeon} gate={admission.Gate} reason={storyDenial}");
                await SendAsync(stream, s, 1, 16, Packets.Fail(20), "story-requirements16");
                if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"入场 · "+ExplainStoryGate(s,admission,storyDenial));
                break;
            }
            if (admission!=null && !MeetsStoryFame(s,trialDungeon))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"story-fame16");
                if (CurrentPlayer(s) && s.PartyId==0)
                {
                    int fameNow=_store.EquippedFame(s.Selected,out bool unresolvedFame);
                    if (!unresolvedFame)
                        await ActivityFeedbackAsync(stream,s,$"入场 · 需要名望 {(StormLane.Is(trialDungeon) ? 7743 : 9885)}，当前 {fameNow}。");
                }
                break;
            }
            // Gate 42 also lists the town turn-ins 4852..4854. Only the
            // two maze quests actually select a layout for Sanctum 5111.
            SirocoQuestChain.Layout sanctumRoute=null;
            if (trialDungeon==5111 && s.SpecialRunKind==0)
            {
                if (s.Selected is not {} sanctumRow ||
                    SirocoQuestChain.ForDungeon(5111,CharStore.GetAcceptedQuests(sanctumRow),sanctumRow)
                        is not {Quest:3934 or 4851} route5111 ||
                    !QuestCatalog.RequirementsMet(sanctumRow,route5111.Quest))
                {
                    await SendAsync(stream,s,1,16,Packets.Fail(20),"story-no-sanctum-maze16");
                    break;
                }
                sanctumRoute=route5111;
            }
            // Group 104 is the CN solo ship. Do not accept the older
            // four-player map or direct selection of a hidden encounter.
            bool darkSelection=DarkDimensionCN.Selectable(trialDungeon);
            if (trialDungeon is 9651 or 100000285 ||
                (darkSelection && !AtDarkGate(s)) ||
                (!darkSelection && s.Town==79 && DarkShip(s)))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"dark-slot-denied16");
                if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,
                    !Activities.Enabled(2552) ? "冥域时空 · 活动当前未开启。" :
                    s.Selected.Level<100 || !QuestCatalog.EffectiveCompleted(s.Selected).Contains(12217u)
                        ? "冥域时空 · 请先达到 100 级并完成「仍未结束的威胁」。"
                        : "冥域时空 · 请在冥域时空专属频道单人从艾尔罗斯入口选择痕迹或庭院。");
                break;
            }
            // The event's five phases have their own room and reward rules.
            // Never treat its lobby or its temporary monsters as a normal clear.
            var destiny=trialDungeon==DestinyCN.Dungeon ? SelectDestiny(s,body[4]) : null;
            if ((trialDungeon==DestinyCN.Dungeon || s.Town==DestinyCN.Town) && destiny==null)
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"destiny-entry-denied16");
                break;
            }
            string sanctuaryReason="圣域活动状态已变更，请重新选图";
            var sanctuary=Sanctuary.Handles(trialDungeon) ? SelectSanctuary(s,trialDungeon,body[4],out sanctuaryReason) : null;
            if (Sanctuary.Handles(trialDungeon) && sanctuary==null)
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"sanctuary-entry-denied16");
                await PublishSanctuaryDoorsAsync(stream,s);
                await ActivityFeedbackAsync(stream,s,"圣域之战前兆："+sanctuaryReason);
                break;
            }
            var forestStage = ElfForest.Find(trialDungeon);
            var forest = forestStage == null ? null : await BeginForestAsync(s,forestStage,body[4]);
            if (forestStage != null && forest == null)
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"forest-entry-denied16");
                if (CurrentPlayer(s))
                {
                    await PublishForestAsync(stream,s);
                    await ActivityFeedbackAsync(stream,s,
                        "精灵之森 · 请在精灵村单人挑战已解锁的关卡，并确认活动已开启。没有扣除奖励次数。");
                }
                break;
            }
            // The prologue DGN has its own minimum (95). Quest 8720 itself
            // still requires level 100. This map does not use a compass.
            if (trialDungeon == MiangPrologue && CurrentPlayer(s) && !Activities.Enabled(2535))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"miang-story-closed16");
                await ActivityFeedbackAsync(stream,s,MiangClosedNotice);
                break;
            }
            if (trialDungeon == MiangPrologue && (!CurrentPlayer(s) || s.Selected.Level < 95))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"miang-story-level16");
                break;
            }
            if(MiangCatalog.Current.FindDungeon(trialDungeon)!=null)
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"miang-compass-required16");
                break;
            }
            OperationHope.Run hope=null;
            if(trialDungeon==CharStore.HopeDungeon)
            {
                if(!CurrentPlayer(s) || s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 ||
                   !CharStore.HopeUnlocked(s.Selected))
                {
                    await SendAsync(stream,s,1,16,Packets.Fail(20),"hope-requirements16");
                    break;
                }
                hope=OperationHope.Plan(s.Selected,Random.Shared);
            }
            bool revelation=trialDungeon==CharStore.RevelationDungeon;
            if(revelation && (!CurrentPlayer(s) || !RevelationChannel(s) || s.SpecialRunKind!=0 ||
                s.SpecialRunPartyId!=0 || _parties.Members(s.PartyId).Count>1 ||
                !CharStore.RevelationUnlocked(s.Selected)))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"revelation-denied16");
                break;
            }
            var acceleration = LevelAcceleration.Find(trialDungeon);
            if (acceleration != null && !CanEnterAcceleration(s, acceleration))
            {
                await SendAsync(stream, s, 1, 16, Packets.Fail(20), "level-acc-entry-denied16");
                if (CurrentPlayer(s) && s.Phase == "Town")
                    await ActivityFeedbackAsync(stream,s,!BladeSongOpen() ? "成长加速 · 活动当前未开启。" :
                        _store.GetBladeSong(s.Account, s.Selected.Id).CharId != s.Selected.Id ? "成长加速 · 请先在选角界面指定当前角色，限 1 至 99 级。" :
                        s.Selected.Level >= 100 ? "成长加速 · 已满级，请查看提升任务，到赛丽亚房间找教官百鬼。" :
                        !_store.GetBladeSong(s.Account, s.Selected.Id).HasAcceleration(s.Selected.Id) ?
                            (s.Selected.Level == 1 && !ModCatalog.CollectionEnabled ? "成长加速 · 请先走剧情，升到 2 级后单人回城。" :
                            "成长加速 · 请先在城镇或普通选图确认转换。") :
                        !acceleration.Levels.Contains(s.Selected.Level) ? $"成长加速 · 请重新选择适合当前 {s.Selected.Level} 级的地图。" :
                        "成长加速 · 请结束当前副本并单人进入。");
                break;
            }
            GrowthDungeons.Run growth = null;
            if (GrowthCommand.IsDungeon(trialDungeon))
            {
                growth = await EnterGrowthDungeonAsync(stream, s, trialDungeon, body[4]);
                if (growth == null) break;
            }
            if (trialDungeon is SirocoQuestChain.FirstAwakening or SirocoQuestChain.SecondAwakening
                && !SirocoQuestChain.CanEnterAwakening(trialDungeon, s.Selected, _parties.Members(s.PartyId).Count))
            {
                await SendAsync(stream, s, 1, 16, Packets.Fail(20), "awakening-entry-denied16");
                break;
            }
            // DIAG blade-song: 刃影图无特殊玩法 run, 跳过 ValidateSpecialSelection (否则 Find 命中被拒); 单人限制见下方 blade-song 分支.
            // 5346 also carries the three Last Line of Defense episode mazes.
            // StoryEntry checked gate 50, level and quest above. A raid selection
            // must still use its own admission check, payment and settlement.
            bool fiendEpisode = trialDungeon == 5346 && storyDoor?.Gate == 50 &&
                StoryEntry.At(s.Town, s.Area)?.Id == 50 && body[4] == 0 &&
                s.SpecialRunKind == 0 && s.SpecialRunPartyId == 0 && s.PartyId == 0 &&
                s.CosmoFiend == null && CurrentPlayer(s) &&
                SirocoQuestChain.ForDungeon(trialDungeon, s.AcceptedQuests, s.Selected)?.Quest is 8666 or 8667 or 8668;
            bool ordinaryPrey = AtOrdinaryPrey(s,trialDungeon);
            if(expeditionEntry==null&&destiny==null&&forest==null&&growth==null&&acceleration==null&&!BladeSongDungeons.IsBladeSongDungeon(trialDungeon)&&!fiendEpisode&&!ordinaryPrey&&!await ValidateSpecialSelectionAsync(stream,s,body))break;
            if(SiroccoChallengeDungeons.IsChallengeDungeon(System.BitConverter.ToUInt32(body,0))){if(!await ValidateSiroccoChallengeEntryAsync(stream,s,body))break;}
            await LoadElfRingAsync(s);
            bool ringStone=JewelDungeonBonus(s,trialDungeon,18);
            WatcherDungeons.Run watcher = null;
            if (WatcherDungeons.Handles(trialDungeon))
            {
                if (CurrentPlayer(s) && s.SpecialRunKind == 0)
                    watcher = WatcherDungeons.Plan(s.Selected, trialDungeon, body[4], Random.Shared, FestivalDiscount(s),Activities,ringStone);
                if (watcher == null)
                {
                    await SendAsync(stream,s,1,16,Packets.Fail(20),"watcher-entry-denied16");
                    await WatcherDeniedAsync(stream,s,trialDungeon,body[4]);
                    break;
                }
            }
            bool wisdomEntry = trialDungeon == CharStore.WisdomDungeon;
            if (wisdomEntry && (!CurrentPlayer(s) || !CharStore.CanEnterWisdom(s.Selected, body[4], FestivalDiscount(s),Activities,ringStone)))
            {
                await SendAsync(stream,s,1,16,new byte[]{0,4,0,0},"wisdom-ticket-rejected16");
                break;
            }
            var wisdomPlan = wisdomEntry ? DungeonRewards.PrepareWisdom(body[4],
                jewelBonus:JewelDungeonBonus(s,trialDungeon,14),
                epicFactor:SummerFruit.EpicFactor(s.Selected,DateTimeOffset.UtcNow)) : null;
            BloodAltar altarEntry=null;
            if (trialDungeon is 11006 or 11007)
            {
                if (!CurrentPlayer(s) || _parties.Members(s.PartyId).Count>1 ||
                    !BloodAltar.CanEnter(s,trialDungeon))
                {
                    await SendAsync(stream,s,1,16,Packets.Fail(20),"altar-denied16");
                    break;
                }
                if (await AltarLimitReachedAsync(stream,s,trialDungeon)) break;
                if (!CharStore.AltarBagReady(s.Selected,trialDungeon))
                {
                    await SendAsync(stream,s,1,16,Packets.Fail(20),"altar-bag-denied16");
                    await ActivityFeedbackAsync(stream,s,"请检查任务栏空间和锁定状态。接取阿加雷斯的诡计后若缺地狱圣杯，请放弃该任务再重接。");
                    break;
                }
                altarEntry=new BloodAltar(s.Selected.Id,trialDungeon);
            }
            SoulTournament tournament = null;
            if (lesson!=null)
            {
                if (!CurrentPlayer(s) || !BesideAisha(s) || !lesson.Practice || lesson.Wins!=0 ||
                    lesson.Rules.Dungeon!=trialDungeon || s.Selected.Id!=lesson.Character ||
                    _parties.Members(s.PartyId).Count>1 || s.SpecialRunKind!=0 ||
                    !SoulTournament.EligibleLesson(s.Selected,lesson.Quest) ||
                    CharStore.QuestRemaining(s.Selected,lesson.Quest)==0)
                {
                    await SendAsync(stream,s,1,16,Packets.Fail(20),"solo-lesson-rejected16");
                    return;
                }
                tournament=lesson;
            }
            else if (SoulTournament.PublicEvent(trialDungeon) is { } competition)
            {
                if (!CurrentPlayer(s) || _parties.Members(s.PartyId).Count > 1 ||
                    !SoulTournament.CanCompete(s,competition,body[4]))
                {
                    await SendAsync(stream,s,1,16,Packets.Fail(20),"shonan-rejected16");
                    if (CurrentPlayer(s))
                        await ActivityFeedbackAsync(stream,s,"请在素喃大会场检查参赛证明、对应门票、疲劳和背包空间。");
                    break;
                }
                tournament = new SoulTournament(competition,0,s.Selected.Id);
            }
            else if (SoulTournament.Find(trialDungeon) is { } rules)
            {
                uint step = SoulTournament.EligibleStep(s.Selected,rules);
                if (step == 0 || !CurrentPlayer(s) || _parties.Members(s.PartyId).Count > 1 ||
                    !CharStore.CanReceiveTournamentReward(s.Selected,rules))
                {
                    await SendAsync(stream,s,1,16,Packets.Fail(20),"tournament-rejected16");
                    break;
                }
                tournament = new SoulTournament(rules,step,s.Selected.Id);
            }
            var beforeDazzleDungeon=s.DungeonId;
            var beforeDazzleDifficulty=s.DungeonDifficulty;
            s.DungeonDifficulty = trialDungeon switch
            {
                _ when ruby03!=null => (byte)2,
                GraveTowerCN.Dungeon => (byte)2,
                LostLandCN.Dungeon => (byte)0,
                CharStore.HopeDungeon => (byte)2,
                CharStore.RevelationDungeon or MiangPrologue => (byte)1,
                SirocoQuestChain.FirstAwakening => (byte)0,
                SirocoQuestChain.SecondAwakening or 120 or 121 or 123 or 124 => (byte)2,
                _ when storyDoor is { FixedDifficulty: >= 0 } => checked((byte)storyDoor.FixedDifficulty),
                _ => acceleration?.Difficulty ?? body[4]
            };
			_log.Write($"DIAG dungeon-difficulty id={s.Selected?.Id} difficulty={s.DungeonDifficulty}");
			int off4 = 0;
			s.DungeonId = Wire.ReadU32(body, ref off4);

            
            if (pit!=null) s.DungeonId=pit.Dungeon;
            if (ruby03!=null) s.DungeonId=ruby03.Route.Dungeon;
            uint requestedDungeon=s.DungeonId;
            if (forest == null && destiny==null) s.DungeonId=EnlightenmentScene.Destination(s.Selected,requestedDungeon);
            // 流放者山脉: 必须先 op1816 建战役 (SpecialRunKind==7), 再按解锁链选图.
            // 黑鸦之境: 单人 (拦截未建 run 的队伍) 在这里建 run + 扣费; 已有 run 的
            // 队伍由 RouteSpecialPartyAsync 在 fan-out 前建好, 这里只校验.
            if(s.SpecialRunKind==6)s.DungeonDifficulty=4;
            if(ExileRun.IsExileDungeon(s.DungeonId)){
             if(s.SpecialRunKind!=7||s.Exile==null||!CharStore.ExilePaid(s.Selected,s.Exile)||!s.Exile.CanEnterMap(s.DungeonId,DateTimeOffset.UtcNow)){await SendAsync(stream,s,1,16,Packets.Fail(20),"exile-entry-denied16");break;}
             if(s.Exile.ActiveDungeon==0){s.Exile.ActiveDungeon=s.DungeonId;s.Exile.ActiveBattle=Guid.NewGuid();}
            }
            if(BlackCrowRun.IsBlackCrowDungeon(s.DungeonId)){
             if(s.SpecialRunKind==0){
              if(!await TryStartDirectCrowAsync(stream,s,s.DungeonId,s.DungeonDifficulty)){await SendAsync(stream,s,1,16,Packets.Fail(20),"blackcrow-entry-denied16");break;}
             }else if(s.SpecialRunKind!=11||s.BlackCrow==null||!s.BlackCrow.CanEnter(s.DungeonId)){await SendAsync(stream,s,1,16,Packets.Fail(20),"blackcrow-entry-denied16");break;}
             s.DungeonDifficulty=s.BlackCrow.Difficulty;
            }
            if(s.DungeonId!=requestedDungeon)_log.Write($"DIAG scroll-scene-route char={s.Selected?.Id} requested={requestedDungeon} actual={s.DungeonId} maze=1 map=100000443");

			// DIAG fix-exit-return: remember the town spot before entering, so
			// op42 can send the player back to the pre-entry position.
            if (priorRuby==null || s.Phase=="Town")
            {
                RememberPublicTown(s);
                s.PreDungeonTown = s.Town;
                s.PreDungeonArea = s.Area;
                s.PreDungeonX = s.X;
                s.PreDungeonY = s.Y;
                s.PreDungeonDir = s.Dir;
            }
			if (TutorialCatalog.IsTutorial(s.DungeonId) && (object)s.Selected != null && CharStore.IsTutorialFinished(s.Selected))
			{
				s.Town = 38u;
				s.Area = 1u;
				s.X = 450;
				s.Y = 234;
				s.Dir = 5;
				s.Phase = "Town";
				List<byte> list4 = new List<byte> { 1, 3 };
				Wire.PutU16(list4, (ushort)s.Selected.Id);
				await SendAsync(stream, s, 1, 16, list4.ToArray(), "ack-select-dungeon16");
				_log.Write($"DIAG op16 tutorial-finished redirect id={s.Selected.Id} -> town 38 seria-room area1 (450,234)");
				await TownBurstAsync(stream, s);
				break;
			}
            // DIAG blade-song: 专属地下城单人限制 (.dgn [limit party count] 1 / etc [party] 约束).
            var bladeLayout=BladeSongDungeons.Find(s.DungeonId);
            if(bladeLayout!=null&&_parties.Members(s.PartyId).Count>bladeLayout.LimitParty){_log.Write($"DIAG blade-song-party-rejected char={s.Selected?.Id} dungeon={s.DungeonId} members={_parties.Members(s.PartyId).Count} limit={bladeLayout.LimitParty}");await SendAsync(stream,s,1,16,Packets.Fail(20),"blade-song-party-rejected16");break;}
            if(bladeLayout!=null)_log.Write($"DIAG blade-song-enter char={s.Selected?.Id} dungeon={s.DungeonId} kind={bladeLayout.Kind} stage={bladeLayout.Stage} area={bladeLayout.Area} basis={bladeLayout.BasisLevel} rooms={bladeLayout.Rooms.Length} fatiguePerRoom={BladeSongDungeons.FatiguePerRoom(s.DungeonId)}");
			int cargoNewCapacity64 = (((object)s.Selected == null) ? 156 : CharStore.GetFatigue(s.Selected));
			int cargoNewStage64 = (((object)s.Selected == null) ? 156 : CharStore.GetFatigueLimit(s.Selected));
            string darkReason="未能保存入场，请重新选图。";
            var darkEntry=darkSelection ? await EnterDarkAsync(s,trialDungeon,why=>darkReason=why) : null;
            if (darkSelection && darkEntry==null)
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"dark-admission-denied16");
                if (CurrentPlayer(s))
                {
                    await PublishDarkWorldAsync(stream,s);
                    await ActivityFeedbackAsync(stream,s,"冥域时空 · "+darkReason);
                }
                break;
            }
            if (darkEntry!=null)
            {
                s.DungeonId=darkEntry.Run.Source.Dungeon;
                s.DungeonDifficulty=checked((byte)darkEntry.Run.Source.Difficulty);
            }
            var pitEntry=pit!=null ? await EnterAbaddonAsync(s,pit) : null;
            if(pit!=null && pitEntry==null)
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"abaddon-entry-denied16");
                await PublishAbaddonAsync(stream,s);
                break;
            }
            var neoEntry=NeoDimensionCN.Dungeon(trialDungeon) ? await EnterNeoAsync(s,trialDungeon,body) : null;
            if (neoEntry is {After:null})
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"neo-entry-denied16");
                await ActivityFeedbackAsync(stream,s,neoEntry.Reason);
                await PublishNeoAsync(stream,s);
                break;
            }
            CharStore.GriefEntry griefEntry=null;
            if(GriefTowerCN.Handles(trialDungeon))
            {
                string reason="请单人在亡者峡谷选择悲叹之塔。";
                if(AtAbaddon(s) && !IsAnyRaidChannel(s) && body[4]==0)
                    griefEntry=_store.EnterGrief(s.Selected,trialDungeon,out reason);
                if(griefEntry==null)
                {
                    s.DungeonId=0;s.DungeonDifficulty=0;
                    await SendAsync(stream,s,1,16,Packets.Fail(20),"grief-entry-denied16");
                    if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"悲叹之塔 · "+reason);
                    break;
                }
                s.DungeonId=griefEntry.Run.Start.Dungeon;
            }
            var graveEntry=trialDungeon==GraveTowerCN.Dungeon ? await EnterGraveAsync(stream,s) : null;
            if(trialDungeon==GraveTowerCN.Dungeon && graveEntry==null)
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"grave-entry16");
                await ActivityFeedbackAsync(stream,s,"本周每账号最多绑定6名角色。若仍有空位，请重新选图以保存绑定。");
                await PublishGraveAsync(stream,s);
                break;
            }
            var dazzleEntry=dazzleRequest ? await EnterDazzlementAsync(s) : null;
            if(dazzleRequest && dazzleEntry==null)
            {
                s.DungeonId=beforeDazzleDungeon;
                s.DungeonDifficulty=beforeDazzleDifficulty;
                await SendAsync(stream,s,1,16,Packets.Fail(20),"dazzlement-entry16");
                if(CurrentPlayer(s))
                {
                    await ActivityFeedbackAsync(stream,s,"眩惑之塔每天可通关一次，每周最多绑定五个角色。请确认名额或稍后重试。");
                    await PublishDazzlementAsync(stream,s);
                }
                break;
            }
            if(dazzleEntry!=null) s.DungeonId=dazzleEntry.Floor.Dungeon;
            var landEntry=trialDungeon==LostLandCN.Dungeon ? new LostLandCN.Run(s.Selected) : null;
            var entryRule=rushEntry==null && griefEntry==null && gatheringEntry==null && expeditionEntry==null && landEntry==null && graveEntry==null && dazzleEntry==null && neoEntry==null && pitEntry==null && ruby03==null && destiny==null && darkEntry==null && sanctuary==null && forest == null && growth == null && acceleration == null ? EpicQuests.DungeonEntry(s.DungeonId) : null;
            if (altarEntry!=null) entryRule=altarEntry.Entry();
            if (ordinaryPrey) entryRule=OrdinaryPrey.Entry(s.DungeonId);
            if (tournament is { PublicMatch:true }) entryRule=tournament.CompetitionEntry();
            var entryBefore=s.Selected;
            if(PlanOrdinaryEntry(s,entryBefore,entryRule,storyDoor,ringStone))break;
            var revelationId=revelation ? Guid.NewGuid() : Guid.Empty;
            bool ordinaryPrepaid=_ordinaryEntry.Value is {Preparing:false} ordinaryBatch && ordinaryBatch.Plans.ContainsKey(s);
            int? ordinaryFatigue=destiny==null && forest==null && growth==null && tournament==null && entryRule==null &&
                !StoryEntry.FreeEntry(s.DungeonId) && !TutorialCatalog.IsTutorial(s.DungeonId) &&
                (fiendEpisode || SpecialDungeons.Find(s.DungeonId)==null || BladeSongDungeons.FatiguePerRoom(s.DungeonId)>0) &&
                !ExileRun.IsExileDungeon(s.DungeonId) && !BlackCrowRun.IsBlackCrowDungeon(s.DungeonId) &&
                !AntonRaidCatalog.IsAntonRaidDungeon((int)s.DungeonId)
                ? BladeSongDungeons.IsBladeSongDungeon(s.DungeonId) ? BladeSongDungeons.FatiguePerRoom(s.DungeonId) : storyDoor?.StartCost ?? 1
                : null;
            var entryAfter=ordinaryPrepaid ? _ordinaryEntry.Value.Plans[s] : gatheringEntry!=null ? entryBefore : ruby03!=null ? _store.EnterRuby03(entryBefore,ruby03,DateTimeOffset.UtcNow,s.Phase=="Town"?null:priorRuby)
                : expeditionEntry!=null ? _store.StartExpedition(entryBefore,expeditionEntry,DateTimeOffset.UtcNow,out expeditionReason)
                : neoEntry!=null ? neoEntry.After
                : rushEntry!=null ? entryBefore
                : griefEntry!=null ? griefEntry.After
                : pitEntry!=null ? pitEntry.After
                : landEntry!=null ? _store.EnterLand(entryBefore,landEntry,FestivalDay(DateTimeOffset.UtcNow))
                : altarEntry!=null ? _store.EnterBloodAltar(entryBefore,trialDungeon,DateTimeOffset.UtcNow)
                : graveEntry!=null || dazzleEntry!=null ? entryBefore
                : darkEntry!=null ? darkEntry.After : hope!=null ? _store.EnterHope(entryBefore,hope.Token,hope.Layout.Maze,DateTimeOffset.UtcNow)
                : revelation ? _store.EnterRevelation(entryBefore,revelationId,DateTimeOffset.UtcNow)
                : watcher != null ? _store.EnterWatcher(entryBefore, watcher, s.DungeonDifficulty, FestivalDiscount(s),Activities,ringStone,
                    allowPursuit:s.PartyId==0 && WatcherRoomReady(watcher.Layout.Boss))
                : sanctuary != null ? (SanctuaryOpen(sanctuary) ? _store.EnterSanctuary(entryBefore,sanctuary,DateTimeOffset.UtcNow,out sanctuaryReason) : null)
                : acceleration != null ? _store.EnterLevelAcceleration(entryBefore, acceleration)
                : destiny!=null || growth != null || forest != null ? entryBefore : entryBefore!=null && s.Account==entryBefore.AccountId
                ? _store.PrepareQuestDungeon(entryBefore,s.DungeonId,
                    entryRule is { Difficulty: >=0 } ? entryRule.Difficulty : s.DungeonDifficulty, entryRule, Activities, FestivalDiscount(s),ringStone,ordinaryFatigue) : null;
            if(entryAfter==null){
                if(expeditionEntry!=null)
                {
                    s.DungeonId=0;
                    s.DungeonDifficulty=0;
                    await DenyExpeditionAsync(stream,s,expeditionReason);
                    break;
                }
                if(landEntry!=null)
                {
                    await SendAsync(stream,s,1,16,Packets.Fail(20),"land-entry16");
                    await PublishLandCountAsync(stream,s);
                    await ActivityFeedbackAsync(stream,s,CharStore.LandLeft(entryBefore,FestivalDay(DateTimeOffset.UtcNow))==0 ?
                        "遗忘之地 · 本角色今日次数已用完，可在城镇使用船票追加。" :
                        "遗忘之地 · 本次入场未能保存，请重新选图。");
                    break;
                }
                // A failed follow-up payment must leave the settled floor available for exit.
                if (ruby03!=null && priorRuby!=null) s.DungeonId=priorRuby.Route.Dungeon;
                await DenyRubyEntry03Async(stream,s,rubyFrom72,"quest-dungeon-requirements16");
                if (ordinaryFatigue is >0 && CurrentPlayer(s) && s.Phase=="Town")
                    await ActivityFeedbackAsync(stream,s,CharStore.GetFatigue(entryBefore)<=0 && !GmPanelRates.FreeFatigue
                        ? "疲劳值已耗尽，请恢复疲劳后再进入地下城。"
                        : "本次入场未能保存，疲劳和任务进度已保留，请重新选图。");
                if (acceleration != null && CurrentPlayer(s) && s.Phase == "Town")
                {
                    int left = CharStore.GetFatigue(s.Selected);
                    await ActivityFeedbackAsync(stream,s,left < GmPanelRates.Cost(acceleration.Fatigue)
                        ? $"成长加速 · 当前疲劳值 {left}，本图需要 {GmPanelRates.Cost(acceleration.Fatigue)}。"
                        : "成长加速 · 入场未能保存，请重新选图。");
                }
            if (watcher!=null) await WatcherDeniedAsync(stream,s,trialDungeon,body[4]);
                if (sanctuary!=null)
                    await ActivityFeedbackAsync(stream,s,"圣域之战前兆："+(sanctuaryReason.Length==0 ?
                        "活动已变更，请重新选图" : sanctuaryReason));
                break;
            }
            if(expeditionEntry!=null)
            {
                s.ExpeditionView.Get(s.Area).Consume(expeditionEntry.Pick,Environment.TickCount64);
                s.Expedition=expeditionEntry;
            }
            if(entryRule is { Difficulty: >=0 })s.DungeonDifficulty=checked((byte)entryRule.Difficulty);
            bool entryQuestsChanged=false;
            if(entryBefore!=entryAfter){
                entryQuestsChanged=!CharStore.GetAcceptedQuests(entryAfter).SequenceEqual(s.AcceptedQuests);
                ApplyTicketRow(s,entryAfter);
                // PrepareQuestDungeon already consumed these items. Publish its final slots once.
                if (griefEntry!=null || wisdomEntry || expeditionEntry!=null || watcher != null || entryRule is { Cost.Length: > 0 })
                    await SendQuestInventoryChangesAsync(stream, s, entryBefore, entryAfter);
            }
            // PrepareQuestDungeon has already charged this entry and saved it.
            // N36 must use the saved balance even when the entry has no items.
            if (ordinaryFatigue!=null || ordinaryPrepaid || rushEntry!=null || griefEntry!=null || gatheringEntry!=null || expeditionEntry!=null || landEntry!=null || graveEntry!=null || dazzleEntry!=null || neoEntry!=null || ruby03!=null || pitEntry!=null || darkEntry!=null || hope!=null || revelation || sanctuary!=null || acceleration != null || wisdomEntry || watcher != null || entryRule!=null)
            {
                cargoNewCapacity64 = CharStore.GetFatigue(entryAfter);
                cargoNewStage64 = CharStore.GetFatigueLimit(entryAfter);
            }
			s.WisdomBossMap=s.DungeonId==100000151u?OrdinaryWisdomBossMap():0u;
            var sirocoLayout=destiny==null && forest == null && growth == null && acceleration == null
                ? sanctumRoute ?? SirocoQuestChain.ForDungeon(s.DungeonId,s.AcceptedQuests,s.Selected) : null;
            if(entryRule!=null){
                // Match the committed row used by PrepareQuestDungeon, including on-entry missions.
                var admittedQuests=CharStore.GetAcceptedQuests(entryAfter);
                var mazes=entryRule.Mazes.Where(m=>m.Quest==0||admittedQuests.Contains(m.Quest)).ToArray();
                sirocoLayout=mazes[Random.Shared.Next(mazes.Length)];
            }
            if (ruby03!=null) sirocoLayout=ruby03.Route;
            if (watcher != null) sirocoLayout = watcher.Layout;
            if (sanctuary!=null) sirocoLayout=sanctuary.Layout;
            if (gatheringEntry!=null) sirocoLayout=gatheringEntry.Route;
            if (darkEntry!=null) sirocoLayout=darkEntry.Run.Route;
            s.Abaddon=pitEntry?.Run;
            s.Altar=altarEntry;
            s.Grave=graveEntry;
            s.Grief=griefEntry?.Run;
            s.SoulRush=rushEntry;
            if(s.Grief!=null) sirocoLayout=s.Grief.Route;
            s.Dazzle=dazzleEntry;
            s.Land=landEntry;
            if(landEntry!=null) sirocoLayout=landEntry.Route;
            if(expeditionEntry!=null) sirocoLayout=expeditionEntry.Layout;
            if(graveEntry!=null) sirocoLayout=GraveTowerCN.Route;
            if(dazzleEntry!=null) sirocoLayout=dazzleEntry.Route;
            s.Neo=neoEntry?.Run;
            if (s.Neo!=null) sirocoLayout=s.Neo.Layout;
            if (s.Abaddon!=null) sirocoLayout=s.Abaddon.Route;
            if (s.SpecialRunKind == 0 && sirocoLayout == null)
                sirocoLayout = KurunCN.Find(s.DungeonId) ?? StormLane.Find(s.DungeonId) ?? SelectPalaceOrMine(s);
            s.Hope=hope;
            if(ordinaryPrepaid && _ordinaryEntry.Value.Route is {} ordinaryRoute)sirocoLayout=ordinaryRoute;
            if (hope!=null) sirocoLayout=hope.Layout;
            if (revelation) sirocoLayout=Revelation.Layout;
            s.RevelationEntry=revelationId;
            s.EkernEntry=Ekern.Is(s.DungeonId) ? CharStore.EkernStamp(entryAfter) : Guid.Empty;
            s.WatcherRun = watcher;
            s.SanctuaryRun = sanctuary;
            s.Gathering=gatheringEntry;
            s.DarkRun=darkEntry?.Run;
            s.ActiveDungeonRoute=sirocoLayout;
            if (watcher!=null) PrepareWatcherGuest(s,watcher);
            s.GrowthRun=growth;
            s.ForestRun=forest;
            s.AccelerationRun=acceleration == null ? null : new LevelAcceleration.Run(entryAfter.Id, acceleration);
            s.SoulTournament=tournament;
            s.SirocoChainQuest=sirocoLayout?.Quest??0;
            s.MapId = destiny!=null ? DestinyBoard.StartMap : forest?.Stage.Start ?? acceleration?.Start ?? growth?.Path.Start.Map ?? tournament?.Rules.Map ?? (s.SpecialRunKind==6&&s.Oculus!=null?s.Oculus.EntryMap:s.SpecialRunKind==11&&s.BlackCrow!=null?(s.BlackCrow.LastMapId!=0?s.BlackCrow.LastMapId:s.BlackCrow.FirstMap):s.SpecialRunKind==12&&s.CosmoFiend!=null?s.CosmoFiend.Layout(s.DungeonId).First:sirocoLayout?.First??Packets.DungeonFirstRoom(s.DungeonId));
            var randomSirocco=s.SpecialRunKind==10 ? s.Sirocco?.PrepareRandom(s.DungeonId) : null;
            if (randomSirocco!=null) s.MapId=randomSirocco.Start.Id;
            if(rushEntry!=null) s.MapId=rushEntry.MapId;
            // DIAG delos-enter: 切斯特小镇 4 副本（德洛斯矿山/记忆之地/痛苦地下室/黑暗神殿 _0/_1/_2）
            // 的首房来自 PVF 真实 .dgn（DungeonRooms），不再回落到副本 ID 本身（100000176 曾误取洞察之眼房间数据致闪退）。
            if(s.DungeonId is 100000176u or 100000177u or 100000178u or 100000179u or 100000180u or 100000181u)_log.Write($"DIAG delos-enter id={s.Selected?.Id} dungeon={s.DungeonId} firstRoom={s.MapId} rooms={Packets.DungeonRooms(s.DungeonId).Length}");
			// fix-card-autoflip-exit: 进新图前补翻（安全网；正常流程已在 op42 补翻过）。
			await ClaimFreeCardOnExitAsync(stream,s,"exit");
			s.AutoCardDue=default;s.GroundDrops.Clear();s.WisdomLootGranted=false;s.WisdomLootPlan=wisdomPlan?.Rewards;s.WisdomRewardPlan=wisdomPlan;s.WisdomPillarInitialized=false;s.CardEquipment=0;s.PlayerDead = false; s.Kills = 0;
            s.Room = forest != null ? forest.Stage.StartRoom : expeditionEntry!=null || s.Neo!=null || s.Abaddon!=null || sirocoLayout is { Quest: > 0 }
                ? Math.Max(0,Array.FindIndex(sirocoLayout.Rooms,r=>r.Id==s.MapId)) : 0;
			s.Op43Count = 0;
			s.PickedDrops.Clear();
			s.RoomKills.Clear();
			s.KilledByMap.Clear(); s.LoadedRooms.Clear(); s.PendingRoom = null;
            s.DestroyedQuestObjects.Clear();
            s.PendingStoryObject = null;
            s.StoryCinematicQuest = 0;
            if (s.SpecialRunKind==6 && s.Oculus is {} resumedEye)
            {
                // C16 can resume a paid floor. Do not bring back previously
                // defeated actors or lose the route used by BossDefeated.
                s.OculusGridReplayDue=default;
                foreach (var group in resumedEye.Killed.GroupBy(k=>k.Map))
                    s.KilledByMap[group.Key]=group.Select(k=>k.Actor).ToHashSet();
            }
			if(s.SpecialRunKind==11&&s.BlackCrow!=null&&s.BlackCrow.SavedKills.Count>0){
				foreach(var kv in s.BlackCrow.SavedKills)s.KilledByMap[kv.Key]=new HashSet<uint>(kv.Value);
			}
			s.SettlementStarted = false;
			s.SettlementPublished = false;
            s.EntryPetSerial = PetProgress.Equipped(s.Selected)?.Serial ?? 0;
            s.MaterialRunPaid=false;
            s.PetFatiguePaid = 0;
			s.CardScrollReady = s.CardLayoutReady = s.FreeCardClaimed = s.PaidCardRevealed = false;
            if (gatheringEntry!=null) s.FreeCardClaimed=true;
            s.FreeCardIndex=s.PaidCardIndex=-1;s.CardRound=null;
            ClearPreviousCards(s);
			s.DungeonEnteredAt = ordinaryPrepaid ? _ordinaryEntry.Value.Run.Entered : DateTimeOffset.UtcNow;
            StartStormWeek(s,entryBefore);
            expeditionEntry?.Begin();
            BeginDestiny(s,destiny);
            s.KnightTrip=null;
			s.Op31Sent = false;
            s.SpecialPeerActorsInitialized=false;
            s.ThroneVisibleActors.Clear();
            s.SpecialPeerReadyMap=s.SpecialPeerPublishedMap=0;
			s.Phase = "DungeonSelect";
            BeginEventCampaign(s);
            s.WeddingEntry=WeddingMap(s) ? (s.Selected.Id,s.DungeonId,s.DungeonEnteredAt.UtcTicks) : null;
            await PublishTeamBuffsAsync(stream,s,entering:true);
            if (rubyFrom72!=null)
            {
                await SendAsync(stream,s,1,72,new byte[]{1,1,0},"ruby-next72");
                await SendAsync(stream,s,0,27,new byte[47],"ruby-next-selector27");
            }
            await SendAsync(stream,s,0,9,NativePartyInfo(s,refresh:s.PartyId!=0),"dungeon-op9");
			List<byte> list5 = new List<byte> { 1, 3 };
			Wire.PutU16(list5, (ushort)(s.Selected?.Id ?? 0));
            if(expeditionEntry!=null) await AcceptExpeditionAsync(stream,s,expeditionEntry);
            else await SendAsync(stream, s, 1, 16, list5.ToArray(), "ack-select-dungeon16");
            if(ruby03!=null) await PublishRubyFloorAsync(stream,s,ruby03);
            if(hope!=null)await RefreshHopeAsync(stream,s);
            if(s.Abaddon!=null) await PublishAbaddonAsync(stream,s);
            if(graveEntry!=null) await PublishGraveAsync(stream,s);
            if(dazzleEntry!=null) await ActivityTextAsync(stream,s,$"眩惑之塔 · 地下 {dazzleEntry.Depth} 层，击败本层所有领主后结算。");
            if(landEntry!=null) await PublishLandCountAsync(stream,s);
            if(watcher!=null) await PublishWatcherBalanceAsync(stream,s,"watcher-entry2086");
            if(watcher?.Pursuit is {} boost)
                await ActivityTextAsync(stream,s,$"{boost.Name} · 本次入场生效，剩余 {watcher.PursuitLeft} 次");
            if(revelation)await RefreshRevelationAsync(stream,s);
            if(entryQuestsChanged)
                await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"dungeon-autoquest561");
            int grouped = await SendEntryProfileAsync(stream, s);
            if (tournament != null)
            {
                await SendAsync(stream,s,0,372,tournament.Bracket(),"tournament-draw372");
                await SendAsync(stream,s,0,373,tournament.Arena(),"tournament-arena373");
                await SendAsync(stream,s,0,36,FatiguePacketFor(s),"tournament-fatigue36");
                break;
            }
			byte[] dungeonInfo28 = Packets.DungeonInfo(s.DungeonId, s.DungeonDifficulty);
            SirocoQuestChain.ApplyDungeonInfo(dungeonInfo28,sirocoLayout);
            SpecialDungeons.ApplyInfo(dungeonInfo28,s.DungeonId);
            if (randomSirocco!=null)
            {
                dungeonInfo28[8]=randomSirocco.Boss.X;
                dungeonInfo28[9]=randomSirocco.Boss.Y;
            }
            if(s.SpecialRunKind==11)s.BlackCrow?.ApplyInfo(dungeonInfo28);
            if (s.SpecialRunKind==12 && s.CosmoFiend is {} war && CosmoFiendWarRun.IsClassicRaid(s.DungeonId))
            {
                dungeonInfo28[7]=war.Maze(s.DungeonId);
                var layout12=war.Layout(s.DungeonId);
                var boss12=layout12.Rooms.Single(r=>r.Id==layout12.Boss);
                dungeonInfo28[8]=boss12.X;
                dungeonInfo28[9]=boss12.Y;
            }
            TutorialCatalog.ApplyInfo(dungeonInfo28,s.DungeonId);
            growth?.Path.ApplyInfo(dungeonInfo28);
            acceleration?.ApplyInfo(dungeonInfo28);
            forest?.Stage.ApplyInfo(dungeonInfo28);
            s.Neo?.MapInfo(dungeonInfo28);
            if(landEntry!=null) { dungeonInfo28[8]=9; dungeonInfo28[9]=0; }
            if(rushEntry!=null) { dungeonInfo28[8]=6; dungeonInfo28[9]=6; }
            if(EnlightenmentScene.IsCurrent(s))dungeonInfo28[7]=1; // PVF maze1, not the old initial cinematic.
			_log.Write($"DIAG fix-minimap-boss28 dungeon={s.DungeonId} bossX={dungeonInfo28[8]} bossY={dungeonInfo28[9]}");
			await SendAsync(stream, s, 0, 28, dungeonInfo28, "dungeon-info28");
            if(s.SpecialRunKind==11) await PublishCrowRescuesAsync(stream,s);
            if(s.DungeonId==100000151u)await SendAsync(stream,s,0,1774,new byte[]{s.WisdomRewardPlan!.NativeType,s.WisdomRewardPlan.PillarType},"wisdom-pillar-prepared1774");
			if(s.SpecialRunKind==6)await SendSpecialRunningAsync(stream,s);
            if(SpecialDungeons.Find(s.DungeonId)!=null&&!s.SpecialPeerActorsInitialized)await SendPreMap29PeersAsync(s);
            if (altarEntry!=null)
            {
                await SendAsync(stream,s,0,211,altarEntry.StartMap(),"altar-start211");
                await SendAsync(stream,s,0,36,FatiguePacketFor(s),"altar-fatigue36");
                break;
            }
            if(rushEntry!=null) await SendAsync(stream,s,0,1476,rushEntry.DungeonInfo(),"soul-rush-grid1476");
            await SendAsync(stream, s, 0, 29, RoomVisitPacket(s, destiny!=null ? DestinyStartMap(s.Selected.Level)
                : expeditionEntry!=null ? expeditionEntry.Map(s)
                : rushEntry!=null ? rushEntry.Map()
                : landEntry!=null ? landEntry.Map(s)
                : graveEntry!=null ? graveEntry.Map()
                : BladeSongDungeons.ApplyMonsterLevel(StormLane.Position(sirocoLayout, await FestivalMapAsync(s,s.MapId,null)),s.DungeonId)), "start-map29"); // DIAG blade-song: 怪物等级按 basis 改写
            if (s.IsLoopback) s.RoomLoad = new RoomLoadTiming(s, entryStart, grouped);
            if (watcher!=null) await PublishWatcherTeamAsync(stream,s);
			await SendAsync(stream, s, 0, 36, Packets.Fatigue(cargoNewStage64 - cargoNewCapacity64, cargoNewStage64), "dungeon-fatigue36");
			await SendAsync(stream, s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "dungeon-noti120");
			break;
		}
		case 37:
			if(!CurrentPlayer(s)||s.Phase is not ("DungeonSelect" or "Dungeon")||s.MapId==0||s.DungeonId==0) {
                await SendAsync(stream,s,1,37,Packets.Fail(20),"load-without-dungeon37");break;
            }
		{
            if (s.Altar!=null) { await LoadAltarAsync(stream,s); break; }
            if (s.SoulRush!=null) { await LoadSoulRushAsync(stream,s); break; }
            if (s.Grave!=null) { await LoadGraveAsync(stream,s); break; }
            if (s.Land is {} loadingLand && (!CurrentPlayer(s) || !loadingLand.Matches(s) ||
                !CharStore.HasLandEntry(s.Selected,loadingLand))) break;
            if (s.DungeonId==DestinyCN.Dungeon) { await LoadDestinyAsync(stream,s); break; }
            if (ElfForest.Find(s.DungeonId) != null)
            {
                if (s.ForestRun is not {} loading || !loading.Matches(s) || !CurrentPlayer(s) ||
                    s.Phase is not ("DungeonSelect" or "Dungeon") || s.SettlementStarted) break;
                bool firstForestLoad = s.Phase == "DungeonSelect";
                if (firstForestLoad && !loading.TryStartFirstLoad(s)) break;
                s.Phase = "Dungeon";
                await SendAsync(stream,s,1,37,Packets.Ack(),"forest-load37");
                await SendAsync(stream,s,0,30,new byte[5],"forest-ready30");
                // Initialise the native timer once for this accepted forest run.
                // Follow the existing ready path and never restart it on a later room or repeated C37.
                if (firstForestLoad && ReferenceEquals(s.ForestRun,loading) && ForestActive(s,loading))
                {
                    await PublishForestUserStateAsync(stream,s,loading);
                    await SendAsync(stream,s,0,1474,Packets.ForestTimerStart(loading.Stage),"forest-timer1474");
                }
                break;
            }
            // 迟到的加载完成包不能把已经回城的单机角色重新切入副本。
            if (s.IsLoopback && s.PartyId == 0 && s.SpecialRunKind == 0 &&
                (s.Phase is not ("DungeonSelect" or "Dungeon") || s.MapId == 0 ||
                 s.DungeonId == 0 || !CurrentPlayer(s))) break;
			if (s.Phase == "DungeonSelect" && s.MapId != 0 && s.DungeonId != 0 && CurrentPlayer(s))
            {
                _store.NoteEliteDeployment(s);
                if (s.SpecialRunKind==9 && s.Prey?.Enter(s.DungeonId,(uint)s.Selected.Id,DateTimeOffset.UtcNow)!=true) break;
                if (s.SpecialRunKind==12 && s.CosmoFiend?.Enter(s.DungeonId,(uint)s.Selected.Id,DateTimeOffset.UtcNow)!=true) break;
                if (s.SpecialRunKind==12 && CosmoFiendWarRun.IsGuideMap(s.DungeonId))
                    await SendSpecialRunningAsync(stream,s);
                s.RaidTitles?.Enter(s);
            }
			s.Phase = "Dungeon";
            if (s.PendingRoom is { } loaded && loaded.Map == s.MapId && CurrentPlayer(s))
                s.LoadedRooms[(loaded.X, loaded.Y)] = loaded.Map;
            s.PendingRoom = null;
            s.Abaddon?.Loaded(s);
            s.Land?.Load();
            s.Neo?.Loaded(s);
			if (s.Selected != null && s.SpecialRunKind == SiroccoDungeons.Kind &&
			    s.Sirocco is { } challengeRun && SiroccoDungeons.IsRaidDungeon(s.DungeonId))
			{
				if (!challengeRun.ChallengeEntries.TryGetValue(s.Selected.Id, out var visits))
					challengeRun.ChallengeEntries[s.Selected.Id] = visits = new();
				visits.Add(s.DungeonId);
			}
            NoteTeamBuffsLoaded(s);
			await SendAsync(stream, s, 1, 37, Packets.Ack(), "ack-finish-loading37");
            if (s.SpecialRunKind==8) await LoadOzmaSanityAsync(s);
            if (s.SpecialRunKind==9) await PublishFlightAsync(s,force:true);
			await SendAsync(stream, s, 0, 30, new byte[5], "finish-loading30-zeros");
            if (s.RoomLoad is { } timing)
            {
                s.RoomLoad = null;
                timing.LogReady(s, _log);
            }
			await SendAsync(stream, s, 0, 19, SkillPacketFor(s), "finish-skill19");
			await SendSwitchInventoryAsync(stream,s,"finish-1361");
			await SendAsync(stream, s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "finish-noti120");
			await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "finish-fatigue36");
			byte[] array2 = S100LogBytes.DungeonOp3.ToArray();
			array2[1] = (byte)(s.Selected.Id & 0xFF);
			array2[2] = (byte)((s.Selected.Id >> 8) & 0xFF);
			await SendAsync(stream, s, 0, 3, array2, "finish-op3");
			await SendAsync(stream, s, 0, 172, S100LogBytes.Town172.ToArray(), "finish-172");
			await SendAsync(stream, s, 0, 174, S100LogBytes.Town174.ToArray(), "finish-174");
			await SendAsync(stream, s, 0, 528, S100LogBytes.Town528.ToArray(), "finish-528");
			await SendPcRoomBuffAsync(stream,s,"finish-473",DateTimeOffset.UtcNow);
            await RefreshPrivilegeBuffAsync(stream,s);
            await SendSpecialDungeonPeersAsync(s);
            await AntonLoadedAsync(stream,s);
            if (s.SpecialRunKind==8) await KhazanLoadedAsync(stream,s);
            await CompleteNativeTutorialRoomAsync(stream,s);
            if (s.PendingStoryObject!=null) await ResumeStoryObjectAsync(stream,s);
            await RepairOnBreakAsync(stream,s,false);
            if(s.PlayerDead)await SendAsync(stream,s,0,32,PlayerLife32(s),"finish-preserve-dead32");
            if (s.Gathering is { Explained:false } enteringArena && enteringArena.Active(s) && s.Room==0)
            {
                enteringArena.Explained=true;
                await ActivityFeedbackAsync(stream,s,"再战魔界 · 每周可领奖 3 次。冒险团三队挑战需在同一个游戏日内，用同账号 3 个不同角色各通关一次。");
            }
            if(s.SpecialRunKind is 5 or 6)await SendSpecialRunningAsync(stream,s);
            if(s.SpecialRunKind==6&&s.Oculus!=null){s.OculusGridReplayMap=s.MapId;s.OculusGridReplayDue=DateTimeOffset.UtcNow.AddSeconds(1);}
            if(!s.SettlementStarted && s.SirocoChainQuest!=0 && SirocoQuestChain.ForQuest(s.SirocoChainQuest) is {} zl
               && zl.Dungeon==s.DungeonId && s.Selected!=null && s.Account==s.Selected.AccountId
               && (Packets.RoomMonsterCount(s.MapId)==0 || StoryScene.For(zl.Quest)!=null ||
                   (StoryFullClear.Required(zl.Quest) && StoryRoomCleared(s,s.MapId)))){
                await RecordStoryRoomAsync(stream,s,zl);
                if(StoryScene.For(zl.Quest)==null && SirocoQuestChain.IsEndRoom(zl,s.MapId)
                   && QuestObjects.AllowsClear(s) && StoryFullClear.CanSettle(s) &&
                      (zl.Target!=0 || CharStore.QuestRemaining(s.Selected,zl.Quest)==0)){
                    s.SettlementStarted=true;
                    await SendAsync(stream,s,0,31,new byte[1],"zero-enemy-clear31");
                }
            }
			break;
		}
		case 40:
            if(s.MiangRun is {} fallen && (!CurrentPlayer(s) || !fallen.Active(s) || s.PlayerDead))break;
            if(s.Phase=="Dungeon" && !s.SettlementStarted && s.Selected!=null && body.Length==6){
                RecordRaidDeath(s);
                s.PlayerDead=true;
                if (s.DarkRun is { Floor:0 } lostTrace) lostTrace.Fallen=true;
                s.Land?.CancelWarp();
                s.PotionReadyAt.Clear();s.RaidTitles?.Death(s);await PublishPlayerLifeAsync(s);}
            break;
        case 41:
            if (s.Grave!=null || s.ForestRun != null || s.DungeonId==DestinyCN.Dungeon)
            {
                await SendAsync(stream,s,1,41,Packets.Fail(20),"event-no-revive41");
                break;
            }
            await UseAdventureRevivalCoinAsync(stream,s,body);
            break;
        case 255:
        case 258:
        case 317:
            await HandleAltarAsync(stream,s,op,body);
            break;
        case 39:
		{
            if (remote=="local-test-tool" || s.PartyId!=0) {
                _stormEntries.Remove(s);
            }
            if (s.DungeonId==GatheringRun.Dungeon) { await DefeatGatheringAsync(stream,s,body); break; }
            if (s.Altar!=null) break; // Blood enemies report groups via C255.
            if (s.SoulRush!=null) { await DefeatSoulRushAsync(stream,s,body); break; }
            if (s.Grave!=null) { await GraveDefeatAsync(stream,s,body); break; }
            if (s.Dazzle!=null) { await DazzleDefeatAsync(stream,s,body); break; }
            if (s.Land!=null && body.Length>=4 && LostLandCN.ChestCode(BitConverter.ToUInt32(body,0)))
            {
                await LandChestAsync(stream,s,body);
                break;
            }
            if (s.Land is {} hunters && body.Length>=4 && hunters.IsHunter(BitConverter.ToUInt32(body,0)))
            {
                // Both hunter exit actions have GET OUT / NO EXP / NO DROP.
                if(CurrentPlayer(s) && hunters.Matches(s) && !QuestObjects.IsObjectReport(body))
                {
                    hunters.RemoveHunter();
                    await SendAsync(stream,s,0,38,Packets.GroundDeath(BitConverter.ToUInt16(body,0),0,[]),"land-hunter-left38");
                }
                break;
            }
            if (s.Land is {} landFight && (!CurrentPlayer(s) || body.Length<4 ||
                !landFight.CanDefeat(s,BitConverter.ToUInt32(body,0)) ||
                (BitConverter.ToUInt32(body,0)==37080)!=QuestObjects.IsObjectReport(body) ||
                !CharStore.HasLandEntry(s.Selected,landFight))) break;
            if (s.DungeonId==DestinyCN.Dungeon) { await DestinyRemovalAsync(stream,s,body); break; }
            if (ElfForest.Find(s.DungeonId) != null) { await ForestDeathAsync(stream,s,body); break; }
            if (GrowthCommand.IsDungeon(s.DungeonId) && !GrowthRoomActive(s)) break;
            if (LevelAcceleration.Find(s.DungeonId) != null && !AccelerationRoomActive(s)) break;
            if (s.SpecialRunKind==11 && (s.BlackCrow is not {} activeCrow ||
                !CurrentPlayer(s) || s.DungeonId!=activeCrow.EntryDungeon ||
                s.DungeonEnteredAt<activeCrow.StartedAt ||
                !CharStore.CrowPaid(s.Selected,activeCrow,open:true))) break;
            if(s.SpecialRunKind==6 && (s.Oculus==null || s.Oculus.Expired(DateTimeOffset.UtcNow) ||
               !CharStore.OculusPaid(s.Selected,s.Oculus,open:true) || !s.Oculus.Cells.ContainsKey(s.MapId) ||
               s.DungeonId!=s.Oculus.Rules.Dungeon))break;
            if(await HandleAwakeningTrialDeathAsync(stream,s,body))break;
            if(await HandleEnlightenmentSceneDeathAsync(stream,s,body))break;
            if(await HandleSirocoStoryDeathAsync(stream,s,body))break;
            if(await HandleStorySceneActorAsync(stream,s,body))break;
            if (HoldStoryObject(s,body)) break;
			if (s.Phase != "Dungeon" || body.Length < 4) break;
			int off16 = 0;
			uint sid = Wire.ReadU32(body, ref off16);
            if(AeternaStory.Linked(s.DungeonId)!=null &&
                (!CurrentPlayer(s) || QuestObjects.IsObjectReport(body) || s.Expedition?.CanDefeat(s,sid)!=true)) break;
            if (RubyFloor03.Managed(s.DungeonId) && !RubyDeathAllowed03(s))
            {
                if (s.SettlementStarted && sid<=ushort.MaxValue && RubyFloor03.Find(s)?.Won(s)==true &&
                    s.KilledByMap.TryGetValue(s.MapId,out var rubyDead) && rubyDead.Contains(sid))
                    await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)sid,0,[]),"ruby-death-replay38");
                break;
            }
            if (await KnightDeathAsync(stream,s,sid)) break;
            if (s.WatcherRun!=null && await WatcherGuestDeathAsync(stream,s,sid)) break;
            if (s.SoulTournament is { } tournamentRun)
            {
                if (tournamentRun.PublicMatch)
                    await HandleShonanVictoryAsync(stream,s,tournamentRun,sid,body);
                else
                    await HandleTournamentDefeatAsync(stream,s,tournamentRun,sid);
                break;
            }
            if (GriefTowerCN.Handles(s.DungeonId) && (!CurrentPlayer(s) || s.Phase!="Dungeon" ||
                s.Grief?.Matches(s)!=true || s.SettlementStarted || s.SettlementPublished ||
                body.Length<38 || body[37]!=0 || Packets.IsExtendedFriend(s.MapId,sid))) break;
            if (AbaddonCN.Is(s.DungeonId) && (!CurrentPlayer(s) || s.Abaddon?.Ready(s)!=true)) break;
            if (NeoDimensionCN.Dungeon(s.DungeonId) && (!NeoUnlocked(s) || s.Neo?.Ready(s)!=true ||
                s.SettlementStarted || s.Neo.Monster(s,sid)==0)) break;
            if (DarkDimensionCN.Selectable(s.DungeonId) && (s.DarkRun is not {} darkFight ||
                !DarkActive(s,darkFight) || s.PlayerDead || s.SettlementStarted)) break;
            if(s.MiangRun is {} miangFight && (!CurrentPlayer(s) || s.SettlementStarted || !miangFight.Active(s)))break;
            if (Ekern.Is(s.DungeonId) && await HandleEkernObjectAsync(stream,s,sid,body)) break;
            if (await HandleQuestObjectAsync(stream, s, sid, body)) break;
            if(!await GrantWisdomLootAsync(stream,s,sid))break;
            _log.Write($"DIAG death-report dungeon={s.DungeonId} map={s.MapId} actor={sid} owner={(body.Length>=6?BitConverter.ToUInt16(body,4):0)} phase={s.Phase}");
			            // Replay a death notification when the client retries; never re-award EXP or drops.
            if(sid<=ushort.MaxValue&&s.KilledByMap.TryGetValue(s.MapId,out var confirmed)&&confirmed.Contains(sid)){
              _log.Write($"DIAG death-replay38 dungeon={s.DungeonId} map={s.MapId} actor={sid}");
              await SendAsync(stream,s,0,38,new byte[]{(byte)sid,(byte)(sid>>8),0,0,0,0,255,0,0},"oculus-death-replay38");break;
            }
            // Ignore duplicate reports and actors absent from the current room.
			// A repeat must never grant another monster's experience.
			if (sid > ushort.MaxValue || (s.KilledByMap.TryGetValue(s.MapId, out var alreadyKilled) && alreadyKilled.Contains(sid)) ||
				(s.DungeonId == 7115 ? !SwordTutorialEnemy(s.Room,sid) : !TryGetRoomMonsterFor(s, (ushort)sid, out _, out _, out _)))
			{
				_log.Write($"DIAG monster-death-ignored id={s.Selected?.Id} map={s.MapId} actor={sid}");
				break;
			}
            if(s.MiangRun!=null)
            {
                if(_store.RecordMiangDefeat(s,(ushort)sid) is not {} afterMiangKill)break;
                if(afterMiangKill!=s.Selected)ApplyTicketRow(s,afterMiangKill);
            }
            if (s.SpecialRunKind==12 && !InFiendWar(s)) break;
            if (OrdinaryPrey.OnRoute(s))
            {
                if (!CurrentPlayer(s) || s.PlayerDead || s.SettlementStarted || s.SettlementPublished) break;
                if (sid<=ushort.MaxValue && TryGetRoomMonsterFor(s,(ushort)sid,out uint fixture,out _,out _) &&
                    PreyRun.IsScenery(fixture))
                {
                    await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)sid,0,Array.Empty<DungeonGroundDrop>()),"ordinary-prey-prop38");
                    break;
                }
            }
            if (s.SpecialRunKind==9)
            {
                // Death reports fan out to the whole roster, even after the first member advances the phase.
                if (!CurrentPlayer(s) || s.Prey is not {} prey || s.SettlementStarted ||
                    !prey.Inside(s.DungeonId,(uint)s.Selected.Id) ||
                    !prey.Cleared.Contains(s.DungeonId) && !prey.CanEnter(s.DungeonId,DateTimeOffset.UtcNow)) break;
                if (TryGetRoomMonsterFor(s,(ushort)sid,out uint preyCode,out _,out _) && PreyRun.IsScenery(preyCode))
                {
                    if (!s.KilledByMap.TryGetValue(s.MapId,out var props)) s.KilledByMap[s.MapId]=props=new();
                    props.Add(sid);
                    await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)sid,0,Array.Empty<DungeonGroundDrop>()),"prey-prop38");
                    break;
                }
            }
            if(s.DungeonId==CharStore.HopeDungeon &&
                (s.SettlementStarted || !CurrentPlayer(s) || s.Hope?.Active(s)!=true))break;
            if(s.DungeonId==CharStore.RevelationDungeon &&
                (s.SettlementStarted || !CurrentPlayer(s) || !Revelation.Active(s)))break;
            if (WatcherDungeons.Handles(s.DungeonId))
            {
                if (s.SettlementStarted || !CurrentPlayer(s) || !WatcherDungeons.InRoom(s)) break;
                int oldGauge=CharStore.WatcherGauge(s.Selected);
                var credited = _store.CreditWatcherKill(s.Selected, s.WatcherRun, s.MapId, (ushort)sid);
                if (credited == null) break;
                if (credited != s.Selected) ApplyTicketRow(s, credited);
                if (CharStore.WatcherGauge(credited)!=oldGauge) await PublishWatcherTeamAsync(stream,s);
            }
            if (Sanctuary.Handles(s.DungeonId) && (s.SanctuaryRun is not {} holyRun ||
                !CurrentPlayer(s) || !holyRun.Active(s) || !SanctuaryOpen(holyRun) ||
                s.PlayerDead || s.SettlementStarted)) break;
            // RescueApcTrigger.mob -> rescueapc.act: GET OUT, NO EXP/DROP/GOLD.
            // Retain the room's removal record only. A rescue is not a kill.
            bool crowRescueExit=s.SpecialRunKind==11 && s.BlackCrow is {} rescueRun &&
                rescueRun.EntryDungeon==s.DungeonId &&
                TryGetRoomMonsterFor(s,(ushort)sid,out var rescueCode,out _,out _) && rescueRun.IsRescueTrigger(rescueCode);
            bool sceneRemoval=crowRescueExit || StoryBoss.NoReward(s,sid) ||
                (s.Land!=null && LostLandCN.Team(s.MapId,sid)==0) ||
                ((s.DarkRun!=null || s.SanctuaryRun!=null || KurunCN.Is(s.DungeonId)) && Packets.IsExtendedFriend(s.MapId,sid)) ||
                (s.ActiveDungeonRoute is { Quest: > 0 } storyRoute && storyRoute.Quest == s.SirocoChainQuest &&
                 storyRoute.Dungeon == s.DungeonId && Packets.IsExtendedFriend(s.MapId,sid));
            if (s.DungeonId==PreyStoryTower.Dungeon &&
                !await AllowTowerRemovalAsync(stream,s,sid,body)) break;
            DungeonGroundDrop conquestDrop=null;
            if(SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId))
            {
                if(sceneRemoval || !CurrentPlayer(s) ||
                    _store.ReserveConquestGround(s,(ushort)sid,DateTimeOffset.UtcNow,out conquestDrop) is not {} marked) break;
                if(marked!=s.Selected)ApplyTicketRow(s,marked);
            }
            if(!sceneRemoval)
            {
                s.Kills++;
                MarkEventCampaignDefeat(s,sid);
            }
			// DIAG fix-kill-exp-formula: per-kill EXP from the S100 formula
			// (Packets.MonsterKillExp: monsterexp.tbl[monsterLevel] x dungeon
			// mult x difficulty 1.3 x LevelPenalty). Special-passive objects
			// (Cyclops 56716 elevator) and the treasure object (56718) give 0.
			// Lv.100 in dungeon 53 (Lv.50, normal) = 2850 x 1.0 x 1.3 x 0.05 = 185.
			ulong killExp = 46uL;
			if (TryGetRoomMonsterFor(s, (ushort)sid, out uint monCode, out byte monLevel, out byte monSpecial))
			{
				if (monSpecial == 1 || monCode == 56718u)
				{
					killExp = 0;
				}
				else
				{
					killExp = Packets.MonsterKillExp(monLevel, s.Selected?.Level ?? 1, 1.0, s.DungeonDifficulty);
					if (killExp > 0) killExp = (uint)Math.Min(uint.MaxValue, (ulong)killExp * 2uL);
					// DIAG blade-song: 击杀经验走 etc 修正表 (basis 等级 + exp bonus/penalty).
					if(BladeSongDungeons.IsBladeSongDungeon(s.DungeonId)&&monSpecial!=1&&monCode!=56718u){killExp=Packets.BladeKillExp(BladeSongDungeons.BasisLevel(s.DungeonId),s.Selected?.Level??1,s.DungeonDifficulty);_log.Write($"DIAG blade-song-kill-exp char={s.Selected?.Id} dungeon={s.DungeonId} basis={BladeSongDungeons.BasisLevel(s.DungeonId)} charLevel={s.Selected?.Level} killExp={killExp}");}
				}
			}
            if(!sceneRemoval && s.Selected!=null && !Packets.IsExtendedFriend(s.MapId,sid) && TryGetRoomMonsterFor(s,(ushort)sid,out var dropMonster,out _,out _)) {
                _store.AdventureMonsterDefeated(s.Selected,s.DungeonId,dropMonster);
                // 7007 仅记本局当前房间首次死亡的敌人。被动物件和宝箱不算。
                if (s.SpecialRunKind==CosmoFiendWarRun.Kind && dropMonster is not (0 or 56718) &&
                    monSpecial!=1 && _store.RecordFiendTitleKill(s) is {} fiendTitleRow)
                {
                    ApplyTicketRow(s,fiendTitleRow);
                    if(s.AcceptedQuests.Contains(7007u))
                        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"fiend-title-kill561");
                }
                var placement=RoomMonstersFor(s).FirstOrDefault(m=>m.Item1==sid);
                int targetKind=placement.Item4==5?2:1;
                var drops=_store.GrantQuestCollections(s.Selected,s.DungeonId,s.DungeonDifficulty,dropMonster,targetKind);
                if(drops.Row!=null && drops.Updates.Count>0) {
                    ApplyTicketRow(s,drops.Row);
                    foreach(var change in drops.Updates)await SendAsync(stream,s,0,14,Packets.UpdateItem14(change.Slot,change.Item,change.Count),"quest-collection-drop14");
                    await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"quest-collection-drop561");
                }
                var ehunt=_store.RecordEpicHuntKill(s.Selected,s.DungeonId,dropMonster,s.DungeonDifficulty,targetKind,
                    Packets.RoomBossPlacement(s.MapId,placement.Item1,dropMonster,placement.Item4));
                if ((s.SanctuaryRun!=null || s.Expedition!=null) && ehunt.Changed && ehunt.Row==null) break;
                if(ehunt.Changed && ehunt.Row!=null) {
                    ApplyTicketRow(s,ehunt.Row);
                    foreach (uint step in s.AcceptedQuests.Where(id => id is 3472 or 3687 or 3767).ToArray())
                        await FinishStoryEventAsync(stream,s,step);
                    await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"epic-hunt-kill561");
                }
            }
			if (s.AccelerationRun != null || s.DungeonId == CharStore.RevelationDungeon || StoryEntry.NoCombatExp(s.DungeonId) || sceneRemoval || Packets.IsExtendedFriend(s.MapId,sid)) killExp = 0;
			if (killExp>0 && monCode!=0 && OpalExp(s)) killExp=OpalExpAmount(killExp,true);
			if (killExp>0 && s.Selected is {Level:<100} monsterOwner && monCode!=0)
                killExp=_store.GrowthContractExp(monsterOwner,(uint)killExp,quest:false);
            ulong maxLevelKill = s.Selected?.Level >= 100 ? killExp : 0;
			if (s.Selected?.Level >= 100) killExp = 0;
			ushort noti = 0;
			byte clearCtr = 0;
			if (s.DungeonId == 7115)
			{
				switch (sid)
				{
				case 412u:
					noti = 415;
					clearCtr = 1;
					break;
				case 416u:
					noti = 421;
					clearCtr = 2;
					break;
				}
			}
			// DIAG fix-elevator53: Cyclops (actor 402) in dungeon 53 start room 16408
			// is the elevator FinalActor. On its death, send noti 254 [0,1]
			// (ELEVATOR_CLEAR_TIME_CHECK) so the room clears and op45 MOVE_MAP works.
			if (s.DungeonId == 53 && s.MapId == 16408 && sid == 402)
			{
				await SendAsync(stream, s, 0, 254, new byte[2] { 0, 1 }, "elevator-clear254");
				_log.Write($"DIAG fix-elevator53 id={s.Selected?.Id} cyclops-dead actor=402 noti254");
			}
            // 仅当前战斗中通过本房间首次死亡校验的敌人参与，不含场景退场、宝箱和被动物件。
            bool modEnemy=!sceneRemoval && !s.SettlementStarted && !s.SettlementPublished &&
                !QuestObjects.IsObjectReport(body) && !(AwakeningTrial.DeathFrame(body) && body[68+14*body[30]]==7) &&
                (s.DungeonId==7115 || (monCode is not (0 or 56718) && monSpecial!=1 && !Packets.IsExtendedFriend(s.MapId,sid)));
			// Publish Oculus state before N38 invokes native death/UI observers.
            // All viewers must read the new defeated flag during that callback.
            if(s.SpecialRunKind==6&&s.Oculus!=null){
             if(!s.KilledByMap.TryGetValue(s.MapId,out var oculusDead))s.KilledByMap[s.MapId]=oculusDead=new HashSet<uint>();
             oculusDead.Add(sid);await RecordOculusDeathAsync(s,sid);
            }
            if(!sceneRemoval && s.SpecialRunKind==11 && s.BlackCrow is {} crow &&
               TryGetRoomMonsterFor(s,(ushort)sid,out var crowCode,out _,out _))
                await RecordCrowDefeatAsync(s,crow,(ushort)sid,crowCode);
            if (crowRescueExit)
                await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)sid,0,
                    Array.Empty<DungeonGroundDrop>()),"blackcrow-rescue-exit38");
            else if (s.Neo!=null)
                await SendAsync(stream,s,0,38,EnemyGround(s,modEnemy,(ushort)sid,0,
                    sceneRemoval ? Array.Empty<DungeonGroundDrop>() : NeoLoot(s,sid)),"neo-ground38");
            else if (s.SanctuaryRun!=null)
                await SendAsync(stream,s,0,38,EnemyGround(s,modEnemy,(ushort)sid,0,
                    sceneRemoval ? Array.Empty<DungeonGroundDrop>() : SanctuaryGround(s,(ushort)sid)),"sanctuary-ground38");
            else if (RubyFloor03.Managed(s.DungeonId))
                await SendAsync(stream,s,0,38,EnemyGround(s,modEnemy,(ushort)sid,0,RollRubyStone03(s,(ushort)sid)),"ruby-ground38");
            else if (WatcherDungeons.Handles(s.DungeonId))
                await SendAsync(stream,s,0,38,EnemyGround(s,modEnemy,(ushort)sid,0,WatcherDungeons.GroundDrops(s,(ushort)sid)),"watcher-ground38");
            else if (s.AccelerationRun != null || s.DungeonId==CharStore.RevelationDungeon)
                await SendAsync(stream,s,0,38,EnemyGround(s,modEnemy,(ushort)sid,0,Array.Empty<DungeonGroundDrop>()),"level-acc-ground38");
            else if (s.GrowthRun != null)
            {
                var loot = RollGrowthDrops(s, (ushort)sid);
                await SendAsync(stream,s,0,38,EnemyGround(s,modEnemy,(ushort)sid,0,loot),"growth-ground38");
            }
            else if(SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId))
            {
                var conquestLoot=new List<DungeonGroundDrop>();
                if(conquestDrop!=null)
                {
                    s.GroundDrops[conquestDrop.Key]=conquestDrop;
                    conquestLoot.Add(conquestDrop);
                }
                conquestLoot.AddRange(await RollDustAsync(s,(ushort)sid));
                await SendAsync(stream,s,0,38,EnemyGround(s,modEnemy,(ushort)sid,0,conquestLoot),"conquest-ground38");
            }
            else if(await SendEvildomBossDropsAsync(stream,s,(ushort)sid,modEnemy)){}
            else if(await SendExileBossDropsAsync(stream,s,(ushort)sid,modEnemy)){}
            else if(await SendBlackCrowBossDropsAsync(stream,s,(ushort)sid,modEnemy)){}
            else if(await SendStormMaterialsDeathAsync(stream,s,(ushort)sid,modEnemy)){}
            else if(await HandleMiangMonsterDropsAsync(stream,s,(ushort)sid,modEnemy)){}
            else if (noti != 0)
			{
				await SendAsync(stream, s, 0, 38, S100LogBytes.Op38_Clear170((ushort)sid, noti, clearCtr, (byte)s.Selected.Id), "die-monster38-clear170");
                if (modEnemy) await DirectModDropsAsync(stream,s,sid);
				_log.Write($"DIAG op38 clear170 actor={sid} echo={noti} ctr={clearCtr} id={s.Selected.Id}");
			}
			else
			{
				var loot = sceneRemoval ? new List<DungeonGroundDrop>() :
                    s.Expedition!=null ? ExpeditionGround(s,(ushort)sid) :
                    s.Land!=null ? LandGround(s,(ushort)sid) : RollStoryDrops(s, (ushort)sid);
                if (!sceneRemoval && loot.Count<byte.MaxValue && s.SpecialRunKind==0 &&
                    s.MiangRun==null && s.SiroccoChallenge==null &&
                    RoomMonstersFor(s).Any(m=>m.Item1==sid && m.Item4!=5))
                    loot.AddRange(await BrokenJarDrop03Async(s,(ushort)sid));
                if (!sceneRemoval && loot.Count<byte.MaxValue)
                    loot.AddRange(await RollDustAsync(s,(ushort)sid));
				await SendAsync(stream, s, 0, 38, EnemyGround(s,modEnemy,(ushort)sid, 0, loot),
					loot.Count == 0 ? "die-monster38" : "story-ground38");
			}
			int num59 = s.Selected?.Level ?? 1;
			int previous39 = num59;
			ulong advExpb = (ulong)s.Kills * killExp;
			if ((object)s.Selected != null)
			{
				int level3 = s.Selected.Level;
                if (s.AccelerationRun != null || sceneRemoval) advExpb = CharStore.GetExp(s.Selected);
				else if (level3 >= 100)
				{
					_store.CreditMaxLevelAdventure(s.Selected, maxLevelKill);
					advExpb = CharStore.GetExp(s.Selected);
				}
				else (num59, advExpb) = _store.AddExp(s.Account, s.Selected.Id, killExp);
				if (num59 != level3)
				{
					_log.Write($"DIAG exp-levelup id={s.Selected.Id} level={level3}->{num59} totalExp={advExpb} sp={AvailableSp(s, num59)}");
				}
				// Keep the persisted snapshot after EXP writes so subsequent quest/item
                // compare-and-swap commits do not use stale StateJson.
                s.Selected = _store.FindCharacter(s.Selected.Id) ?? (s.Selected with { Level = num59 });
				int num60 = s.Roster.FindIndex((CharRow c) => c.Id == s.Selected.Id);
				if (num60 >= 0)
				{
					s.Roster[num60] = s.Selected;
				}

			}
			await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)num59, advExpb, (ushort)AvailableSp(s, num59)), "exp37");
			if (num59 > previous39) await SendLevelUpSkillsAsync(stream, s);
			// Character progress uses 37. The account projection after dispatch
			// independently sends a length-prefixed adventure block on 1337.
			_log.Write($"DIAG op39 fix-kill-exp-1337 id={s.Selected.Id} killExp={killExp} totalExp={advExpb}");
			s.RoomKills.Add(sid);
			// DIAG fix-cleared-room: remember this actor as dead in this room.
			if (!s.KilledByMap.TryGetValue(s.MapId, out HashSet<uint>? killedInRoom))
			{
				killedInRoom = new HashSet<uint>();
				s.KilledByMap[s.MapId] = killedInRoom;
			}
			if(killedInRoom.Add(sid) && killedInRoom.Count==1 && !sceneRemoval)
                await CombatWearAsync(stream,s);
            if(!sceneRemoval) s.Expedition?.Defeated(s);
            s.Abaddon?.NoteKill(s,sid);
            if (!sceneRemoval) s.Neo?.Defeat(s,sid);
            if(s.Abaddon is {Source.Deep:false, Depth:>0} stepPit && stepPit.Depth>stepPit.Persisted &&
                stepPit.Elapsed==0 && !await FinishAbaddonAsync(stream,s,false))
                await ActivityFeedbackAsync(stream,s,"无相冥渊 · 本层奖励暂未保存，换房或回城时重试。");
            if(!sceneRemoval && s.SpecialRunKind==11) await CompleteCrowRescueAsync(s);
            if(!sceneRemoval && s.SpecialRunKind==8) KhazanJewelDefeat(s,sid);
            if(!sceneRemoval)await RecordEventDefeatAsync(stream,s,sid);
            if(s.Land is {} activeLand)
            {
                if(!sceneRemoval) activeLand.NoteKill(sid);
                break;
            }
            await CompleteNativeTutorialRoomAsync(stream,s);
			if (!s.Op31Sent && s.DungeonId == 7115 && s.Room == 3 && Enumerable.Range(416,5).All(n=>killedInRoom.Contains((uint)n)))
			{
				s.Op31Sent = true;
				_log.Write($"DIAG op31 dungeon-clear room4 kills={s.RoomKills.Count}");
				await SendAsync(stream, s, 0, 31, new byte[1], "dungeon-clear31");
			}
			// DIAG fix-boss-clear: boss room fully cleared -> noti 31 opens the
			// dungeon-clear (settlement) screen. S100 sends ENABLE_CLEAR_DUNGEON
			// (noti 31, 1-byte body) when RoomCleared && BossRoom.
            var storyLayout = s.ActiveDungeonRoute?.Dungeon==s.DungeonId ? s.ActiveDungeonRoute : null;
            if (storyLayout is { Quest: > 0 }) await RecordStoryRoomAsync(stream,s,storyLayout);
			if (!s.SettlementStarted && s.DungeonId != 7115 && (s.MiangRun!=null
                ? s.MiangRun.Won(s)
                : RubyFloor03.Managed(s.DungeonId) ? RubyFloor03.Find(s)?.Won(s)==true
                : AbaddonCN.Is(s.DungeonId) ? s.Abaddon?.Won(s)==true
                : s.Expedition!=null ? s.Expedition.Won(s)
                : NeoDimensionCN.Dungeon(s.DungeonId) ? s.Neo?.Won(s)==true
                : s.DarkRun!=null ? s.DarkRun.Won(s)
                : s.SanctuaryRun!=null ? s.SanctuaryRun.Won(s)
                : s.DungeonId==CharStore.HopeDungeon
                ? s.Hope?.Won(s)==true
                : storyLayout != null
                ? StoryScene.For(storyLayout.Quest)==null && SirocoQuestChain.IsEndRoom(storyLayout,s.MapId)
                    && QuestObjects.AllowsClear(s) && StoryFullClear.CanSettle(s)
                    && (storyLayout.Quest!=3146 || EpicQuests.QuestClearReady(s.Selected,3146))
                                : s.SpecialRunKind==12 ? FiendWarBossDefeated(s)
                : s.SpecialRunKind==6 ? s.Oculus?.BossDefeated(s)==true
                : s.SpecialRunKind==11 ? BlackCrowRun.BossDefeated(s)
                : SiroccoRandom.Current(s) is {} randomFloor ? randomFloor.Boss.Id==s.MapId
                : s.SpecialRunKind is 5 or 7 or 8 or 9 or 10 ? SpecialDungeons.Find(s.DungeonId)?.Boss==s.MapId
                : Packets.IsBossRoom(s.MapId) || BladeSongDungeons.IsBossRoom(s.DungeonId,s.MapId)))
			{
				int roomCount=(s.Expedition!=null || s.MiangRun!=null || RubyFloor03.Managed(s.DungeonId) ||
                    SiroccoRandom.Current(s)!=null) ? RoomMonstersFor(s).Length : Packets.RoomMonsterCount(s.MapId);
                if (roomCount > 0 && (RubyFloor03.Managed(s.DungeonId) ? RubyFloor03.Find(s)?.Won(s)==true :
                    s.MiangRun!=null ? s.MiangRun.Won(s) :
                    s.Expedition!=null ? s.Expedition.Won(s) :
                    s.Neo!=null ? s.Neo.Won(s) :
                    s.SanctuaryRun!=null ? s.SanctuaryRun.Won(s) :
                    s.SpecialRunKind==9 || OrdinaryPrey.OnRoute(s) ? PreyBossDefeated(s) :
                    s.SpecialRunKind==8 && IsOzmaMechanismRoom(s) ? OzmaMechanismDefeated(s,killedInRoom) :
                    SiroccoRandom.Current(s)!=null ? RoomClearedFor(s) :
                    Ekern.Is(s.DungeonId) ? Ekern.Won(s) :
                    storyLayout is { Quest: > 0 } ? StoryRoomCleared(s,s.MapId) :
                    Packets.ClearedEnemyCount(s.MapId,killedInRoom) >= roomCount) &&
                    (s.GrowthRun == null || GrowthBossDefeated(s)) &&
                    (s.DungeonId!=CharStore.RevelationDungeon || Revelation.Won(s)) &&
                    (s.AccelerationRun == null || AccelerationBossDefeated(s)) &&
                    !DeferWatcherGuestClear(s))
				{
                    // Quest 12384 is finalized only by its 12903 scene.
                    uint wisdomQuest=(s.DungeonId,s.MapId) switch
                    {
                        (100000195,100000482) => 12174,
                        (100000197,100000656) => 12176,
                        (100000163,100000301) => 6226,
                        (100000164,100000306) => 6227,
                        (100000165,100000311) => 6228,
                        (100000196,100000548) => 12171,
                        (MiangPrologue,MiangPrologueBoss) => 8720,
                        _ => 0
                    };
                    if(wisdomQuest!=0&&s.Selected!=null&&s.Account==s.Selected.AccountId&&s.AcceptedQuests.Contains(wisdomQuest)) {
                        var ready=_store.SetWisdomReady(s.Selected,wisdomQuest,true);
                        if(ready==null)break;
                        ApplyTicketRow(s,ready);
                        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,ready),"wisdom-clear561");
                    }
                    s.SettlementStarted = true;
                    if (RubyFloor03.Managed(s.DungeonId) && !SaveRubyClear03(s))
                        _log.Write($"ruby-save-deferred char={s.Selected?.Id} dungeon={s.DungeonId}");
                    if(s.MiangRun!=null)s.MiangRun.Cleared=true;
                    if(s.SpecialRunKind is 6 or 11)ReserveCompletedStage(s);
                    if(s.DungeonId==CharStore.HopeDungeon && !SaveHopeCard(s))
                        _log.Write($"DIAG hope-save-deferred id={s.Selected?.Id}");
                    if(s.DungeonId==CharStore.RevelationDungeon)
                        await SaveRevelationAsync(stream,s); // C46 retries the same receipt on a failed commit.
                    await ReviveClearedPartyAsync(s);
                    await MarkEvildomClearAsync(s);
                    await MarkOzmaClearAsync(s);
                    await MarkPreyClearAsync(s);
                    await MarkCosmoFiendClearAsync(s);
                    await MarkSiroccoClearAsync(s);
                    await MarkExileClearAsync(s);
                    _log.Write($"DIAG fix-boss-clear id={s.Selected?.Id} dungeon={s.DungeonId} mapId={s.MapId} kills={killedInRoom.Count}/{roomCount} noti31");
                    if(s.Expedition?.ShowTalin(s)==true)
                        await SendAsync(stream,s,0,279,BitConverter.GetBytes(400001170),"ilrustrea-talin279");
					await SendAsync(stream, s, 0, 31, new byte[1], "boss-clear31");
                    // [result board] 0. The last kill is sufficient even when
                    // the client selects the next linked floor without C46.
                    if (RubyFloor03.Managed(s.DungeonId) && !s.SettlementPublished)
                        await DispatchCoreAsync(stream,s,remote,46,Array.Empty<byte>());
				}
			}
			break;
		}
		case 45:
		{
            if(!CurrentPlayer(s)||s.Phase!="Dungeon"||s.DungeonId==0||s.MapId==0)
            {
                await SendAsync(stream,s,1,45,Packets.Fail(20),"room-without-active-dungeon45");
                break;
            }
            // The third-awakening scene changes layers at the same grid
            // coordinate. Its own battle gate must run before the ordinary
            // same-cell replay check, which would otherwise swallow C45.
            if(await HandleAwakeningTrialMoveAsync(stream,s,body))break;
            if(s.ActiveDungeonRoute==null && body.Length>=2 && OrdinaryPartySelection(s,s.DungeonId))
            {
                var target=OrdinaryRoomAt(s,body[0],body[1]);
                if(target.MapId==s.MapId && target.Index==s.Room)
                {await SendAsync(stream,s,1,45,Packets.Ack(),"ordinary-solo-room-replay45");break;}
                if(s.SettlementStarted || s.PlayerDead || target.Index<0 || !RoomClearedFor(s) ||
                    !OrdinaryAdjacent(s,body[0],body[1]))
                {await SendAsync(stream,s,1,45,Packets.Fail(20),"ordinary-solo-room-denied45");break;}
            }
            if (s.Altar!=null) { await MoveAltarAsync(stream,s,body); break; }
            if (s.SoulRush!=null) { await MoveSoulRushAsync(stream,s,body); break; }
            if (s.Grave!=null) { await MoveGraveAsync(stream,s,body); break; }
            if (s.Land!=null) { await MoveLandAsync(stream,s,body); break; }
            if (s.DungeonId==DestinyCN.Dungeon) break; // one BB room, native grid transitions
            if (ElfForest.Find(s.DungeonId) != null) { await MoveForestAsync(stream,s,body); break; }
            if (s.SoulTournament != null) break;
            if(await HandleMiangRoomMoveAsync(stream,s,body))break;
            if (OrdinaryPrey.OnRoute(s) && !OrdinaryPrey.CanMove(s,body))
            {
                await SendAsync(stream,s,1,45,Packets.Fail(20),"ordinary-prey-denied45");
                break;
            }
            if(await HandleSirocoChainMoveAsync(stream,s,body))break;
            if(await HandleWisdomMoveAsync(stream,s,body))break;
            if(await HandleExtendedQuestMoveAsync(stream,s,body))break;
			if (body.Length < 2)
			{
				_log.Write($"DIAG next-room45 DROP id={s.Selected?.Id} dungeon={s.DungeonId} bodyLen={body.Length} (<2)");
				break;
			}
			byte b2 = body[0];
			byte b3 = body[1];
            if (SiroccoRandom.Current(s) is {} randomMove &&
                (!randomMove.CanMove(s,b2,b3) || !RoomClearedFor(s)))
            {
                await SendAsync(stream,s,1,45,Packets.Fail(20),"sirocco-room-denied45");
                break;
            }
            if(s.SpecialRunKind==6)
            {
                var targetEye=SpecialRoomAt(s,b2,b3).MapId;
                if(!CanMoveOculus(s,targetEye))
                {
                    await SendAsync(stream,s,1,45,Packets.Fail(20),"oculus-room-denied45");
                    break;
                }
                s.Oculus.CurrentFloor=s.Oculus.Floor(targetEye);
            }
            if (s.SpecialRunKind==11 && !CanMoveBlackCrow(s,b2,b3))
            {
                await SendAsync(stream,s,1,45,Packets.Fail(20),"blackcrow-room-denied45");
                break;
            }
            if (s.SpecialRunKind==12 && !CanMoveFiendWar(s,b2,b3))
            {
                await SendAsync(stream,s,1,45,Packets.Fail(20),"fiendwar-room-denied45");
                break;
            }
            if (s.SpecialRunKind==9 && !CanMovePrey(s,b2,b3))
            {
                await SendAsync(stream,s,1,45,Packets.Fail(20),"prey-room-denied45");
                break;
            }
			byte[] room29;
			if (s.DungeonId == 7115)
			{
				room29 = b2 switch
				{
					1 => S100LogBytes.DungeonRoom2_Op29, 
					2 => S100LogBytes.DungeonRoom3_Op29, 
					3 => S100LogBytes.DungeonRoom4_Op29, 
					_ => null, 
				};
				if (room29 == null)
				{
					_log.Write($"DIAG next-room45 DROP id={s.Selected?.Id} dungeon=7115 tx={b2} ty={b3} (no room)");
					break;
				}
				s.Room = b2;
                s.MapId = 53127u + b2;
			}
			else
			{
				var (num62, num63) = s.AccelerationRun != null ? AccelerationRoomTarget(s, b2, b3)
                    : GrowthCommand.IsDungeon(s.DungeonId)
                    ? GrowthRoomTarget(s,b2,b3) : SpecialRoomAt(s, b2, b3);

				if (num63 < 0)
				{
                    if (s.GrowthRun != null || s.AccelerationRun != null)
                        await SendAsync(stream,s,1,45,Packets.Fail(20),"growth-room-denied45");
					_log.Write($"DIAG next-room45 DROP id={s.Selected?.Id} dungeon={s.DungeonId} tx={b2} ty={b3} (no room at coords)");
					break;
				}
                if (s.DungeonId is (100000195 or 100000618) && !CanMoveEpisodeSurface(s,num62))
                {
                    await SendAsync(stream,s,1,45,Packets.Fail(20),"episode-path-denied45");
                    break;
                }
                if (s.SpecialRunKind==11 && s.BlackCrow is {} dailyCrow && BlackCrowRun.IsDailyDungeon(s.DungeonId))
                {
                    var visit=_store.VisitBlackCrowRoom(s.Selected,dailyCrow,num63);
                    if (visit==null)
                    {
                        await SendAsync(stream,s,1,45,Packets.Fail(20),"blackcrow-room-payment-denied45");
                        break;
                    }
                    s.Selected=visit;
                }
				if(s.DungeonId==100000151u&&b2==1&&b3==0&&Packets.IsWisdomBossMap(s.WisdomBossMap))num62=s.WisdomBossMap;
                s.MapId = num62;
				s.Room = num63;
				// DIAG fix-cleared-room: omit monsters already killed in this room.
				s.KilledByMap.TryGetValue(num62, out HashSet<uint>? killedForRoom);
				if (killedForRoom != null && killedForRoom.Count > 0)
				{
					_log.Write($"DIAG fix-cleared-room id={s.Selected?.Id} mapId={num62} excluded={killedForRoom.Count}");
				}
				room29 = await FestivalMapAsync(s,num62,killedForRoom,s.DungeonId==100000151u?s.WisdomRewardPlan?.NativeType??(byte)0:(byte)0);
                // Keep KilledByMap keyed by the original resource on a revisit.
                // N29 must send the actual destination, not its first occurrence.
                if (num62!=0 && Packets.ReusedOrdinaryCell(s.DungeonId,b2,b3)==num62)
                {
                    room29[0]=b2;
                    room29[1]=b3;
                }
				_log.Write($"DIAG next-room45 id={s.Selected?.Id} dungeon={s.DungeonId} tx={b2} ty={b3} roomIdx={num63} mapId={num62}");
                // DIAG blade-song: 每房间1疲劳, 切房扣1点并刷新 Selected (下方 fatigue36 才准).
                if(BladeSongDungeons.FatiguePerRoom(s.DungeonId)>0&&s.Selected!=null&&s.Account!=null){var bladeFatigue=_store.ChargeFatigue(s.Account,s.Selected.Id,BladeSongDungeons.FatiguePerRoom(s.DungeonId));var bladeRefreshed=_store.ListCharacters(s.Account).FirstOrDefault((CharRow c)=>c.Id==s.Selected.Id);if(bladeRefreshed!=null){s.Selected=bladeRefreshed;int bladeRi=s.Roster.FindIndex((CharRow c)=>c.Id==bladeRefreshed.Id);if(bladeRi>=0)s.Roster[bladeRi]=bladeRefreshed;}_log.Write($"DIAG blade-song-room-fatigue char={s.Selected.Id} dungeon={s.DungeonId} map={s.MapId} remaining={bladeFatigue.Remaining} used={bladeFatigue.Used}");}
                room29=BladeSongDungeons.ApplyMonsterLevel(room29,s.DungeonId); // DIAG blade-song: 怪物等级按 basis 改写
			}
			s.RoomKills.Clear();
            s.SpecialPeerReadyMap=s.SpecialPeerPublishedMap=0;
			await SendAsync(stream, s, 1, 45, new byte[1] { 1 }, "ack-next-room45");
			if(s.DungeonId==100000151u&&Packets.IsWisdomBossMap(s.MapId)&&!s.WisdomPillarInitialized&&s.WisdomRewardPlan!=null){
                await SendAsync(stream,s,0,1774,new byte[]{s.WisdomRewardPlan.NativeType,s.WisdomRewardPlan.PillarType},"wisdom-pillar-room1774");s.WisdomPillarInitialized=true;
            }
            if(s.SpecialRunKind==6||(s.SpecialRunKind==11&&s.BlackCrow!=null))await SendSpecialRunningAsync(stream,s);
            if(s.SpecialRunKind==11 && s.BlackCrow is {} crowRoom &&
                crowRoom.EntryDungeon is BlackCrowRun.Weekly or BlackCrowRun.Solo &&
                (BlackCrowRun.IsApcRescueMap(s.MapId) || BlackCrowRun.IsInvasionCandidateMap(s.MapId)))
                await SendAsync(stream,s,0,2003,crowRoom.IntrusionFlags(),"blackcrow-room-invasions2003");
            if(SpecialDungeons.Find(s.DungeonId)!=null&&!s.SpecialPeerActorsInitialized)await SendPreMap29PeersAsync(s);
            await SendAsync(stream, s, 0, 29, RoomVisitPacket(s, room29), $"start-map29-room{s.Room}");
            if (s.IsLoopback) s.RoomLoad = new RoomLoadTiming(s);
			await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "next-room-fatigue36");
			break;
		}
		case 43:
		{
            if(AeternaStory.Linked(s.DungeonId)!=null && (body.Length<4 || !CurrentPlayer(s) ||
                s.Expedition?.CanPickUp(s,BitConverter.ToUInt32(body,0))!=true))
            {
                await SendAsync(stream,s,1,43,Packets.Fail(22),"ilrustrea-unknown43");
                break;
            }
            if (s.DungeonId==LostLandCN.Dungeon && (s.Land is not {} pickingLand || !CurrentPlayer(s) ||
                !pickingLand.Playing(s) || !CharStore.HasLandEntry(s.Selected,pickingLand) ||
                body.Length<4 || !s.GroundDrops.TryGetValue(BitConverter.ToUInt32(body,0),out var landItem) ||
                landItem.Map!=s.MapId))
            {
                await SendAsync(stream,s,1,43,Packets.Fail(22),"land-unknown43");
                break;
            }
            if (s.DungeonId is GatheringRun.Dungeon or DestinyCN.Dungeon || ElfForest.Find(s.DungeonId) != null)
            {
                await SendAsync(stream,s,1,43,Packets.Fail(22),"event-no-normal-drop43");
                break;
            }
            if (GrowthCommand.IsDungeon(s.DungeonId) && !GrowthRoomActive(s)) break;
            if (LevelAcceleration.Find(s.DungeonId) != null && !AccelerationRoomActive(s)) break;
            if ((NeoDimensionCN.Dungeon(s.DungeonId) || RubyFloor03.Managed(s.DungeonId)) &&
                await PickModCoinAsync(stream,s,body)) break;
            if (NeoDimensionCN.Dungeon(s.DungeonId))
            {
                await PickNeoAsync(stream,s,body);
                break;
            }
            if (RubyFloor03.Managed(s.DungeonId))
            {
                if (body.Length>=4 && s.GroundDrops.TryGetValue(BitConverter.ToUInt32(body,0),out var stone03))
                    await PickRubyStone03Async(stream,s,stone03);
                else await SendAsync(stream,s,1,43,Packets.Fail(22),"ruby-unknown43");
                break;
            }
            if(await HandleDungeonPickupAsync(stream,s,body))break;
            if(SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId))
            {
                await SendAsync(stream,s,1,43,Packets.Fail(22),"conquest-unknown43");
                break;
            }
            if(s.DungeonId==CharStore.HopeDungeon){
                await SendAsync(stream,s,1,43,Packets.Fail(22),"hope-unknown-drop43");break;
            }
            if (s.GrowthRun != null || s.AccelerationRun != null || s.DungeonId==CharStore.RevelationDungeon)
            {
                await SendAsync(stream,s,1,43,Packets.Fail(22),"growth-unknown-drop43");
                break;
            }
            await HandleFixedTutorialGoldAsync(stream,s,body);
			break;
		}
        case 1519:
            // A client score or elapsed-time report cannot award points. Only C39 in a loaded room can.
            if(s.SoulRush!=null && body.Length==8) await SoulRushClockAsync(stream,s);
            break;
		case 46:
		{
            if (s.DungeonId==GatheringRun.Dungeon) { await PublishGatheringAsync(stream,s,body); break; }
            if (s.Altar!=null) { await FinishAltarAsync(stream,s,body); break; }
            if (s.SoulRush!=null) { await SoulRushClockAsync(stream,s); break; }
            if (s.Grave!=null) break; // C1893, no ordinary cards.
            if (s.Dazzle!=null) { await DazzleResultAsync(stream,s); break; }
            if (s.Land!=null) { await FinishLandAsync(stream,s); break; }
            if (s.DungeonId==DestinyCN.Dungeon) break; // C1894 alone displays this activity's results
            if (ElfForest.Find(s.DungeonId) != null) { await FinishForestAsync(stream,s); break; }
            if (s.SoulTournament != null) break;
			// DIAG fix-settle46: the 3-byte op46 ACK is deleted. S100 never
			// sends a standalone op46 ACK (SettlementProtocolHandler goes
			// straight to PublishSettlementResult), and client decompile
			// proves opcode 46 on the client is noti DIE_PVP_CHARACTER,
			// not a settlement ACK — the ACK was parsed as a PvP death
			// notice. Removing it aligns with S100.
			// NOTE: the decompile also proves the ACK is NOT why the
			// settlement screen stays hidden (noti 34 gate()<=20); deleting
			// it only clears a misdirected packet, the gate still needs a
			// live debugger read (gate() 0x1439b7b30, ASLR off).
			if (TutorialCatalog.IsTutorial(s.DungeonId))
            {
                if(s.DungeonId==7115||s.Op31Sent)MarkTutorialFinished(s);
                break;
            }
			// DIAG fix-settle31: op46 SET_PLAY_RESULT. The client sends it
			// right after noti 31 (boss clear); S100 answers with
			// PublishSettlementResult. The old code only ACKed, so the
			// settlement screen (noti 34) never opened and "return to town"
			// did nothing (the client waits for noti 34). Publish the
			// settlement only when this run actually cleared (SettlementStarted).
			if (!s.SettlementStarted || s.SettlementPublished || (object)s.Selected == null || s.Account == null)
			{
				_log.Write($"DIAG op46-settle-skip id={s.Selected?.Id} dungeon={s.DungeonId} settled={s.SettlementStarted}");
				break;
			}
            if (s.AccelerationRun != null)
            {
                await PublishAccelerationResultAsync(stream, s, body);
                break;
            }
            if (s.SpecialRunKind==5 && (!CurrentPlayer(s) || !EvildomRun.Defeated(s) ||
                s.Evildom?.Cleared.Contains(s.DungeonId)!=true || !CharStore.EvildomPaid(s.Selected,s.Evildom)))break;
            if (s.SpecialRunKind==12 && (!CurrentPlayer(s) || !FiendWarBossDefeated(s) ||
                s.CosmoFiend?.Credited(s.DungeonId,(uint)s.Selected.Id)!=true)) break;
            if (OrdinaryPrey.OnRoute(s) && (!CurrentPlayer(s) || !s.SettlementStarted || !PreyBossDefeated(s))) break;
            if (s.SpecialRunKind==9 && (!CurrentPlayer(s) || !s.SettlementStarted || !PreyBossDefeated(s) ||
                s.Prey?.Credited(s.DungeonId,(uint)s.Selected.Id)!=true)) break;
            if(s.MiangRun is {} miangClear && (!CurrentPlayer(s) || !miangClear.Cleared || !miangClear.Won(s)))break;
            if (!_store.PostgresUp && DaybreakCard.OnRoute(s) && !DaybreakCard.Won(s)) break;
            if (s.DungeonId==CharStore.HopeDungeon && !SaveHopeCard(s)) break;
            if (s.DungeonId==CharStore.RevelationDungeon && !await SaveRevelationAsync(stream,s)) break;
            if (GrowthCommand.IsDungeon(s.DungeonId) && !GrowthBossDefeated(s)) break;
            if (WatcherDungeons.Handles(s.DungeonId) && (!CurrentPlayer(s) || WatcherGuestPending(s) || !WatcherDungeons.Won(s))) break;
            if (RubyFloor03.Managed(s.DungeonId) && !SaveRubyClear03(s)) break;
            if (GriefTowerCN.Handles(s.DungeonId) && !await FinishGriefAsync(stream,s)) break;
            if (AbaddonCN.Is(s.DungeonId) && !await FinishAbaddonAsync(stream,s,true)) break;
            if (NeoDimensionCN.Dungeon(s.DungeonId) && !await FinishNeoAsync(stream,s)) break;
            if (SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId) &&
                !await SettleConquestAsync(stream,s)) break;
            var beforeDark=s.Selected;
            if (DarkDimensionCN.Selectable(s.DungeonId) && !await FinishDarkAsync(s)) break;
            if (Sanctuary.Handles(s.DungeonId) &&
                (!CurrentPlayer(s) || s.SanctuaryRun?.Won(s)!=true)) break;
            if (CharStore.UsesSavedRaidCard(s))
            {
                // A valid dungeon settlement requires the paid roster, the actual boss room
                // and a clear from this run. Persist the weekly result before crediting tasks.
                if (!ClearedPaidRaidRoom(s)) break;
                var settled=s.SpecialRunKind switch
                {
                    5=>SaveRaidFlip(s,true),
                    6=>await GrantOculusLootAsync(stream,s),
                    7=>await GrantExileLootAsync(stream,s),
                    8=>GrantOzmaLoot(s),
                    10=>GrantSiroccoRaidLoot(s),
                    11=>await GrantBlackCrowLootAsync(stream,s),
                    _=>GrantClassicRaidLoot(s)
                };
                if (settled==null) break;
                if (!ReferenceEquals(settled,s.Selected)) ApplyTicketRow(s,settled);
            }
            // A genuine final with no flip can reach C46 after the first save failed.
            if (s.Phase=="Dungeon" && FestivalRaidCleared(s,s.Selected))
            {
                var recorded=_store.RecordRaidWeekWithoutCard(s,DateTimeOffset.UtcNow,ActiveMissionWeek());
                if (recorded==null) break;
                if (!ReferenceEquals(recorded,s.Selected)) ApplyTicketRow(s,recorded);
            }
			if(s.DungeonId==100000151u&&!await GrantWisdomLootAsync(stream,s,Packets.WisdomRewardActor(s.MapId)))break;
            await HandleAntonClearAsync(stream,s);
            OnMiangDungeonCleared(s);
            await ReviveClearedPartyAsync(s);
            // Sample before the last eligible clear consumes a set charge.
            bool opalAtClear=OpalExp(s);
            int joannBefore=s.JoannPotionClears;
            CharStore.StoryClear storyClear = null;
            bool recommendedBooked=false;
            byte clearScore=body.Length>10 ? body[10] : (byte)0;
            var petBefore = PetProgress.Equipped(s.Selected);
            // Hold ordinary pet and quest notices until the same clear has
            // reached the account activities. Never credit on a failed entry.
            bool refreshClearPet=false,refreshClearQuests=false;
            string weddingNotice=null;
            async Task PublishClearProgressAsync()
            {
                if (refreshClearPet) await SendPetGrowthAsync(stream,s,petBefore);
                if (refreshClearQuests)
                    await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
                        QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"dungeon-clear-count561");
                if (weddingNotice!=null) await ActivityFeedbackAsync(stream,s,weddingNotice);
            }
            if (!_store.PostgresUp && (s.Expedition!=null || s.SanctuaryRun!=null || IsOrdinaryStory(s)))
            {
                var recommendation=s.Expedition==null && s.SanctuaryRun==null
                    ? CaptureRecommendedWin03(s,withClear:true,clearScore) : null;
                var lukeBefore=LukeNormal.OnRoute(s) ? s.Selected : null;
                storyClear = s.Expedition!=null ? SaveExpeditionClear(s) :
                    s.SanctuaryRun!=null ? SaveSanctuaryClear(s) : SaveStoryClear(s,recommendation);
                if (storyClear == null) break;
                recommendedBooked=recommendation!=null;
                s.SettlementPublished = true;
                if (Ekern.OnRoute(s)) await ShowEkernResultAsync(stream,s);
                if (lukeBefore!=null)
                {
                    await SendLukeNormalAsync(stream,s);
                    if (s.DungeonId is 5061 or 5062)
                    {
                        await SendQuestInventoryChangesAsync(stream,s,lukeBefore,s.Selected);
                        await DeliverStoryCardMailAsync(s);
                    }
                    await ActivityFeedbackAsync(stream,s,"卢克讨伐战 · "+LukeNormal.At(s.Selected,LukeNormal.Now).Hint);
                }
                if (s.Expedition==null && s.SanctuaryRun==null) refreshClearPet=true;
                else await SendPetGrowthAsync(stream,s,petBefore);
                if(s.Expedition is {} clearedExpedition)
                    await ReportExpeditionClearAsync(stream,s,clearedExpedition);
                if (s.SanctuaryRun!=null)
                    await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"sanctuary-clear561");
                await GrantWeeklySpecialAsync(stream,s);
            }
            else
            {
                // A retry reads the same stored card for all four raids.
                if (!RecordBladeSongClear(s) && (s.GrowthRun != null ||
                    WatcherDungeons.Handles(s.DungeonId) || CharStore.UsesSavedRaidCard(s))) break;
                s.SettlementPublished = true;
                if (s.SpecialRunKind is 8 or 9 or 10 or 12) await PublishRaidResultAsync(stream,s);
                recommendedBooked=_store.RecordAdventureDungeon(s,CaptureRecommendedWin03(s,withClear:true,clearScore));
                if (s.DarkRun!=null) await PublishDarkResultAsync(stream,s,beforeDark);
                if (s.Neo==null && s.DarkRun==null && s.MiangRun==null && s.DungeonId!=CharStore.RevelationDungeon) await GrantWeeklySpecialAsync(stream, s);
                long vowEntry=WeddingClearEntry(s);
                int priorWins=vowEntry==0 ? 0 : CharStore.WeddingWins(s.Selected);
                // Grief paid its floor prize and committed the quest in a single write.
                var clearRow=s.Grief==null ? _store.RecordSettlementProgress(s,vowEntry) : s.Selected;
                if(clearRow!=null && clearRow!=s.Selected){
                    ApplyTicketRow(s,clearRow);
                    refreshClearPet=refreshClearQuests=true;
                }
                if (clearRow!=null && StormLane.Is(s.DungeonId)) await FinishStormWeekAsync(stream,s);
                if (vowEntry>0 && clearRow==null)
                    weddingNotice="大司祭 · 本次考验未能保存，次数未增加。";
                else if (vowEntry>0)
                {
                    int weddingWins=CharStore.WeddingWins(clearRow);
                    if (weddingWins>priorWins)
                        weddingNotice=$"大司祭 · 单人挑战 {weddingWins}/5 已保存。"+
                            (weddingWins==5 ? "请回赫顿玛尔广场找我交付。" : "");
                }
            }
            if (s.GrowthRun != null || s.DungeonId==CharStore.RevelationDungeon)
            {
                await RecordEventClearAsync(stream,s,body,recommendedBooked);
                await PublishClearProgressAsync();
                await GuildClearAsync(stream,s,s.Selected.Level,0);
                await PublishGrowthResultAsync(stream,s,body);
                break;
            }
            CharRow counted;
            if(CharStore.UsesSavedRaidCard(s))counted=s.Selected;
            else if(s.SpecialRunKind==9&&s.Prey!=null&&PreyRun.IsPreyDungeon(s.DungeonId))counted=await GrantPreyLootAsync(stream,s);
            else if((s.SpecialRunKind==12&&s.CosmoFiend!=null&&CosmoFiendWarRun.IsCosmoFiendDungeon(s.DungeonId))||CosmoFiendWarRun.IsNormalSpaceMap(s.DungeonId))counted=await GrantCosmoFiendLootAsync(stream,s);
            else if(AntonRaidCatalog.IsAntonRaidDungeon((int)s.DungeonId))counted=s.Selected;
            else if(BladeSongDungeons.IsBladeSongDungeon(s.DungeonId)){counted=_store.RecordDungeonClear(s.Selected,s.DungeonId,DateTimeOffset.UtcNow);_log.Write($"DIAG blade-song-clear char={s.Selected.Id} dungeon={s.DungeonId} basis={BladeSongDungeons.BasisLevel(s.DungeonId)}");} // DIAG blade-song: 通关计数照常记录 (探险记/阶段进度用), 不吃特殊图跳过
            else counted=SpecialDungeons.Find(s.DungeonId)!=null?s.Selected:_store.RecordDungeonClear(s.Selected,s.DungeonId,DateTimeOffset.UtcNow);
            if(counted==null)_log.Write($"DIAG dungeon-count-save-failed id={s.Selected.Id} dungeon={s.DungeonId}");
            else if(!ReferenceEquals(counted,s.Selected)){s.Selected=counted;int ri=s.Roster.FindIndex((CharRow c)=>c.Id==s.Selected.Id);if(ri>=0)s.Roster[ri]=s.Selected;_log.Write($"DIAG dungeon-count-clear id={s.Selected.Id} dungeon={s.DungeonId}");}
            if (counted!=null)
            {
                if (s.SettlementStarted && s.SettlementPublished && EventCampaign(s) is {Quest:0,Fought:true} regular)
                    regular.Saved=true;
                await RecordEventClearAsync(stream,s,body,recommendedBooked);
            }
            await PublishClearProgressAsync();
            if (RubyFloor03.Managed(s.DungeonId))
            {
                await PublishRubyClear03Async(stream,s);
                break;
            }
            EnsureCardRound(s);
            // EnsureCardRound freezes rewards for every member before anyone sees N35.
            if(s.MiangRun!=null || s.DungeonId==100000151u || WatcherDungeons.Handles(s.DungeonId) || StoryEntry.NoResultCard(s.DungeonId))s.FreeCardClaimed=true;
            if(s.CardRound!=null)s.CardRound.Rewards[CardMemberSlot(s)]=s.CardEquipment;
			// Native result rank is U8 at offset 10 (42+7*n / 46+7*n).
			byte rankPoint = clearScore;
			long elapsedMs = 0;
			if (s.DungeonEnteredAt != default)
			{
				elapsedMs = (long)(DateTimeOffset.UtcNow - s.DungeonEnteredAt).TotalMilliseconds;
				if (elapsedMs < 0) elapsedMs = 0;
				if (elapsedMs > 2147483647L) elapsedMs = 2147483647L;
			}
            uint clearExp = storyClear?.Experience ?? 0;
            int oldLevel46 = storyClear?.BeforeLevel ?? s.Selected.Level;
            int newLevel = s.Selected.Level;
            ulong newTotalExp = CharStore.GetExp(s.Selected);
            if (storyClear == null)
            {
                uint clearBasis = s.MiangRun!=null || StoryEntry.NoCombatExp(s.DungeonId) || WatcherDungeons.Handles(s.DungeonId) ? 0u :
                    BladeSongDungeons.IsBladeSongDungeon(s.DungeonId)
                    ? Packets.BladeClearExp(s.DungeonId, s.Selected.Level, s.DungeonDifficulty)
                    : OrdinaryClearBasis(s);
                bool applyAssault,applyJoann;
                clearBasis=OpalExpAmount(clearBasis,opalAtClear);
                (clearExp,applyAssault,applyJoann) = ClearExperience(s,clearBasis);
                if (s.Selected.Level >= 100) _store.CreditMaxLevelAdventure(s.Selected, clearBasis);
                if (clearExp > 0)
                {
                    (newLevel,newTotalExp) = _store.AddExp(s.Account,s.Selected.Id,clearExp);
                    if (newTotalExp > CharStore.GetExp(s.Selected))
                    {
                        if (applyAssault) --s.AssaultPotionClears;
                        if (applyJoann) --s.JoannPotionClears;
                    }
                    var refreshedExp = _store.ListCharacters(s.Account).FirstOrDefault(c => c.Id == s.Selected.Id);
                    s.Selected = refreshedExp ?? (s.Selected with { Level = newLevel });
                    int ri = s.Roster.FindIndex(c => c.Id == s.Selected.Id);
                    if (ri >= 0) s.Roster[ri] = s.Selected;
                }
            }
            if (counted!=null) await GuildClearAsync(stream,s,oldLevel46,clearExp);
			_log.Write($"DIAG op46-settle id={s.Selected.Id} dungeon={s.DungeonId} clearExp={clearExp} totalExp={newTotalExp} rank={rankPoint} elapsedMs={elapsedMs}");
			// Native result state must be installed before experience/reward projection.
			await SendAsync(stream, s, 0, 34, Packets.PlayResult((ushort)s.Selected.Id, (uint)elapsedMs, rankPoint,CardMembers(s).Select(p=>(ushort)p.Selected.Id).ToArray()), "settle-play34");
			await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)newLevel, newTotalExp, (ushort)AvailableSp(s, newLevel)), "settle-exp37");
			var clearMaterials = s.Grief!=null ? s.Grief.Display
                : s.CardRound is { HopeCounts.Count:>0 } hopeRound
                ? OperationHope.FragmentDisplay(hopeRound)
                : s.CardRound is { DaybreakCounts.Count:>0 } daybreakRound
                ? DaybreakCard.Display(daybreakRound)
                : s.SpecialRunKind==5 && EvildomRun.Final(s.DungeonId)
                ? CardMembers(s).Select((p,i)=>(i,p.EvildomRewards)).ToDictionary(x=>x.i,x=>x.EvildomRewards)
                : s.SpecialRunKind==6
				? CardMembers(s).Select((p,i)=>(i,p.OculusRewards)).ToDictionary(x=>x.i,x=>x.OculusRewards)
				: s.SpecialRunKind==7
					? CardMembers(s).Select((p,i)=>(i,p.ExileRewards)).ToDictionary(x=>x.i,x=>x.ExileRewards.Where(r=>r.Item!=10317434).ToArray())
					: s.SpecialRunKind==11 && CardMembers(s).Any(p=>p.BlackCrowRewards.Length>0)
						? CardMembers(s).Select((p,i)=>(i,p.BlackCrowRewards)).ToDictionary(x=>x.i,x=>x.BlackCrowRewards)
						: s.SpecialRunKind==10 && CardMembers(s).Any(p=>p.SiroccoRewards.Length>0)
							? CardMembers(s).Select((p,i)=>(i,p.SiroccoRewards)).ToDictionary(x=>x.i,x=>x.SiroccoRewards)
							: s.SpecialRunKind==8 && CardMembers(s).Any(p=>p.OzmaRewards.Length>0)
								? CardMembers(s).Select((p,i)=>(i,p.OzmaRewards)).ToDictionary(x=>x.i,x=>x.OzmaRewards)
								: s.SpecialRunKind==9 && CardMembers(s).Any(p=>p.PreyRewards.Length>0)
									? CardMembers(s).Select((p,i)=>(i,p.PreyRewards)).ToDictionary(x=>x.i,x=>x.PreyRewards)
									: (s.SpecialRunKind==12 || CosmoFiendWarRun.IsNormalSpaceMap(s.DungeonId)) && CardMembers(s).Any(p=>p.CosmoFiendRewards.Length>0)
										? CardMembers(s).Select((p,i)=>(i,p.CosmoFiendRewards)).ToDictionary(x=>x.i,x=>x.CosmoFiendRewards)
										: null;
			var clearGroup5 = s.SpecialRunKind==7
				? CardMembers(s).Select((p,i)=>(i,p.ExileTalismanRewards)).ToDictionary(x=>x.i,x=>x.ExileTalismanRewards)
				: null;
            uint paidCost = NoPaidCard(s) ? 0u : SettlementCardRound.PaidCost;
			await SendAsync(stream, s, 0, 35, Packets.ClearReward(clearExp,s.CardEquipment,CardMemberSlot(s),s.CardRound!.Rewards,clearMaterials,s.CardRound.Gold,s.CardRound.PaidRewards,paidCost,clearGroup5), "settle-clear35");
			await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "settle-quest561");
            if (s.JoannPotionClears < joannBefore) await JoannReceiptAsync(stream,s);
			if (newLevel > oldLevel46)
			{
				await SendLevelUpSkillsAsync(stream, s);
				await SendAsync(stream, s, 0, 21, Packets.QuestList(newLevel, QuestCatalog.Available(s.Selected, Activities)), "settle-levelup21");
			}
			await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "settle-fatigue36");
            if (s.SpecialRunKind==6) await PublishOculusFinishAsync(s);
			break;
		}
        case 449:
        case 450:
            await HandleTournamentCardAsync(stream,s,op,body);
            break;
		case 69:
            if (s.Altar!=null || s.ForestRun != null || RubyFloor03.Managed(s.DungeonId)) break;
            if (s.SoulTournament != null) break;
			if (!s.SettlementPublished || s.Phase != "Dungeon" || body.Length != 0)
            {
                await SendAsync(stream,s,1,69,Packets.Fail(20),"settle-inactive69");
                break;
            }
			s.CardScrollReady = true;
			await SendAsync(stream, s, 1, 69, new byte[] { 1 }, "settle-scroll69");
			break;
		case 70:
            if (s.SoulRush!=null) break;
            if (s.Altar!=null || s.ForestRun != null || RubyFloor03.Managed(s.DungeonId)) break;
            if (s.SoulTournament != null) break;
			if (!s.CardScrollReady || !s.SettlementPublished || s.Phase != "Dungeon" || body.Length != 0)
            {
                await SendAsync(stream,s,1,70,Packets.Fail(20),"settle-inactive70");
                break;
            }
            if (s.MiangRun!=null || s.GrowthRun != null || s.AccelerationRun != null || s.DungeonId==CharStore.RevelationDungeon)
            {
                await SendAsync(stream,s,1,70,BuildCardLayout(s),"growth-empty-layout70");
                await SendAsync(stream,s,0,261,new byte[]{1},"growth-return261");
                break;
            }
			s.CardLayoutReady = true;
            if(s.FreeCardIndex<0){EnsureCardRound(s);if(s.CardRound!.Deadline==default)s.CardRound.Deadline=DateTimeOffset.UtcNow.AddSeconds(8);s.AutoCardDue=s.CardRound.Deadline;}
            // C70 opens a fresh native card layout; restore this viewer from the full round.
            s.CardRound!.PublishedFree.Remove(s);s.CardRound.PublishedPaid.Remove(s);
            await SendAsync(stream,s,1,70,BuildCardLayout(s),"settle-party-layout70");
            await SendAsync(stream,s,0,261,new byte[]{(s.DungeonId==100000151u||WatcherDungeons.Handles(s.DungeonId))?(byte)(CanRetryWisdom(s)?9:1):s.SpecialRunKind is 5 or 7 or 8 or 9 or 10 or 11 or 12?(byte)1:(byte)(GmPanelRates.FreeFatigue || CharStore.GetFatigue(s.Selected)>0?9:1)},"settle-options261");
            if(s.CardRound!.FreeOwners.Count>0||s.CardRound.PaidOwners.Count>0)await SendCardOwnersAsync(stream,s);
			break;
        case 71:
            if (s.SoulRush!=null) break;
            if (s.ForestRun != null) break;
            if (RubyFloor03.Managed(s.DungeonId) || s.MiangRun!=null || s.SoulTournament != null || s.GrowthRun != null || s.AccelerationRun != null || s.DungeonId==CharStore.RevelationDungeon) break;
            await SelectSettlementCardAsync(stream,s,body);
            break;
		case 72:
            if(s.SoulRush!=null || s.Dazzle!=null || s.Grave!=null || s.Land!=null)
            {
                if(body.Length is not (2 or 3) || body[0] is not (1 or 2) || body[1]>3 ||
                   (body[0]==2 && (body.Length!=3 || body[2]!=1))) break;
                await SendAsync(stream,s,1,72,[1,body[0],body[1]],s.Land!=null?"land-exit72":"grave-exit72");
                if(body[0]==2) break;
                goto case 42;
            }
            if (!s.SettlementStarted && (s.DungeonId==DestinyCN.Dungeon || s.ForestRun != null || (CurrentPlayer(s) && RubyFloor03.Find(s)?.AtFloor(s)==true) || GrowthRoomActive(s) || AccelerationRoomActive(s) || Revelation.Active(s)) &&
                body.Length == 3 && body[0] is 1 or 2 && body[1] == 2 && body[2] == 1)
            {
                await SendAsync(stream,s,1,72,new byte[]{1,body[0],2},"growth-retreat72");
                if (body[0] == 2) break;
                goto case 42;
            }
            // [result board] 0 客户端可以直接选择回城；只给已杀领主的场次补结算。
            if ((PendingClearOnExit(s) || ConquestExit(s)))
            {
                await DispatchCoreAsync(stream,s,remote,46,Array.Empty<byte>());
                // Keep the cleared run available for another save attempt.
                if (!s.SettlementPublished)
                {
                    await SendAsync(stream,s,1,72,[..Packets.Fail(20),body.Length>1?body[1]:(byte)0],"clear-save-pending72");
                    break;
                }
            }
            s.InteractionTraceCounts.TryGetValue(72,out int choiceTrace);if(choiceTrace<12){s.InteractionTraceCounts[72]=choiceTrace+1;_log.Write($"DIAG settlement-choice char={s.Selected?.Id} body={Convert.ToHexString(body)} published={s.SettlementPublished} card={s.FreeCardClaimed}");}
            bool savedRaidReturn=s.SettlementPublished && s.Phase=="Dungeon" &&
                CharStore.UsesSavedRaidCard(s) && CharStore.RaidCardSaved(s.Selected,s.DungeonEnteredAt);
            if(s.SettlementPublished && s.CardLayoutReady && s.Phase=="Dungeon" && !s.FreeCardClaimed) {
                if(await ClaimFreeCardAsync(stream,s,"continue")) await SendCardOwnersAsync(stream,s);
                else if(!savedRaidReturn) {
                    await SendAsync(stream,s,1,72,new byte[]{0,22,0,body.Length>1?body[1]:(byte)0},"card-full72");
                    break;
                }
            }
            if (LukeNormal.Continuing(s) && body.Length is 2 or 3 && body[0] is 1 or 2 && body[1]==0)
            {
                await ContinueLukeAsync(stream,s,remote,body);
                break;
            }
            if (RubyFloor03.Managed(s.DungeonId) && s.Phase=="Dungeon" &&
                s.SettlementPublished && body.Length is 2 or 3 && body[0] is 1 or 2 && body[1]==0)
            {
                await ContinueRubyAsync(stream,s,remote,body);
                break;
            }
            if(s.OrdinaryRun==null&&(s.DungeonId==100000151u || WatcherDungeons.Handles(s.DungeonId))&&s.Phase=="Dungeon"&&s.SettlementPublished&&body.Length is 2 or 3&&body[0] is 1 or 2&&body[1]==0){
             if(!CanRetryWisdom(s)){await SendAsync(stream,s,1,72,new byte[]{0,22,0,0},"wisdom-retry-rejected72");break;}
             if(body[0]==2){if(body.Length==3&&body[2]==1)await SendAsync(stream,s,1,72,new byte[]{1,2,0},"wisdom-retry-preview72");break;}
             byte difficulty=s.DungeonDifficulty;await SendAsync(stream,s,1,72,new byte[]{1,1,0},"wisdom-retry72");s.Phase="Town";
             await SendAsync(stream,s,0,27,new byte[47],"wisdom-retry-selector27");
             var enter=new byte[25];BitConverter.GetBytes(s.DungeonId).CopyTo(enter,0);enter[4]=difficulty;await DispatchAsync(stream,s,remote,16,enter);break;
            }
			if (!s.SettlementPublished || (!s.FreeCardClaimed && !savedRaidReturn) || s.Phase != "Dungeon" ||
				(body.Length != 2 && body.Length != 3) || (body[0] != 1 && body[0] != 2) || body[1] > 3 ||
				(body[0] == 2 && (body.Length != 3 || body[2] != 1))) break;
			if (body[0] == 2){await SendAsync(stream,s,1,72,new byte[]{1,2,body[1]},"settle-preview72");break;}
			await SendAsync(stream, s, 1, 72, new byte[] { 1, body[0], body[1] }, "settle-exit72");
			goto case 42; // Native choice ACK followed by the existing town scene teardown.
		case 507:
            if(body.Length==19 && BitConverter.ToUInt32(body,7)==136 && await UseExpeditionEssenceAsync(stream,s,body)) break;
            if(body.Length==19 && BitConverter.ToUInt32(body,7)==203 && await UseEmoteAsync(stream,s,body)) break;
			if(body.Length>=11&&BitConverter.ToUInt32(body,7)==230){await HandlePetSkinUnlockAsync(stream,s,body,true);break;}
            await HandleUseTicketAsync(stream, s, body);
			break;
		case 117:
		{
            if (s.SoulRush!=null || s.Dazzle!=null || s.Grave!=null || s.Land!=null) break;
            if (ElfForest.Find(s.DungeonId) != null && s.ForestRun is not { Won:true, Paid:true }) break;
            if (s.SoulTournament != null) break;
            // The cinematic terminal, not a premature client boss check, proves this story clear.
            if((s.DungeonId==SirocoStory.Dungeon||s.DungeonId==AwakeningTrial.Dungeon||EnlightenmentScene.IsCurrent(s))&&!s.Op31Sent)break;
			// DIAG fix-settle31: op117 BOSS_DIE_CHECK. The client sends it
			// right after the boss dies (39 bytes, actor at offset 2);
			// S100 replies noti 115 BOSS_DIE_CHECK [1,1,actor] (4 bytes).
			// The client sends op46 even without it, but the confirm is part
			// of the boss-death flow, so answer it.
			ushort bossActor = 0;
			if (body.Length >= 4)
			{
				int off117 = 2;
				bossActor = Wire.ReadU16(body, ref off117);
			}
			_log.Write($"DIAG op117-bossdiecheck id={s.Selected?.Id} dungeon={s.DungeonId} actor={bossActor}");
			await SendAsync(stream, s, 0, 115, new byte[4] { 1, 1, (byte)(bossActor & 0xFF), (byte)(bossActor >> 8) }, "ack-bossdiecheck115");
			if (s.DungeonId != 7115 && TutorialCatalog.IsTutorial(s.DungeonId) && bossActor != 0)
			{
				s.RoomKills.Add(bossActor);
				await CompleteNativeTutorialRoomAsync(stream, s);
			}
			break;
		}
		case 42:
		{
            if(!CurrentPlayer(s)||s.Phase is not ("Town" or "DungeonSelect" or "Dungeon")) {
                await SendAsync(stream,s,1,42,Packets.Fail(20),"exit-without-character42");break;
            }
            bool leavingDestiny=s.DungeonId==DestinyCN.Dungeon;
            if(s.SoulRush!=null) await SoulRushClockAsync(stream,s);
            if(s.Land is {} departingLand && !await PayLandChestsAsync(stream,s,departingLand))
            {
                await SendAsync(stream,s,1,42,Packets.Fail(20),"land-pending42");
                break;
            }
            if(s.Grave is {} leavingGrave && !await DeliverGraveAsync(stream,s,leavingGrave))
            {
                await SendAsync(stream,s,1,42,Packets.Fail(20),"grave-mail-pending42");
                await ActivityFeedbackAsync(stream,s,"冥灵之塔 · 已保存通关奖励，请重试回城投递。");
                break;
            }
            bool retreat=!leavingDestiny && s.SoulRush==null && s.Expedition==null && s.Dazzle==null && s.Grave==null && s.Land==null && s.Abaddon==null && RetreatBeforeClear(s);
            if (s.Abaddon is { Source.Deep:false, Depth:>0 } && !s.SettlementStarted &&
                !s.SettlementPublished && !await FinishAbaddonAsync(stream,s,false))
            {
                await SendAsync(stream,s,1,42,Packets.Fail(20),"abaddon-progress-pending42");
                break;
            }
            if (s.SoulTournament is {PublicMatch:true}) s.GroundDrops.Clear();
            s.SoulTournament = null;
            if (s.Altar is { Won:true } && !s.SettlementPublished)
            {
                await FinishAltarAsync(stream,s,[]);
                if (!s.SettlementPublished) break;
            }
            if (!leavingDestiny && s.SoulRush==null && s.Altar==null && s.Grave==null && s.Land==null && (PendingClearOnExit(s) || ConquestExit(s)))
            {
                await DispatchCoreAsync(stream,s,remote,46,Array.Empty<byte>());
                // Keep the cleared run available for another save attempt.
                if (!s.SettlementPublished)
                {
                    await SendAsync(stream,s,1,42,Packets.Fail(20),"clear-save-pending42");
                    break;
                }
            }
			// fix-card-autoflip-exit: 离开结算界面（回城）时，没翻的免费牌不能丢。
			// 10 秒超时自动翻只在 Phase=="Dungeon" 时触发；这里 Phase 一变成 Town 就再也不会触发。
			if (!leavingDestiny && s.SoulRush==null && s.Altar==null && s.Grave==null && s.Land==null && s.ForestRun == null && s.GrowthRun == null && s.AccelerationRun == null && s.DungeonId!=CharStore.RevelationDungeon) await ClaimFreeCardOnExitAsync(stream,s,"exit");
			await TryIssueDamagedCompassMailAsync(s);
			if (TutorialCatalog.IsTutorial(s.DungeonId))
			{
				MarkTutorialFinished(s);
			}
			if (s.Anton != null && s.Anton.Visit != null && AntonRaidCatalog.IsAntonRaidDungeon((int)s.DungeonId))
			{
				await AntonAbortVisitAsync(stream, s);
				s.PreDungeonTown = AntonRaidCatalog.WaitingTown;
				s.PreDungeonArea = AntonRaidCatalog.WaitingArea;
				s.PreDungeonX = AntonRaidCatalog.WaitingX;
				s.PreDungeonY = AntonRaidCatalog.WaitingY;
				s.PreDungeonDir = 5;
			}
			uint exitTown;
			uint exitArea;
			int exitX;
			int exitY;
			byte exitDir;
			if (s.DungeonId!=7115 && TutorialCatalog.IsTutorial(s.DungeonId))
            {
                var route=TutorialCatalog.Routes.Single(r=>r.Dungeon==s.DungeonId);
                exitTown=(uint)route.Town[0];exitArea=(uint)route.Town[1];exitX=route.Position[0];exitY=route.Position[1];exitDir=5;
            }
            else if (s.DungeonId == 7115)
			{
				exitTown = 38u;
				exitArea = 0u;
				exitX = 1677;
				exitY = 222;
				exitDir = 5;
			}
			else
			{
				// DIAG fix-exit-return: back to the pre-entry position.
				exitTown = s.PreDungeonTown;
				exitArea = s.PreDungeonArea;
				exitX = s.PreDungeonX;
				exitY = s.PreDungeonY;
				exitDir = s.PreDungeonDir;
				_log.Write($"DIAG fix-exit-return id={s.Selected?.Id} dungeon={s.DungeonId} -> town={exitTown} area={exitArea} x={exitX} y={exitY}");
			}
			s.Town = exitTown;
			s.Area = exitArea;
			s.X = exitX;
			s.Y = exitY;
			s.Dir = exitDir;
            if (retreat && !s.SettlementPublished && !s.SettlementStarted && !s.Op31Sent && !RubyFloor03.Managed(s.DungeonId)) RecordRetreat(s);
            if (RubyFloor03.Managed(s.DungeonId)) { s.ActiveDungeonRoute=null; s.GroundDrops.Clear(); }
            s.WatcherRun = null;
            s.SanctuaryRun = null;
            s.SiroccoChallenge=null;
            bool leftDark=s.DarkRun!=null;
            if (s.Gathering!=null) { s.Gathering=null; s.ActiveDungeonRoute=null; s.GroundDrops.Clear(); }
            if (leftDark) { s.DarkRun=null; s.ActiveDungeonRoute=null; }
            if (s.Abaddon!=null) { s.Abaddon=null; s.ActiveDungeonRoute=null; await PublishAbaddonAsync(stream,s); }
            if (s.Altar!=null) { s.Altar=null; s.ActiveDungeonRoute=null; s.GroundDrops.Clear(); }
            if (s.Grave!=null) { s.Grave=null; s.ActiveDungeonRoute=null; await PublishGraveAsync(stream,s); }
            if (s.Grief!=null) { s.Grief=null; s.ActiveDungeonRoute=null; }
            if (s.SoulRush!=null) { s.SoulRush=null; s.ActiveDungeonRoute=null; }
            bool leftDazzle=s.Dazzle!=null;
            if (leftDazzle) { s.Dazzle=null; s.ActiveDungeonRoute=null; }
            if (s.Land!=null) { s.Land=null; s.ActiveDungeonRoute=null; s.GroundDrops.Clear(); await PublishLandCountAsync(stream,s); }
            if (s.Expedition!=null) { s.Expedition=null; s.ActiveDungeonRoute=null; s.GroundDrops.Clear(); }
            if (s.Neo!=null)
            {
                s.Neo=null;
                s.ActiveDungeonRoute=null;
                s.GroundDrops.Clear();
                await PublishNeoAsync(stream,s);
            }
            if(s.Hope!=null){s.Hope=null;s.ActiveDungeonRoute=null;}
            s.PotionReadyAt.Clear();
            s.PendingStoryObject=null;
            if (!leavingDestiny && s.ForestRun == null && s.Phase == "Dungeon" && s.DungeonId != 0 && !TutorialCatalog.IsTutorial(s.DungeonId) &&
                CurrentPlayer(s) && _store.RecordTitleReturn(s.Selected) is { } titleReturn)
                ApplyTicketRow(s, titleReturn);
			s.Phase = "Town";
            // 已完成本局退出与退场记账，城镇不能沿用上一张图的死亡标记。
            s.PlayerDead=false;
            if (leftDark) await PublishDarkWorldAsync(stream,s);
            await RefreshPassViewAsync(stream,s);
			_log.Write($"DIAG exit-phase id={s.Selected?.Id} phase=Town (exit-dungeon, was Dungeon)");
            await PublishTeamBuffsAsync(stream,s);
            await RefreshPrivilegeBuffAsync(stream,s);
            RememberPublicTown(s);
			byte[] body4 = Packets.UserArea((uint)s.Selected.Id, exitTown, exitArea, exitX, exitY, exitDir);
			_log.Write($"DIAG exit-dungeon id={s.Selected.Id} dungeon={s.DungeonId} -> town={exitTown} area={exitArea} x={exitX} y={exitY}");
			await SendAsync(stream, s, 0, 23, body4, "exit-area23");
			await SendAsync(stream, s, 0, 24, Packets.AreaUsersSelf(exitTown, exitArea, (uint)s.Selected.Id, exitX, exitY, exitDir), "exit-areausers24");
            if(exitTown==AeternaStory.Town) await PublishExpeditionAsync(stream,s);
            await PublishWatcherBalanceAsync(stream,s,"exit-2086");
			await SendAsync(stream, s, 0, 1734, s.Selected!=null?RewardCountsFor(_store.FindCharacter(s.Selected.Id)??s.Selected):S100LogBytes.ExitOp1734.ToArray(), "exit-1734");
			await SendAsync(stream, s, 0, 345, S100LogBytes.ExitOp345.ToArray(), "exit-345");
			_log.Write($"DIAG exit-quest561 id={s.Selected?.Id} active=[{string.Join(",", s.AcceptedQuests)}]");
			await SendQuestSnapshotAsync(stream, s, s.Selected, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected),
			    "exit-quest561", "exit-snapshot342");
            if (s.AcceptedQuests.Contains(SiroccoTrials.Parent) && PendingTrialHandIn(s)!=0)
                await ActivityFeedbackAsync(stream,s,"希洛克的试炼 · 已有达标子任务。请在任务面板交付，或在城镇普通聊天输入“交付试炼”。");
			_log.Write($"DIAG exit-quest21 id={s.Selected?.Id} level={s.Selected?.Level} quests=[{string.Join(",", s.AcceptedQuests)}]");
			await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, s.Selected==null?Array.Empty<uint>():QuestCatalog.Available(s.Selected, Activities)), "exit-questlist21");
			// DIAG fix-exit-avatar: re-send UserInfo on dungeon exit so the client
			// restores avatar (fashion) data cleared on dungeon entry.
			await SendAsync(stream, s, 0, 2, TownUserInfo549For(s), "exit-userinfo2-avatar");
			_log.Write($"DIAG fix-exit-avatar id={s.Selected?.Id} resent op2 after exit-dungeon");
			// DIAG fix-exit-avatar2: also flag a re-send on the client's first
			// op31 in town (the op42 op2 above is discarded mid-transition).
			s.NeedTownAvatarResend = true;
			// DIAG fix-exit-avatar3: also raise TownAvatarRefreshPending so
			// CompleteInitialTownAppearanceAsync fires on the client's first
			// heartbeat (op1715) after town entry. That line never ran:
			// TownAvatarRefreshPending is never set true anywhere in the
			// tree (only cleared), so the flag stayed false and the full
			// avatar sequence (op2 637 + op2 549 + avatar inv + pets) was
			// never re-sent. op31 alone is not a reliable trigger — a user
			// who returns to town and just walks around never sends op31.
			// Keep NeedTownAvatarResend (op31 path) as a fallback.
			s.TownAvatarRefreshPending = true;
			_log.Write($"DIAG fix-exit-avatar3 id={s.Selected?.Id} TownAvatarRefreshPending set on exit-dungeon");
			await SendAsync(stream, s, 1, 42, new byte[1] { 1 }, "ack-exit42");
            if (leftDazzle) await PublishDazzlementAsync(stream,s);
            if (leavingDestiny)
            {
                _destinySeats.Remove(s);
                LeaveGrowthDungeon(s);
                if (CurrentPlayer(s))
                {
                    await SendAsync(stream,s,0,13,Packets.AradInventory(_store.AdventureMaterials(s.Selected.AccountId)),
                        "destiny-account13");
                    await PublishDestinyAsync(stream,s);
                }
            }
            if (s.ForestRun != null)
            {
                s.ForestRun=null;
                LeaveGrowthDungeon(s);
            }
            if (s.GrowthRun != null || s.AccelerationRun != null || s.DungeonId==CharStore.RevelationDungeon)
            {
                bool accelerated = s.AccelerationRun != null;
                s.AccelerationRun = null;
                if(s.DungeonId==CharStore.RevelationDungeon){s.RevelationEntry=Guid.Empty;s.ActiveDungeonRoute=null;}
                LeaveGrowthDungeon(s);
                if (accelerated)
                {
                    await PublishAccelerationEntryAsync(stream, s);
                    await PublishBladeSongAsync(stream, s);
                }
            }
			if (_specialDispatch.Value != s && s.SpecialRunKind == 7 && s.Exile != null)
			{
				s.Exile.ActiveDungeon = 0;
				s.Exile.ActiveBattle = Guid.Empty;
				await SendExileProgressAsync(stream, s);
				await SendExileCounts1947Async(stream, s);
				if (s.Exile.Phase == ExileRun.PhaseCompleted)
				{
					s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0; s.Exile = null;
				}
			}
			else if (_specialDispatch.Value != s && s.SpecialRunKind == 11 && s.BlackCrow != null)
			{
				s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0; s.BlackCrow = null;
				await SendAsync(stream, s, 0, 2002, BuildBlackCrowState2002(0), "blackcrow-state2002-exit");
				await SendDungeonCountsAsync(stream, s);
			}
			else if (_specialDispatch.Value != s && s.SpecialRunKind == 10 && s.Sirocco != null && (s.Sirocco.Finished || s.Sirocco.Failed))
			{
				s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0; s.Sirocco = null;
				await SendDungeonCountsAsync(stream, s);
			}
			else if (_specialDispatch.Value != s && s.SpecialRunKind == 8 && s.Ozma != null && (s.Ozma.Finished || s.Ozma.Failed))
			{
				s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0; s.Ozma = null;
				await SendDungeonCountsAsync(stream, s);
			}
			else if (_specialDispatch.Value != s && s.SpecialRunKind == 9 && s.Prey != null && (s.Prey.Finished || s.Prey.Failed))
			{
				s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0; s.Prey = null;
				await SendDungeonCountsAsync(stream, s);
			}
			else if (_specialDispatch.Value != s && s.SpecialRunKind == 12 && s.CosmoFiend != null && (s.CosmoFiend.Finished || s.CosmoFiend.Failed))
			{
				s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0; s.CosmoFiend = null;
				await SendDungeonCountsAsync(stream, s);
			}
			break;
		}
        case 12:
            await HandlePartyCreateAsync(stream,s,body);
            break;
        case 13:
            await HandlePartyLeaveAsync(stream,s,body);
            break;
		case 166:
		{
			List<(uint, int, int)> members = (from m in _parties.Members(s.PartyId)
				select (m.Item2, X: s.X, Y: s.Y)).ToList();
			await SendAsync(stream, s, 0, 153, Packets.PartyRealtime(s.PartyId, members), "party-realtime153");
			break;
		}
		case 1430:
		case 1436:
			await AdventureNameRequestAsync(stream, s, op, body);
			break;
		case 684:
			await CharacterNameRequestAsync(stream, s, body);
			break;
		case 781:
		case 782:
		case 783:
			await HandleWeeklyDungeonsAsync(stream, s, op, body);
			break;
		case 1793:
		case 1794:
		case 1795:
		case 1798:
		case 1799:
		case 1800:
		case 1801:
		case 1802:
		case 1803:
		case 1804:
		case 1805:
		case 1833:
		case 1834:
		case 1835:
		case 1836:
			await HandleAradAsync(stream, s, op, body);
			break;
		case 1395:
		case 1406:
		case 1468:
		case 1469:
		case 1470:
		case 1491:
			await HandleAdventureAsync(stream, s, op, body);
			break;
		case 1810:
			await LoadElitePartyAsync(stream, s, body);
			break;
		case 1718:
			await SaveElitePartyAsync(stream, s, body);
			break;
        case 1719:
            await SelectRubyBoxesAsync(stream,s,body);
            break;
        case 1875:
            await CombineRubyBoxesAsync(stream,s,body);
            break;
		case 1723:
			await HandleFeaturedChallengeAsync(stream, s, body);
			break;
		case 1715:
            if(s.Phase=="Town"&&IsOculusChannel(s))await SendDungeonCountsAsync(stream,s,false);
			if (body.Length >= 16)
			{
				await SendAsync(stream, s, 1, 1715, new byte[5]
				{
					1,
					body[13],
					body[14],
					body[15],
					0
				}, "heartbeat1715");
                await CompleteEntryQuestSyncAsync(stream, s);
                await RefreshForestSpiceAsync(stream,s,FestivalDay(DateTimeOffset.UtcNow));
                if (s.SpecialRunKind==8) await CampSanityAsync(s);
                if (s.SpecialRunKind==9) await PublishFlightAsync(s);
                if (s.FestivalSample==null || Environment.TickCount64-s.FestivalSample.Tick>=60_000)
                    await RecordFestivalTimeAsync(s);
                if (CurrentPlayer(s) && s.Phase is "Town" or "Dungeon" or "DungeonSelect")
                {
                    await PublishActivityDisplayAsync(stream,s,"changed-activities108",changedOnly:true);
                    Task pulse03=Task.CompletedTask;
                    PulseActivity03(stream,s,ref pulse03);
                    await pulse03;
                    await RefreshWeeklyPeriodAsync(stream,s);
                    await RefreshPassViewAsync(stream,s);
                    if (s.Phase=="Town")
                    {
                        await PublishJarsAsync(stream,s,refreshOnly:true);
                        await PublishJourneyAsync(stream,s,rollover:true);
                    }
                }
                // 过时后就近复用原来的返城处理。已通关待入账时保留重试。
                if (s.ForestRun is {Won:false} timedRun && timedRun.Clock.IsRunning &&
                    !timedRun.Timely && timedRun.Matches(s) && s.Phase=="Dungeon" && CurrentPlayer(s))
                {
                    await ActivityFeedbackAsync(stream,s,"精灵之森 · 本关时间已到，未扣奖励次数，请回城后重新挑战。");
                    goto case 42;
                }
			}
			break;
        case 585:
            await LoginReportAsync(stream, s, remote, body);
            break;
        case 100:
            await RenamePetAsync(stream,s,body);
            break;
		case 105:
			await SendAsync(stream, s, 0, 9, NativePartyInfo(s), "party-info9");
			break;
        case 197: case 198: case 368: case 439: case 1932:
            await SaveNativeOptionsAsync(stream,s,op,body);
            break;
		case 18:
			await HandleDeleteItemAsync(stream, s, body);
			break;
		case 22:
			await HandleSellAsync(stream, s, body);
			break;
		case 26:
		case 235:
			await HandleDisassembleAsync(stream, s, body, op);
			break;
        case 9:
            await NativeStaminaAsync(stream,s,body);
            break;
        case 897:
            await NativeDevilUseAsync(stream,s,body);
            break;
        case 451:
            await ChangeAvatarOptionAsync(stream,s,body);
            break;
        case 99:
            await HandleAvatarCraftAsync(stream,s,body);
            break;
        case 1113:
            await HandleAbsoluteAvatarFormAsync(stream,s,body);
            break;
        case 338:
            await HandleNativeOrbFormAsync(stream,s,body);
            break;
        case 490:
            await HandleAvatarDyeAsync(stream,s,body);
            break;
        case 254:
            await HandleMoodSelectionAsync(stream,s,body);
            break;
        case 236: case 238: case 239: case 240: case 593: case 603:
            await HandleExpertJobAsync(stream, s, op, body);
			break;
		case 95:
			await HandleMailboxExtractAsync(stream, s, body);
			break;
		case 96:
			await HandleMailboxOpenAsync(stream, s, body);
			break;
		case 134:
			await HandleMailboxChangeStateAsync(stream, s, body);
			break;
		case 393:
			await HandleUnsealAsync(stream, s, body);
			break;
        case >=182 and <=190 or 334 when !AuctionServicesEnabled:
            await RejectClosedAuctionAsync(stream,s,op,body);
            break;
		case 182:
			await HandleAuctionAskPriceAsync(stream, s, body);
			break;
		case 183:
			await HandleAuctionRegisterAsync(stream, s, body);
			break;
		case 184:
			await HandleAuctionCancelAsync(stream, s, body);
			break;
		case 185:
			await HandleAuctionBidAsync(stream, s, body);
			break;
		case 186:
			await HandleAuctionSearchByItemAsync(stream, s, body);
			break;
		case 187:
			await HandleAuctionSearchAllAsync(stream, s, body);
			break;
		case 188:
			await HandleAuctionMyListingsAsync(stream, s, body);
			break;
		case 189:
			await HandleAuctionMyBidsAsync(stream, s, body);
			break;
		case 190:
			await HandleAuctionMyHistoryAsync(stream, s, body);
			break;
		case 334:
			await HandleAuctionBuyAsync(stream, s, body);
			break;
		case 863:
			await HandleSequentialDungeonInfoAsync(stream, s, body);
			break;
		case 1361:
			await SendAsync(stream, s, 1, 1361, Packets.Ack(), "raid-entrance-ack1361");
			await SendRaidEntranceInfoAsync(stream, s);
			break;
        case 1898:
            await UpdateOzmaSanityAsync(s,body);
            break;
		case 1353:
			await SendRaidInfoAsync(stream, s, body);
			break;
		// 这些编号在本版不承担攻坚操作。C663 成功还要读列表，C867 成功要读字符串。
		// 未提供对应玩法时走客户端已有的失败分支，不回空成功，也不改其他战局。
		case 663:
			await SendAsync(stream,s,1,op,Packets.Fail(4),"unavailable663");
			break;
		case 668:
		case 669:
		case 670:
		case 696:
		case 867:
			await SendAsync(stream,s,1,op,Packets.Fail(1),"unavailable-"+op);
			break;
		case 667:
		{
			// 本版 02E238C7 发送 U16，02F32295 处理拒绝。仅保留早期离线验证用的空请求。
			if (body.Length!=0)
			{
				await SendAsync(stream,s,1,op,Packets.Fail(1),"non-raid-command667");
				break;
			}
			if (s.Anton!=null || s.SpecialRunKind!=0 || GmPanelRates.FreeTickets && !IsModernRaidChannel(s))
			{
				await SendAsync(stream,s,1,op,Packets.Fail(20),"legacy-start-inactive667");
				break;
			}
			bool handled=IsSpecialChannel(s,115) ? await StartCosmoFiendWarAsync(stream,s,body)
				: IsSpecialChannel(s,114) ? await StartPreyRaidAsync(stream,s,body)
				: IsSpecialChannel(s,113) ? await StartSiroccoRaidAsync(stream,s,body)
				: IsSpecialChannel(s,109) ? await StartOzmaRaidAsync(stream,s,body)
				: await StartSiroccoRaidAsync(stream,s,body) || await StartPreyRaidAsync(stream,s,body)
					|| await StartCosmoFiendWarAsync(stream,s,body) || await StartOzmaRaidAsync(stream,s,body);
			if(!handled)await SendAsync(stream,s,1,op,Packets.Fail(20),"legacy-start-no-ticket667");
			break;
		}
		default:
			_log.Write($"game unknown opcode={op} from={remote} account={s.Account ?? "-"} body={body.Length} (no reply)");
			break;
		case 38:
            await RecordEventSkillAsync(stream,s,body);
            break;
        case 409:
        {
            // 02CE4721 / 02CE4A46 报送任务号和三个增量。02FFE61F 在失败时也取回任务号。
            // 6539 会在满级登录时自动报 1,0,0。只能回读，不能据此计次或代交称号。
            uint titleId=body.Length>=4 ? BitConverter.ToUInt32(body,0) : 0;
            if (titleId==6539 && body.Length==10 && BitConverter.ToUInt16(body,4)==1 &&
                BitConverter.ToUInt32(body,6)==0 && CurrentPlayer(s) && s.Phase=="Town" &&
                s.Selected is { Level: >=10 } titleRow)
            {
                // 达标仍以 RecordTitleReturn 核定的地下城回城记录为准。全零会提示获得成就。
                ushort left=CharStore.GetCompletedQuests(titleRow).Contains(titleId)
                    ? (ushort)0 : checked((ushort)TitleBook.Remaining(titleRow,titleId));
                await SendAsync(stream,s,1,409,[1,..BitConverter.GetBytes(titleId),..BitConverter.GetBytes(left),0,0,0,0],
                    "title-return-progress409");
            }
            else
                await SendAsync(stream,s,1,409,[..Packets.Fail(20),..BitConverter.GetBytes(titleId)],
                    "title-progress-unsupported409");
            break;
        }
        case 433:
        {
            // 冒险团旧远征队的在途记录，不是阿拉德冒险佣兵名册。原表地区 1..6。
            // 01C200E5 写 U8 数量和地区号；01C1DEF1 数量为 0 时直接刷新远征页。
            bool expeditionQuery=s.Authed && !string.IsNullOrEmpty(s.Account) &&
                (s.Phase=="CharacterList" && s.Selected==null || s.Phase=="Town" && CurrentPlayer(s)) &&
                body.Length is >=2 and <=7 && body[0]==body.Length-1;
            int areas=0;
            for(int i=1;expeditionQuery && i<body.Length;i++)
            {
                int area=body[i];
                if(area is <1 or >6 || (areas&(1<<area))!=0)expeditionQuery=false;
                else areas|=1<<area;
            }
            // 本机未承接旧版派遣，不虚构任何在途队伍、剩余时间或奖励。
            await SendAsync(stream,s,1,433,expeditionQuery ? new byte[]{1,0} : Packets.Fail(20),
                expeditionQuery ? "adventure-expeditions-empty433" : "adventure-expeditions-rejected433");
            break;
        }
        case 1499:
        {
            // 03AA5BE2 登录时预取前三名，03AA612E 月度公会排名面板按筛选和页码获取。
            // 02FF197F 读类型、两个 U16，第三项为记录数，每条 80 字节。
            // 单机没有已结算的月榜。本地公会、成员和贡献不能当成已结算名次。
            bool rankings=CurrentPlayer(s) && s.Phase=="Town" && body.Length==4 &&
                (body is [1,0,1,0] || body[0]==0 && body[1]<=1 && BitConverter.ToUInt16(body,2)>0);
            await SendAsync(stream,s,1,1499,rankings ? new byte[]{1,body[0],0,0,0,0} : Packets.Fail(20),
                rankings ? "guild-monthly-empty1499" : "guild-monthly-rejected1499");
            break;
        }
		case 1256:
		case 1270:
		case 1314:
		case 1929:
		case 1957:
		case 1959:
			break;
		}
	}

	public static bool SharesTown(GameSession a, GameSession b)
	{
        // Town38/area1 is each character's private Seria room. Membership
        // in the same party does not grant shared scene visibility there.
        if ((a.Town == 38 && a.Area == 1) || (b.Town == 38 && b.Area == 1)) return false;
		if (a != b && a.Selected != null && b.Selected != null && a.Stream != null && b.Stream != null && a.Phase == "Town" && b.Phase == "Town" && a.GamePort == b.GamePort && a.Town == b.Town)
		{
			return a.Area == b.Area;
		}
		return false;
	}

	public static byte[] TownAreaUsers(GameSession owner, IEnumerable<GameSession> others)
	{
		GameSession[] array = (from s in new GameSession[1] { owner }.Concat(others)
			where s.Selected != null
			select s).ToArray();
		List<byte> list = new List<byte>();
		Wire.PutU32(list, owner.Town);
		list.Add((byte)owner.Area);
		Wire.PutU16(list, checked((ushort)array.Length));
		GameSession[] array2 = array;
		foreach (GameSession gameSession in array2)
		{
			Wire.PutU16(list, checked((ushort)gameSession.Selected.Id));
			Wire.PutU16(list, (ushort)gameSession.X);
			Wire.PutU16(list, (ushort)gameSession.Y);
			list.Add(gameSession.Dir);
			list.Add(0);
			list.Add(1);
		}
		return list.ToArray();
	}

	private async Task SyncTownPresenceAsync(GameSession source, ushort op, byte[] body, bool disconnected = false)
	{
		await _townGate.WaitAsync();
		try
		{
			if (disconnected)
			{
				_townViews.Remove(source);
			}
			GameSession[] sessions = (from s in _online.Values.Distinct()
				where s.Selected != null && s.Stream != null
				select s).ToArray();
			GameSession[] array = sessions;
			foreach (GameSession target in array)
			{
				if (target.Phase != "Town")
				{
					_townViews.Remove(target);
					continue;
				}
				GameSession[] peers = sessions.Where((GameSession s) => SharesTown(target, s)).ToArray();
				_townViews.TryGetValue(target, out TownView value);
				HashSet<int> ids = peers.Select((GameSession s) => s.Selected.Id).ToHashSet();
				bool flag = target == source;
				if (flag)
				{
					bool flag2;
					switch (op)
					{
					case 36:
					case 42:
					case 120:
					case 132:
					case 143:
						flag2 = true;
						break;
					default:
						flag2 = false;
						break;
					}
					flag = flag2;
				}
				bool reload = flag;
				reload |= value != null && (value.Town != target.Town || value.Area != target.Area || value.Port != target.GamePort);
				HashSet<int> known = value?.Peers ?? new HashSet<int>();
				foreach (int item in known.Except(ids))
				{
					List<byte> list = new List<byte>();
					Wire.PutU16(list, (ushort)item);
					await SendToSessionAsync(target, 0, 6, list.ToArray(), $"town-peer-leave6 char={item} to={target.Selected.Id}");
                    // Always drop the cached actor on leave, even for a party member:
                    // the client clears the actor on op6, so a reunion must replay op2.
                    // (2026-11-29 room-switch fix: same-party exemption kept the actor
                    // cached and op2 was skipped on reunion, leaving the peer invisible.)
                    if (_online.TryGetValue(item,out var departed) && SameActiveParty(target,departed))
                    {
                        _log.Write($"DIAG town-peer-replay id={target.Selected.Id} peer={item} party={target.PartyId}");
                        await SendTownPeerInfoAsync(target, departed);
                        await RefreshPartyEndpointsAsync(target, includeHosts: false);
                        await SendToSessionAsync(target, 0, 9, NativePartyInfo(target, refresh: true), $"party-keep9 self={target.Selected.Id} peer={item}");
                        target.LastUdpHostSlot = byte.MaxValue;
                        await SendPartyHostAsync(target, _parties.Members(target.PartyId));
                    }
                    target.KnownTownActors.TryRemove(item,out _);
				}
				foreach (GameSession peer in peers.Where((GameSession s) => reload || !known.Contains(s.Selected.Id)))
				{
                    if (!SameActiveParty(target,peer) || !target.KnownTownActors.ContainsKey(peer.Selected.Id))
                        await SendTownPeerInfoAsync(target,peer);
				}
				if ((reload || !known.SetEquals(ids)) && (ids.Count > 0 || known.Count > 0))
				{
					await SendToSessionAsync(target, 0, 24, TownAreaUsers(target, peers), $"town-peers24 self={target.Selected.Id} peers=[{string.Join(",", ids)}] port={target.GamePort}");
				}
				_townViews[target] = new TownView(target.Town, target.Area, target.GamePort, ids);
			}
			if (disconnected || (op != 35 && op != 623) || (op == 35 ? body.Length != 7 : body.Length != 13) || !(source.Phase == "Town") || !(source.Selected != null))
			{
				return;
			}
            // Do not broadcast the previous room's floor coordinates to the
            // destination after the exit or a rejected trailing step.
            if (source.SeriaDoorSentUntil!=0 &&
                (source.X!=BitConverter.ToUInt16(body,0) || source.Y!=BitConverter.ToUInt16(body,2))) return;
			List<byte> move = new List<byte>();
			Wire.PutU16(move, (ushort)source.Selected.Id);
			move.AddRange(body.AsSpan(0, 7).ToArray());
			foreach (GameSession item2 in sessions.Where((GameSession s) => SharesTown(source, s)))
			{
				await SendToSessionAsync(item2, 0, 22, move.ToArray(), $"town-peer-position22 char={source.Selected.Id} to={item2.Selected.Id}");
			}
		}
		finally
		{
			_townGate.Release();
		}
	}
}

















