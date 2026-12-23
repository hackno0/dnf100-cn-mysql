using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;

namespace FreshRoot;

public sealed class GameSession
{
    internal SoloPerks Perks = SoloPerks.Legacy;
    internal uint PcRoomBuff;
	public uint SirocoChainQuest;
	public SirocoQuestChain.Layout ActiveDungeonRoute;
    internal SoulTournament SoulTournament;
    internal int AishaHintCharacter;
    internal WatcherDungeons.Run WatcherRun;
    internal Sanctuary.Run SanctuaryRun;
    internal DarkDimensionCN.Run DarkRun;
    internal (int Owner,uint Dungeon,long Entry)? WeddingEntry;
    internal AbaddonCN.Run Abaddon;
    internal GraveTowerCN.Run Grave;
    internal GriefTowerCN.Run Grief;
    internal SoulRushCN.Run SoulRush;
    internal BloodAltar Altar;
    internal DazzlementCN.Run Dazzle;
    internal DazzlementCN.Page? DazzlePage;
    internal LostLandCN.Run Land;
    internal AeternaCN.Run Expedition;
    internal AeternaCN.View ExpeditionView;
    internal readonly List<(byte Type,int Id)> RecentSkins=new();
    internal (int Character,int Slot,int Fingerprint,long At)? LastExpeditionSpeech;
    internal long LastChatTick;
    internal volatile bool TransportFailed;
    internal NeoDimensionCN.Run Neo;
    internal Guid RevelationEntry;
    internal Guid EkernEntry;
    internal Guid ElfDefensePlay;
    internal Guid ElfDefenseNotice;
    internal OperationHope.Run Hope;
	public string? Account;
    internal string? NativeOptionsAccount;

	public string? Mac;

	public bool IsLoopback;
    internal SoloLogin.Client? LoginClient;
    internal long? LoginListDue;
    internal bool LoginRejected;

	public string? AdventureGroup;
    internal (string Account, string Name)? PendingAdventureName;
    internal AdventureProgress Adventure;
    internal int AdventureOwner;
    internal int AdventureDay;
    internal long AradRefreshAt;
    internal byte AradRegion;
    internal string? LastChallengeState;
    internal ChallengeView[]? ChallengeRows;
    internal int FeaturedChallenge;
    internal GatheringRun? Gathering;
    internal EliteParty? LoadedEliteParty;
    internal int EliteOwner;
    internal bool ChallengeAwardPending;
    internal int ChallengeMasteryLevel;
    internal ulong LastMasteryExperience;

	public int Peer;

	public int GamePort;
    public bool RaidWaiting;

	public bool Authed;

	public int TicketProjectionCharacter;

    public byte[]? LastOculusCounts;
    public bool ChannelReconnect;

    public bool ChannelEntryAreaPending;
    public bool InLoginRoom;
    internal long SeriaDoorSentUntil;
    internal uint SeriaEntryTown;
    internal bool AdventureRosterSent;

    public bool EntryQuestSyncPending;

    public byte[]? AuctionSearchRequest;
    public ushort AuctionSearchOpcode=186;

    public string? RemoteAddress;

	public List<CharRow> Roster = new List<CharRow>();

	public CharRow? Selected;
    internal int AssaultPotionClears;
    internal long JoannPotion;
    internal int JoannPotionClears;
    internal long JoannReadyAt;
    internal long AssaultPotionReadyAt;
    internal long PortableAmplifyReadyAt;
    internal (int Character,byte List,ushort Slot,uint Item,ushort Material,long Until) LastRemodel;
    internal (int Character,byte List,ushort Slot,uint Item,long Until) LastLightRoll;
    internal readonly Dictionary<int,long> PotionReadyAt = new();

	public string Phase = "CharacterList";

	public uint Town = 38u;

	public uint Area;
    internal (int Owner,uint Quest,uint Town,uint Area,long Tick)? PendingStoryWalk;

	public int X = 1677;

	public int Y = 222;

	public byte Dir = 5;

	// DIAG fix-exit-return: town position before entering the dungeon, so
	// op42 returns the player to the pre-entry spot (defaults = old hardcoded
	// Elvenguard point, used only if op16 never saved a position).
	public uint PreDungeonTown = 38u;

	public uint PreDungeonArea = 2u;

	public int PreDungeonX = 131;

	public int PreDungeonY = 249;

	public byte PreDungeonDir = 5;

	// DIAG fix-boss-clear: noti 31 already sent for this dungeon run.
	internal RaidTitleProgress RaidTitles;
	public bool SettlementStarted = false;

	public bool SettlementPublished = false;
    public uint EntryPetSerial;
    internal bool MaterialRunPaid;
    public int PetFatiguePaid;
	public SettlementCardRound? CardRound;
	public int FreeCardIndex=-1, PaidCardIndex=-1;
	public bool CardScrollReady;

	// DIAG ticket507-awaken: UTC time of the last successful ticket use
	// (awakening tickets, 1000ms cooldown per S100 UseCompletionTicket).
	public DateTimeOffset LastTicketUse;
	public DateTimeOffset LastAirshipUse;
	public int AirshipUser;
	public DateTimeOffset AutoCardDue; public bool CardLayoutReady;
	public bool FreeCardClaimed;
	public bool PaidCardRevealed;

	// DIAG fix-settle31: UTC time the current dungeon run started (stamped
	// in op16). op46 uses it for the PLAY_RESULT clear time (elapsed ms).
	public DateTimeOffset DungeonEnteredAt;
    internal ushort? EpicMachineSeq;
    internal long EpicMachineFrame;
    internal readonly Queue<(int Char,ushort Op,ushort Seq,long Frame,byte[] Data)> EpicMachineOpens=new();
    internal (int Character,uint Dungeon,DateTimeOffset Entered) CombatTitleRun;
    internal readonly HashSet<(ushort Quest,ushort Sequence)> CombatTitleReports=new();
    internal ushort TrialSequence;
    internal DateTimeOffset PaidRevivalEntry;
    internal DateTimeOffset SpecialRewardEntry;
    internal byte[] LastActivityDisplay=Array.Empty<byte>();
    internal GameServer.FestivalSample? FestivalSample;
    internal (int Character,int Week,long Revision)? WeeklyView;
    internal (int Character,long Day,long Revision)? BattlePassView;
    internal GameServer.Ring? ElfRing;
    internal string? ElfRingAccount;
    internal TownBeast? Beast;
    internal GameServer.JarView? JarsShown;
    internal GameServer.JourneyView? JourneyShown;
    internal GameServer.KnightTrip? KnightTrip;
    internal long DanjinTownSpeedUntil;
    internal string? PrivilegeAccount;
    internal DateTimeOffset PrivilegeFrom, PrivilegeTo;
    internal (int Character,int Day,bool Enabled,DateTimeOffset Start)? PrivilegeView;
    internal long PrivilegeTravelReady;
    internal DateTimeOffset TracePrivilege;
    internal long PrivilegeBuffEntry;

	// DIAG fix-exit-avatar2: op2 sent on op42 exit is discarded by the client
	// mid-transition (fashion stays missing in town). Re-send it on the
	// client's first op31 after entering town, when the client is fully in
	// town and consumes the refresh.
	public bool NeedTownAvatarResend = false;

	public uint DungeonId;
    internal (int Character,uint Dungeon,long Tick,byte[] Body)? PreviousEventSkill;
    internal (int Character,uint Dungeon,uint Room,long At,int Count)? PaidSkillCubes;

    internal GrowthDungeons.Run? GrowthRun;
    internal LevelAcceleration.Run? AccelerationRun;
    internal ElfForest.Run ForestRun;
    internal (string Account,int Character,int Day)? ForestSpiceChecked;

	public byte DungeonDifficulty;

	public bool OculusMovieDone; public int OculusNotifyState=-1; public (uint Item,uint Count)[] OculusRewards=Array.Empty<(uint,uint)>();
	public (uint Item,uint Count)[] EvildomRewards=[];
	public (uint Item,uint Count)[] ExileRewards=Array.Empty<(uint,uint)>(); public (uint Item,uint Count)[] ExileTalismanRewards=Array.Empty<(uint,uint)>();
	public (uint Item,uint Count)[] BlackCrowRewards=Array.Empty<(uint,uint)>();
	internal (CharRow Row, CharStore.PurgatoryTarget Target, byte Rolled)? PendingChangeAbility;
	public (uint Item,uint Count)[] SiroccoRewards=Array.Empty<(uint,uint)>();
	public (uint Item,uint Count)[] OzmaRewards=Array.Empty<(uint,uint)>();
	public (uint Item,uint Count)[] PreyRewards=Array.Empty<(uint,uint)>();
	public CosmoFiendWarRun CosmoFiend; public (uint Item,uint Count)[] CosmoFiendRewards=Array.Empty<(uint,uint)>();
	public int MiangPlacedSlot = -1;
    internal int MiangPlacedOwner;
    internal JadeItem MiangPreview;
	public int MiangFundingPrice = 0;
	public MiangRunState? MiangRun;
	public DateTimeOffset OculusGridReplayDue; public uint OculusGridReplayMap;
	public bool SpecialPeerActorsInitialized;
    public HashSet<int> ThroneVisibleActors = new();
	public uint SpecialPeerReadyMap, SpecialPeerPublishedMap; public bool PlayerDead; public Dictionary<uint,DungeonGroundDrop> GroundDrops=new(); public uint CardEquipment; public bool WisdomLootGranted; public DungeonRewards.WisdomPlan? WisdomRewardPlan; public bool WisdomPillarInitialized; public List<(long Item,long Count)>? WisdomLootPlan; public uint WisdomBossMap; public uint MapId;

	public int Kills;

	public int Room;

	public int Op43Count;

	public HashSet<uint> PickedDrops = new HashSet<uint>();

	public HashSet<uint> RoomKills = new HashSet<uint>();

    // Only a completed load (C37) establishes a room that the client can reuse.
    internal readonly Dictionary<(byte X, byte Y), uint> LoadedRooms = new();
    internal (byte X, byte Y, uint Map)? PendingRoom;
    internal RoomLoadTiming? RoomLoad;

	// DIAG fix-cleared-room: actor IDs killed per MapId in this dungeon run.
	// A room re-entered after all its monsters died stays empty.
	public Dictionary<uint, HashSet<uint>> KilledByMap = new Dictionary<uint, HashSet<uint>>();

    // A quest object uses its PVF code. Several copies can share one map.
    internal readonly Dictionary<(uint Map, uint Code), int> DestroyedQuestObjects = new();
    internal QuestObjects.EarlyReport PendingStoryObject;
    internal uint StoryCinematicQuest;

	public bool Op31Sent;

	public uint PartyId;
    internal OrdinaryPartyRun? OrdinaryRun;
    public ushort SpecialPartyMode;
    public int SpecialRunMembers; public uint SpecialRunPartyId; public byte SpecialRunKind; public EvildomRun Evildom; public OculusRun Oculus;
    public int SpecialRunInitialMembers;
    internal int SpecialRunStartedMembers=>SpecialRunInitialMembers>0?SpecialRunInitialMembers:SpecialRunMembers;
	public OzmaRun? Ozma;
	public PreyRun? Prey;
	public AntonRaid? Anton;
	public Guid AntonVisitToken;
	public ExileRun? Exile;
	public BlackCrowRun? BlackCrow;
	public SiroccoChallengeRun? SiroccoChallenge;
	public SiroccoRun? Sirocco;

    public readonly ConcurrentDictionary<int,byte> KnownTownActors = new();

	public Stream? Stream;

    internal long LastPassBonusAt;

	public readonly SemaphoreSlim SendLock = new SemaphoreSlim(1, 1);

	public PartyUdp.UdpEndpoint? UdpEndpoint;

	public byte? LastUdpHostSlot;

	public List<uint> AcceptedQuests = new List<uint>();

	public bool BackpackInitSent;

    public bool TownAvatarRefreshPending;

	internal readonly Dictionary<ushort, int> InteractionTraceCounts = new();

	public ushort Seq;
}

