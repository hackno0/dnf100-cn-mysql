using System;
namespace FreshRoot;
public sealed partial class CharStore {
 // etc/raid/chn_raidresetday.etc sets fiendwar, prey, siroco and ozma to 6.
 // Keep the existing Saturday bucket. Ticket and entry writes share one commit in RaidAdmission.
 public static string PreyWeek(DateTimeOffset now) => RaidTicketWeek(now);
}
