namespace FreshRoot;

// FIX-0004. The CN100 challenge awards and their child .stk files target
// permanent account skins. Keep the voucher until a skin registration and
// its client update can actually be completed. Never consume it as a potion.
internal static class ChallengeFrames
{
    internal static int Limit(long item) => item switch
    {
        10313644 or 10313645 or 10314806 or 10315160 or 10319282 => 1, // party request 50002..50006
        10315778 => 1000, // party frame 20026
        10320167 => 1,    // party frame 20028
        _ => 0
    };
}
