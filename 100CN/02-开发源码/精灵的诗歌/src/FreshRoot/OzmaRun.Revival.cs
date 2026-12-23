using System;

namespace FreshRoot;

public sealed partial class OzmaRun
{
    // [coin limit] applies once per combat map, independently of the
    // per-character sanity gauge. One successful paid rescue uses one.
    private uint _coinRoom;
    private int _spent;
    internal bool AllowRevival(uint dungeon,DateTimeOffset entered)
    {
        if (entered==default || !IsOzmaDungeon(dungeon))return false;
        if (dungeon is 100000592 or 100000597 or 100000602)return true;
        int cap=dungeon is >=400001551 and <=400001560 ? 10 : 4;
        return dungeon!=_coinRoom || _spent<cap;
    }

    internal void RecordRevival(uint dungeon,DateTimeOffset entered)
    {
        if (entered==default)return;
        if (_coinRoom!=dungeon){_coinRoom=dungeon;_spent=0;}
        _spent++;
    }
}
