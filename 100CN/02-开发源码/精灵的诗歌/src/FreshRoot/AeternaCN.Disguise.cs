#nullable enable
namespace FreshRoot;

internal static partial class AeternaCN
{
    internal static bool DisguisePotion(long item) => item is >=490019631 and <=490019634;

    // The original client chooses exactly one entry from [int data] after the C44 reply.
    // Preserve the start of the effect. Re-announcing the actor must not extend its lifetime.
    internal sealed record Disguise(int Potion,int Monster,long UsedAt)
    {
        internal bool Waiting(long now) => Monster==0 && now-UsedAt is >=0 and <10000;
        internal bool Active(long now) => Monster>0 && now-UsedAt is >=0 and <300000;

        internal Disguise? Pick(int item,int monster,long now)
        {
            if(!Waiting(now) || item!=Potion) return null;
            bool allowed=item switch
            {
                490019631 => monster is 407001438 or 407001439 or 407001440 or 407001441,
                490019632 => monster is 407001443 or 407001445 or 407001449 or 407001451,
                490019633 => monster is 407001453 or 407001456 or 407001457 or 407001459 or 407001465 or 407001468,
                490019634 => monster is 407001470 or 407001472 or 407001473 or 407001474 or
                    407001476 or 407001477 or 407001479 or 407001482,
                _ => false
            };
            return allowed ? this with {Monster=monster} : null;
        }
    }
}
