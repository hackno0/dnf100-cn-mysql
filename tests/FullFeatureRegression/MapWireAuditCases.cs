using System.Reflection;
using System.Text.Json;
using FreshRoot;

internal static class MapWireAuditCases
{
    internal static void Run(string output,Action<string,Action> test,Action<bool,string> check)
    {
        var source=(Dictionary<uint,(byte X,byte Y,(ushort Actor,uint Code,byte Level,byte Type,byte Passive,byte Index)[] Monsters)>)
            typeof(Packets).GetField("StartMapRooms",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
        var failures=new List<object>();long nativeCases=0,filteredCases=0;
        test("all effective native map packets retain actor identities and stable placements",()=>{
            foreach(var (map,room) in source.OrderBy(row=>row.Key)) {
                nativeCases++;var normal=Packets.StartMap(map,123456u);
                if(normal.Length<23||BitConverter.ToUInt32(normal,14)!=map||normal.Length!=23+22*normal[18]||normal[0]!=room.X||normal[1]!=room.Y) {
                    failures.Add(new{map,reason="native map header or placement frame width"});continue;
                }
                var actors=new Dictionary<ushort,(uint Index,uint Code)>();
                for(int at=19,n=0;n<normal[18];n++,at+=22) {
                    uint index=BitConverter.ToUInt32(normal,at+2),code=BitConverter.ToUInt32(normal,at+8);ushort actor=BitConverter.ToUInt16(normal,at+6);
                    if(!actors.TryAdd(actor,(index,code)))failures.Add(new{map,actor,reason="duplicate emitted actor"});
                    if(!Packets.TryGetRoomMonster(map,actor,out uint expected,out _,out _)&&map is not (100000485 or 100000656 or 100000297)) {
                        // Known storyline APC additions are checked separately.
                        if(code!=2100&&code!=1511)failures.Add(new{map,actor,code,reason="emitted actor cannot resolve to core monster catalog"});
                    }
                }
                var killed=actors.Keys.Where((_,index)=>index%2==0).Select(actor=>(uint)actor).ToHashSet();
                var filtered=Packets.StartMap(map,123456u,killed);filteredCases++;
                if(filtered.Length!=23+22*filtered[18]||filtered[18]!=actors.Count-killed.Count)failures.Add(new{map,reason="killed actor filter count"});
                for(int at=19,n=0;n<filtered[18];n++,at+=22) {
                    ushort actor=BitConverter.ToUInt16(filtered,at+6);
                    if(killed.Contains(actor)||!actors.TryGetValue(actor,out var original)||original.Index!=BitConverter.ToUInt32(filtered,at+2)||original.Code!=BitConverter.ToUInt32(filtered,at+8))
                        failures.Add(new{map,actor,reason="revisit remapped surviving actor placement"});
                }
            }
            File.WriteAllText(Path.Combine(output,"map-native-wire.json"),JsonSerializer.Serialize(new{nativeCases,filteredCases,failures},new JsonSerializerOptions{WriteIndented=true}));
            check(failures.Count==0,"all effective original maps preserve 22-byte native placements and exact revisit actor indices");
        });
    }
}
