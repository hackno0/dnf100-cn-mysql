using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Nine CN100 entry materials declare [weekly delete item] 6.
    // These receipts use Saturday 06:00, independently of Thursday dungeon counts.
    private const string RaidBagWeek = "raid_ticket_inventory_week";
    private const string RaidCargoWeek = "raid_ticket_cargo_week";

    internal static bool RaidTicket(long id) =>
        RaidAdmission.KindOf(id)!=0;

    // additionalraidreward.etc categories 3–6, sales tabs only. Each box has
    // its own [need material] and [price]. Only the opened ticket admits a player.
    private static (uint Npc, uint Shop, int Material, int Units, int Gold) RaidBoxOffer(long box) => box switch
    {
        10306761  => (619, 274, 10158964, 3, 0),
        490014487 => (619, 274, 10312876, 30, 0),
        10309055  => (619, 274, 10158964, 2, 10000),
        490014489 => (619, 274, 10312876, 20, 10000),
        10308561  => (20478, 400000052, 10158964, 3, 50000),
        490014488 => (20478, 400000052, 10312876, 30, 50000),
        10309343  => (20478, 400000052, 10158964, 2, 10000),
        490014490 => (20478, 400000052, 10312876, 20, 10000),
        490018324 or 10316037 => (100000558, 100000334, 10312876, 30, 0),
        10316917 => (100000558, 100000334, 10312876, 18, 0),
        490021189 => (100000767, 100000372, 10312876, 30, 0),
        490021191 => (100000767, 100000372, 10312876, 18, 0),
        _ => default
    };

    internal static bool RaidEntryBox(long id) => RaidBoxOffer(id).Units != 0;
    private static bool RaidWeeklyItem(long id) => RaidTicket(id) || RaidEntryBox(id);

    internal static bool GrowthRaidMaterial(long id) =>
        RaidTicket(id) || id is 10316031 or 10316032 or 10316033 or 490021192 or 490021193
            or 10317419 or 10319615 or 10319635 or 490018223 or 490018347
            or 10306750 or 10309041 or 10308559 or 10308690;

    // The skin, conversion, pattern and gift commands have their own payloads.
    // The ordinary C44 consumable path must not throw away the source item.
    internal static bool NeedsRaidAction(long id) =>
        AssaultExchange.DedicatedAction(id) || id is 10316307 or 490021197 or 490021214 or 490024592 or 490024593
            or 490021205 or 490021206 or 490021207 or 490023186 or 490021199
            or 490021198 or 490018234 or >=490018410 and <=490018471;

    internal static string RaidTicketWeek(DateTimeOffset now)
    {
        var local=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        int days=((int)local.DayOfWeek+7-(int)DayOfWeek.Saturday)%7;
        return local.Date.AddDays(-days).ToString("yyyyMMdd",CultureInfo.InvariantCulture);
    }

    // Only previously stamped Saturday receipts authorize expiration. Old saves
    // without a date keep their existing tickets until the next inventory write.
    private static bool OldRaidWeek(string stamp) =>
        DateTime.TryParseExact(stamp,"yyyyMMdd",CultureInfo.InvariantCulture,
            DateTimeStyles.None,out var date) && date.DayOfWeek==DayOfWeek.Saturday &&
            string.CompareOrdinal(stamp,RaidTicketWeek(DateTimeOffset.UtcNow))<0;

    private static bool OldRaidBag(JsonElement state) =>
        state.TryGetProperty(RaidBagWeek,out var stamp) && stamp.ValueKind==JsonValueKind.String &&
            OldRaidWeek(stamp.GetString());

    private static bool OldRaidCargo(JsonObject state) =>
        state[RaidCargoWeek] is JsonValue v && v.TryGetValue<string>(out var stamp) && OldRaidWeek(stamp);

    private static void SetRaidWeek(JsonObject state,string key,bool present)
    {
        if (present) state[key]=RaidTicketWeek(DateTimeOffset.UtcNow);
        else state.Remove(key);
    }

    private static void CopyRaidCargoWeek(JsonObject target,JsonObject source)
    {
        if (source[RaidCargoWeek] is JsonValue stamp) target[RaidCargoWeek]=stamp.DeepClone();
        else target.Remove(RaidCargoWeek);
    }
}
