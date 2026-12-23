#nullable enable
namespace FreshRoot;

// MOD-0003. The real-time 20-minute rotation is removed only for the seven hard
// encounters. Eligibility, tickets and individual combat clocks are separate.
internal static class AeternaHours
{
    // Only the five stationary dialogue NPCs lose their weekday rotation.
    internal static bool HimanAvailable(AeternaCN.Spawn spawn) =>
        spawn.Duration==86400 && spawn.Npc is >=400001203 and <=400001207 && spawn.Groups.Length==0;

    internal static bool AlwaysAvailable(AeternaCN.Spawn spawn) =>
        spawn.Duration==1200 && spawn.Npc==0 && spawn.Groups is [101 or 103 or 105 or 107 or 109 or 111 or 113];

    // N2014 expects an absolute target in seconds. Use consecutive display
    // intervals with no closed interval. Selection never consults this timestamp.
    internal static int DisplayUntil(AeternaCN.Spawn spawn,long now)
    {
        long offset=spawn.Minute*60L;
        return (int)System.Math.Min(int.MaxValue,
            ((now-offset)/spawn.Duration+1)*spawn.Duration+offset);
    }
}
