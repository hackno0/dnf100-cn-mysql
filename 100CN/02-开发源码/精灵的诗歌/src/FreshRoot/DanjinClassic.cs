namespace FreshRoot;

// Local 0510_DanjinJar. Only the 67 dated STKs are tied to this event.
// Old sealed relics, ordinary contracts and unrelated 490711072..75 stay independent.
internal static class DanjinClassic
{
    internal const ushort Event=2636;
    internal const long Jar=490711015;
    internal static bool Timed(long item) => item is
        >=490711012 and <=490711071 or >=490711076 and <=490711080 or 490711114 or 490711115;
    internal static bool Box(long item) => item is >=490711016 and <=490711024 or
        >=490711028 and <=490711031 or >=490711039 and <=490711045 or
        >=490711078 and <=490711080 or 490711114 or 490711115;
    internal static bool NoAssault(long item) => item is 490711012 or 490711013 or Jar or
        >=490711018 and <=490711036 or >=490711046 and <=490711071 or 490711076 or 490711077;
    internal static bool Targeted(long item) => item is Jar or 490711025 or 490711026 or 490711027 or
        >=490711032 and <=490711038 or >=490711046 and <=490711071 or 490711076 or 490711077;
}
