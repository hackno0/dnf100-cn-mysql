#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// A character's last public area is independent of account and channel selection.
// Never persist an instance, an event scene or an arbitrary dungeon return packet.
internal sealed partial record TownResume(uint Town,uint Area,int X,int Y,byte Dir)
{
    internal const string Key="last_public_town";

    // A queued room movement has no scene ID. Only discard a doorway sample
    // if it cannot be a street position. Unknown areas keep normal movement.
    internal static bool OutsideStreet(uint town,uint area,int x,int y) =>
        (Regions.TryGetValue((town,area),out var region) ||
         PrivilegeOnly.TryGetValue((town,area),out region)) &&
        !region.Walkable.Any(b=>x>=b.X && x<=b.X+b.Width && y>=b.Y && y<=b.Y+b.Height);

    internal bool Allowed(CharRow row)
    {
        if(Dir>7 || X<=0 || Y<=0 || !Regions.TryGetValue((Town,Area),out var rule) ||
           row.Level<rule.Level || !rule.Walkable.Any(b=>X>=b.X && X<=b.X+b.Width && Y>=b.Y && Y<=b.Y+b.Height))
            return false;
        return rule.Quest==0 || QuestCatalog.EffectiveCompleted(row).Contains(rule.Quest);
    }

    // FIX-0010. etc/seriaroom/seriaroomwarpinfo.etc supplies the exit for each
    // remembered public town. Keep 6,20,30,54 clear of the return trigger or
    // an unwalkable point across their map phases. Never reuse street coordinates.
    internal TownResume? SeriaExit(CharRow row)
    {
        if (!Allowed(row)) return null;
        if (Town is 17 or 60 or 92)
        {
            var done=QuestCatalog.EffectiveCompleted(row);
            // TWN exceptions and alternative prerequisites are not single-quest rules.
            if (Town==17 && done.Contains(6359u) ||
                Town==60 && !done.Contains(6201u) && !done.Contains(6212u) ||
                Town==92 && !done.Contains(12353u) && !done.Contains(12363u)) return null;
        }
        TownResume? door=Town switch
        {
            6 => new(Town,0,886,204,5),
            9 => new(Town,0,215,210,5),
            11 => new(Town,0,2012,220,5),
            14 => new(Town,0,321,212,5),
            17 => new(Town,1,1320,190,5),
            20 => new(Town,1,830,213,5),
            22 => new(Town,1,929,220,5),
            30 => new(Town,1,750,253,5),
            31 => new(Town,1,1841,219,5),
            39 => new(Town,0,582,177,5),
            40 => new(Town,0,470,180,5),
            41 => new(Town,1,200,110,5),
            42 => new(Town,0,143,214,5),
            43 => new(Town,0,1177,482,5),
            46 => new(Town,0,573,87,5),
            54 => new(Town,1,1050,494,5),
            60 => new(Town,1,1275,168,5),
            70 => new(Town,1,1320,190,5),
            80 => new(Town,0,1242,220,5),
            92 => new(Town,0,811,180,5),
            _ => null
        };
        return door!=null && door.Allowed(row) ? door : null;
    }

    internal static TownResume? Read(CharRow row)
    {
        try
        {
            using var json=JsonDocument.Parse(row.StateJson);
            return json.RootElement.ValueKind==JsonValueKind.Object &&
                   json.RootElement.TryGetProperty(Key,out var location) &&
                   location.ValueKind==JsonValueKind.Object ? location.Deserialize<TownResume>() : null;
        }
        catch(JsonException) { return null; }
    }
}

public sealed partial class CharStore
{
    internal CharRow? RememberTown(CharRow expected,TownResume position)
    {
        if(!position.Allowed(expected) || TownResume.Read(expected)==position)return expected;
        var root=JsonNode.Parse(expected.StateJson)!.AsObject();
        root[TownResume.Key]=JsonSerializer.SerializeToNode(position);
        // Commit only if this character still has precisely the state we read.
        return CommitCharacterState(expected,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private bool CanUseTownResume(GameSession s,uint town) =>
        LoginChannelType(s)==22 && s.SpecialRunKind==0 &&
        (!BladeSongRestricted(s) || BladeSongRestrictions.TownAllowed(town));

    // new_Elvengard.map places the default exit around (622,196), inside
    // the 571,172,210,80 landing zone (native C36 can round down a pixel).
    // C623 need not report the last step into the doorway. Match the arrival
    // instead, only on the first departure from an ordinary login room.
    private void ResolveLoginRoomExit(GameSession s,uint fromTown,uint fromArea,byte[] body)
    {
        if (!s.InLoginRoom || fromTown!=38 || fromArea!=1 || s.Town!=38 || s.Area!=0 ||
            s.X is <570 or >781 || s.Y is <171 or >252 ||
            body.Length>=20 && BitConverter.ToUInt32(body,16) is not (0 or uint.MaxValue) ||
            s.Phase!="Town" || s.Selected is not {} row || !CurrentPlayer(s) ||
            !CharStore.IsTutorialFinished(row) || TownResume.Read(row) is not {} last ||
            !CanUseTownResume(s,last.Town) || last.SeriaExit(row) is not {} exit) return;

        s.Town=exit.Town; s.Area=exit.Area; s.X=exit.X; s.Y=exit.Y; s.Dir=exit.Dir;
        _log.Write($"DIAG login-room-exit char={row.Id} town={s.Town}/{s.Area} xy={s.X},{s.Y}");
    }

    // new_seria_room.map: the bottom portal occupies (363,327,150,40).
    // Common/(r)Gate_Seria.map lets the final movement sample run as far as
    // y=372. A client can stop on that rim without sending C36 at all.
    private static bool OnSeriaMat(int x,int y) => x is >=363 and <513 && y is >=327 and <=372;

    private bool AtSeriaDoor(GameSession s) =>
        s.Town==38 && s.Area==1 && s.Phase=="Town" && s.BackpackInitSent &&
        OnSeriaMat(s.X,s.Y) && !s.ChannelEntryAreaPending &&
        s.PendingStoryWalk==null && CurrentPlayer(s) && CanUseTownResume(s,38) &&
        CharStore.IsTutorialFinished(s.Selected!);

    private static bool LateSeriaStep(GameSession s,int x,int y) =>
        s.SeriaDoorSentUntil!=0 && s.Phase=="Town" && !(s.Town==38 && s.Area==1) &&
        OnSeriaMat(x,y) && s.SeriaDoorSentUntil>Environment.TickCount64 &&
        TownResume.OutsideStreet(s.Town,s.Area,x,y);

    // Send the area on the movement that reaches the exit. The normal
    // per-command presence sync will see the new scene on this same frame.
    private async Task ExitSeriaDoorAsync(Stream stream,GameSession s)
    {
        var row=s.Selected!;
        var exit=new TownResume(38,0,622,196,5);
        if (TownResume.Read(row) is {} last && (s.InLoginRoom || s.SeriaEntryTown==last.Town) &&
            CanUseTownResume(s,last.Town) && last.SeriaExit(row) is {} home) exit=home;

        _log.Write($"DIAG seria-door from={s.X},{s.Y} target={exit.Town}/{exit.Area} xy={exit.X},{exit.Y}");
        s.Town=exit.Town; s.Area=exit.Area; s.X=exit.X; s.Y=exit.Y; s.Dir=exit.Dir;
        s.SeriaEntryTown=0;
        s.SeriaDoorSentUntil=Environment.TickCount64+2000;
        RememberPublicTown(s);
        await SendTownAreaAsync(stream,s);
    }

    private static bool LateSeriaDoor(GameSession s,byte[] body) =>
        s.SeriaDoorSentUntil>Environment.TickCount64 && body.Length==21 &&
        BitConverter.ToUInt32(body,10)==38 && body[14]==1 && BitConverter.ToUInt32(body,16) is 0 or uint.MaxValue &&
        BitConverter.ToUInt32(body,0)==38 && body[4]==0 &&
        BitConverter.ToUInt16(body,5) is >=570 and <=781 && BitConverter.ToUInt16(body,7) is >=171 and <=252;

    // Persist on a confirmed transition and when leaving town, not on each movement.
    // The previous area stays available during special channels or an interrupted dungeon.
    private void RememberPublicTown(GameSession s)
    {
        if(s.Town!=38 || s.Area!=1) s.InLoginRoom=false;
        if(s.Phase!="Town" || s.Selected is not {} row || !CurrentPlayer(s) ||
           !CanUseTownResume(s,s.Town))return;
        try
        {
            var saved=_store.RememberTown(row,new(s.Town,s.Area,s.X,s.Y,s.Dir));
            if(saved==null)
            {
                _log.Write($"DIAG town-resume unchanged char={row.Id} reason=write-conflict");
                return;
            }
            if(ReferenceEquals(saved,row))return;
            s.Selected=saved;
            int i=s.Roster.FindIndex(c=>c.Id==row.Id);
            if(i>=0)s.Roster[i]=saved;
        }
        catch(Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            _log.Write($"DIAG town-resume skipped char={row.Id} reason={ex.GetType().Name}");
        }
    }
}
