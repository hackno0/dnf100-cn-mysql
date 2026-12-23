#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal static bool PcRestProtected(CharRow row, DateTimeOffset now)
    {
        using var doc=JsonDocument.Parse(row.StateJson);
        return doc.RootElement.TryGetProperty("pc_rest_guard_until",out var t) &&
            t.ValueKind==JsonValueKind.Number && t.TryGetInt64(out var until) && until>now.ToUnixTimeMilliseconds();
    }

    internal static int RestSeconds(CharRow row)
    {
        if (!row.StateJson.Contains("\"town_rest_seconds\"",StringComparison.Ordinal)) return 0;
        using var doc=JsonDocument.Parse(row.StateJson);
        return doc.RootElement.TryGetProperty("town_rest_seconds",out var v) &&
            v.ValueKind==JsonValueKind.Number && v.TryGetInt32(out int n) ? Math.Clamp(n,0,600) : 0;
    }

    private static string WithRest(CharRow row,int seconds)
    {
        var state=JsonNode.Parse(row.StateJson)!.AsObject();
        if (seconds>0) state["town_rest_seconds"]=Math.Min(600,seconds);
        else state.Remove("town_rest_seconds");
        return state.ToJsonString();
    }

    internal CharRow? SaveTownRest(CharRow row,int seconds) =>
        RestSeconds(row)==seconds ? row : CommitCharacterState(row,WithRest(row,seconds));

    internal CharRow? FreeTownRest(CharRow row,DateTimeOffset at)
    {
        if (RestSeconds(row)==0) return null;
        string state=WithRest(row,0);
        return CommitService(row,at,current=>
            current.FreeStaminaUntil<=at.ToUnixTimeSeconds() || current.StaminaUsed is <0 or >=10 ? null :
            new(current with {StaminaUsed=current.StaminaUsed+1},state));
    }

}

public sealed partial class GameServer
{
    // Keep the remaining duration, not a wall-clock expiry. Only the time
    // spent in Town counts. No player state is rewritten on login.
    private sealed class TownRest
    {
        internal int Character;
        internal long LeftMs;
        internal long Tick;
        internal bool Running;
        internal int Display;
        internal int Current() => (int)((Math.Max(0,LeftMs-(Running ? Environment.TickCount64-Tick : 0))+999)/1000);
        internal void Reset(int n,bool running)
        {
            Tick=Environment.TickCount64;
            LeftMs=n*1000L;
            Running=n>0 && running;
            Display=n>0 ? -1 : 100;
        }
    }
    private readonly ConditionalWeakTable<GameSession,TownRest> _townRests=new();

    private TownRest RestFor(GameSession s,CharRow row)
    {
        var rest=_townRests.GetValue(s,static _=>new TownRest());
        // The same session may reload the character or return through a
        // different town. A running countdown owns elapsed time. Restore it
        // only when absent, and drop a stale timer after a committed clear.
        if (rest.Character!=row.Id ||
            (rest.LeftMs>0)!=row.StateJson.Contains("\"town_rest_seconds\"",StringComparison.Ordinal))
        {
            rest.Character=row.Id;
            rest.Reset(CharStore.RestSeconds(row),s.Phase=="Town");
        }
        return rest;
    }

    private int RestLeft(GameSession s) => s.Selected is {} row ? RestFor(s,row).Current() : 0;

    // Preserve this edition's 600 seconds of online rest, starting at 50%.
    // N4 updates the native stamina value. It is independent of fatigue.
    private static byte TownStamina(int seconds) =>
        (byte)(100-(Math.Clamp(seconds,0,600)+11)/12);

    private void LeaveRest(GameSession s,int character)
    {
        if (!_townRests.TryGetValue(s,out var rest) || rest.Character!=character) return;
        _townRests.Remove(s);
        if (rest.LeftMs<=0) return;
        var row=s.Selected?.Id==character ? s.Selected : _store.FindCharacter(character);
        if (row==null || row.AccountId!=s.Account || CharStore.RestSeconds(row)==0) return;
        if (_store.SaveTownRest(row,rest.Current()) is not {} saved) return;
        if (s.Selected?.Id==character) ApplyTicketRow(s,saved);
        else { int i=s.Roster.FindIndex(r=>r.Id==character); if (i>=0) s.Roster[i]=saved; }
    }

    private async Task UpdateTownRestAsync(Stream stream,GameSession s)
    {
        if (s.Selected is not {} row || !CurrentPlayer(s)) return;
        var rest=RestFor(s,row);
        if (rest.LeftMs<=0) return;
        int n=rest.Current();
        bool town=s.Phase=="Town";
        if (rest.Running!=town || n==0)
        {
            if (_store.SaveTownRest(row,n) is not {} saved) return;
            if (!ReferenceEquals(saved,row)) ApplyTicketRow(s,saved);
            if (n>0) rest.Reset(n,town);
        }
        byte stamina=TownStamina(n);
        if (town && rest.Display!=stamina)
        {
            await SendAsync(stream,s,0,4,new byte[]{stamina},"town-rest-stamina4");
            rest.Display=stamina;
        }
        if (n==0) rest.Reset(0,false);
    }

    private bool RetreatBeforeClear(GameSession s) =>
        CurrentPlayer(s) && s.Phase=="Dungeon" && s.DungeonEnteredAt!=default &&
        s.DungeonId!=0 && !s.SettlementStarted && !s.SettlementPublished &&
        !s.Op31Sent && !PendingClearOnExit(s) && !TutorialCatalog.IsTutorial(s.DungeonId) &&
        s.Gathering==null &&
        s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && s.SpecialPartyMode==0 && !IsAnyRaidChannel(s) &&
        s.ForestRun==null && s.AccelerationRun==null && s.GrowthRun==null && s.SoulTournament==null &&
        s.WatcherRun==null && s.SanctuaryRun==null && s.MiangRun==null && s.DarkRun==null && s.Hope==null &&
        s.DungeonId!=CharStore.RevelationDungeon && s.DungeonId!=100000151u &&
        SpecialDungeons.Find(s.DungeonId)==null;

    private void RecordRetreat(GameSession s)
    {
        if (s.Selected is not {} row || !CurrentPlayer(s) || CharStore.PcRestProtected(row,DateTimeOffset.UtcNow) ||
            _store.SaveTownRest(row,600) is not {} saved) return;
        if (!ReferenceEquals(row,saved)) ApplyTicketRow(s,saved);
        RestFor(s,saved).Reset(600,true);
    }

    // N4 and the C9 confirmation both use the native stamina setter. Never
    // reduce the six base stats as well. Reapply after a full profile refresh.
    private void ApplyTownRest(GameSession s,byte[] profile)
    {
        if (s.Selected is {} row && profile.Length>0 && RestFor(s,row) is { LeftMs: >0 } rest)
            rest.Display=-1;
    }

}
