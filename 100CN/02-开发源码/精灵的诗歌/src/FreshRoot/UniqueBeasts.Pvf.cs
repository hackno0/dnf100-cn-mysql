#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CN100.Mods;

namespace FreshRoot;

internal readonly record struct BeastKind(byte Number,int DelayMs);

// The 8 pieces are hat, hair, face, coat, pants, shoes, breast, waist.
// CN100: part set 4 also includes 112 pieces without a unique avatar type.
// Neither rarity nor the motion/effect set number identifies a beast.
internal static class UniqueBeasts
{
    private static readonly Dictionary<long,BeastKind> Native=NativeParts();
    private static Dictionary<long,BeastKind> NativeParts()
    {
        var all=new Dictionary<long,BeastKind>();
        void Add(byte type,params int[] parts)
        {
            foreach (var id in parts) all.Add(id,new(type,1000));
        }
        Add(0, 401550200, 401560131, 401570102, 401500166, 401510139, 401540136, 401520115, 401530109);
        Add(1, 412550191, 412560117, 412570083, 412500150, 412510124, 412540125, 412520109, 412530101);
        Add(2, 403550175, 403560108, 403570084, 403500144, 403510120, 403540116, 403520095, 403530089);
        Add(3, 402550183, 402560111, 402570076, 402500148, 402510120, 402540120, 402520102, 402530093);
        Add(4, 404550176, 404560106, 404570082, 404500143, 404510118, 404540115, 404520094, 404530088);
        Add(5, 405550179, 405560107, 405570076, 405500143, 405510116, 405540115, 405520097, 405530088);
        Add(6, 407550190, 407560122, 407570097, 407500158, 407510134, 407540130, 407520109, 407530103);
        Add(7, 406550189, 406560116, 406570081, 406500153, 406510123, 406540124, 406520106, 406530096);
        Add(8, 408550171, 408560102, 408570082, 408500144, 408510114, 408540111, 408520090, 408530084);
        Add(9, 415550243, 415560190, 415570170, 415500208, 415510189, 415540190, 415520177, 415530186);
        Add(10, 409550180, 409560110, 409570076, 409500148, 409510118, 409540081, 409520099, 409530090);
        Add(11, 413550314, 413560250, 413570225, 413500280, 413510255, 413540255, 413520234, 413530235);
        Add(12, 414550264, 414560215, 414570202, 414500236, 414510221, 414540218, 414520196, 414530205);
        Add(13, 416550202, 416560155, 416570146, 416500171, 416510159, 416540157, 416520144, 416530154);
        Add(14, 401550235, 401560163, 401570127, 401500203, 401510172, 401540172, 401520151, 401530138);
        Add(15, 412550223, 412560147, 412570106, 412500183, 412510155, 412540159, 412520143, 412530128);
        Add(16, 403550206, 403560137, 403570106, 403500176, 403510150, 403540149, 403520128, 403530115);
        Add(17, 402550213, 402560139, 402570097, 402500179, 402510149, 402540152, 402520134, 402530118);
        Add(18, 404550206, 404560134, 404570103, 404500174, 404510147, 404540147, 404520126, 404530113);
        Add(19, 405550209, 405560135, 405570097, 405500174, 405510145, 405540147, 405520129, 405530113);
        Add(20, 407550220, 407560150, 407570118, 407500189, 407510163, 407540162, 407520141, 407530128);
        Add(21, 406550223, 406560148, 406570106, 406500188, 406510156, 406540160, 406520142, 406530125);
        Add(22, 408550201, 408560130, 408570103, 408500175, 408510143, 408540143, 408520122, 408530109);
        Add(23, 415550275, 415560220, 415570193, 415500241, 415510220, 415540224, 415520211, 415530213);
        Add(24, 409550210, 409560138, 409570097, 409500179, 409510147, 409540113, 409520131, 409530115);
        Add(25, 413550346, 413560280, 413570248, 413500313, 413510286, 413540289, 413520268, 413530262);
        Add(26, 414550296, 414560245, 414570225, 414500269, 414510252, 414540252, 414520230, 414530232);
        Add(27, 416550234, 416560185, 416570169, 416500204, 416510190, 416540191, 416520178, 416530181);
        return all;
    }

    internal static BeastKind? Worn(CharRow? row)
    {
        if (row==null) return null;
        var avatars=CharStore.GetWornAvatars(row);
        if (avatars.Count<8) return null;
        var equipment=CharStore.GetEquipment(row);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int bits=0;
        BeastKind? selected=null;
        foreach (var item in avatars)
        {
            int slot=item.Slot;
            if (slot is <0 or >=8) continue;
            if ((bits&(1<<slot))!=0 ||
                !Native.TryGetValue(item.ItemId,out var type) &&
                !ModCatalog.Beasts.TryGetValue(item.ItemId,out type)) return null;
            if (selected.HasValue && type.Number!=selected.Value.Number ||
                CharStore.AvatarWornSlot(item.ItemId)!=slot ||
                !AvatarOptionRules.CanWear(row,item.ItemId,item.Ability) ||
                Packets.AvatarExpiry(item.Period,item.PurchasedAt,now).AvatarValue==uint.MaxValue ||
                !equipment.Any(p=>p.EquipSlot==slot && p.ItemId==item.ItemId)) return null;
            bits|=1<<slot;
            selected=type;
        }
        return bits==255 ? selected : null;
    }

    // The v1 compiled rules supply the registered avatar IDs, jobs and options
    // but not the type. Read only the matching committed list and PVF entries,
    // with their recorded digest. Neither author worktrees nor pending changes
    // are an alternative source. A missing optional file disables its effect.
    private static readonly Regex Entry=new(
        @"(?m)^[ \t]*([0-9]{1,10})[ \t]+\x60([^\x60\r\n]+)\x60[ \t]*\r?$",
        RegexOptions.CultureInvariant);
    private static readonly Regex Type=new(@"(?m)^\[unique avatar type\]\s+([0-9]{1,3})\s*$");
    private static readonly Regex Cooldown=new(@"(?m)^\[cooldown time\]\s+([0-9]{1,7})\s*$");

    private static string? Script(string folder,Dictionary<string,JsonElement> files,string key)
    {
        if (!files.TryGetValue(key,out var item)) return null;
        string? path=item.GetProperty("Path").GetString();
        if (string.IsNullOrEmpty(path) || Path.IsPathRooted(path) ||
            path.Contains(':') || path.Split('/','\\').Any(x=>x is "" or "." or "..")) return null;
        string full=Path.GetFullPath(Path.Combine(folder,path));
        if (!full.StartsWith(folder+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) return null;
        long size=item.GetProperty("Size").GetInt64();
        if (size is <=0 or >16777216 || !File.Exists(full) || new FileInfo(full).Length!=size) return null;
        var bytes=File.ReadAllBytes(full);
        if (bytes.LongLength!=size || !string.Equals(item.GetProperty("Hash").GetString(),
                Convert.ToHexString(SHA256.HashData(bytes)),StringComparison.OrdinalIgnoreCase)) return null;
        return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
    }

    // FolderName is assigned by the launcher on import. Only legacy entries
    // without a folder name live under the Id. Never search sibling copies.
    private static string? CommittedFolder(string home,JsonElement pack,Guid id)
    {
        var name=id.ToString("N");
        if (pack.TryGetProperty("FolderName",out var entry) && entry.ValueKind!=JsonValueKind.Null)
        {
            if (entry.ValueKind!=JsonValueKind.String || entry.GetString() is not { Length: >0 and <=64 } value ||
                value.Trim()!=value || value.EndsWith('.') || value.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
                value.Contains('/') || value.Contains('\\') || value.Contains(':')) return null;
            name=value;
        }
        var works=Path.Combine(home,"作品");
        var folder=Path.Combine(works,name);
        if (!Directory.Exists(folder) ||
            (File.GetAttributes(works)&FileAttributes.ReparsePoint)!=0 ||
            (File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0) return null;
        return folder;
    }

    internal static Dictionary<long,BeastKind> Registered(string home,JsonElement root,ModRules rules)
    {
        var result=new Dictionary<long,BeastKind>();
        if (rules.Avatars.Count==0) return result;
        foreach (var pack in root.GetProperty("Packs").EnumerateArray())
        {
            try
            {
                if (!pack.GetProperty("Enabled").GetBoolean() ||
                    !Guid.TryParseExact(pack.GetProperty("Id").GetString(),"N",out var id)) continue;
                if (pack.TryGetProperty("RepairKey",out var repair) && repair.ValueKind!=JsonValueKind.Null) continue;
                var folder=CommittedFolder(home,pack,id);
                if (folder==null) continue;
                var files=new Dictionary<string,JsonElement>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in pack.GetProperty("Files").EnumerateArray())
                {
                    if (f.GetProperty("Kind").GetString() is not ("merge" or "pvf")) continue;
                    var key=f.GetProperty("Path").GetString()?.Replace('\\','/');
                    if (key!=null) files[key]=f;
                }
                var list=Script(folder,files,"merge/list/equipment.lst");
                if (list==null) continue;
                var added=new Dictionary<int,BeastKind>();
                var beasts=Script(folder,files,"merge/uniquebeast/uniquebeast.lst");
                if (beasts!=null)
                foreach (Match entry in Entry.Matches(beasts))
                {
                    if (!int.TryParse(entry.Groups[1].Value,out int code) || code is <28 or >127) continue;
                    var path=entry.Groups[2].Value.Replace('\\','/');
                    if (!path.EndsWith(".ub",StringComparison.OrdinalIgnoreCase)) continue;
                    if (!path.StartsWith("uniquebeast/",StringComparison.OrdinalIgnoreCase)) path="uniquebeast/"+path;
                    var script=Script(folder,files,"pvf/"+path);
                    if (script==null || !int.TryParse(Cooldown.Match(script).Groups[1].Value,out int delay))continue;
                    added[code]=new((byte)code,delay);
                }
                foreach (Match line in Entry.Matches(list))
                {
                    if (!long.TryParse(line.Groups[1].Value,out var item) ||
                        !rules.Avatars.ContainsKey(item) || Native.ContainsKey(item)) continue;
                    var path=line.Groups[2].Value.Replace('\\','/');
                    if (!path.EndsWith(".equ",StringComparison.OrdinalIgnoreCase)) continue;
                    if (!path.StartsWith("equipment/",StringComparison.OrdinalIgnoreCase))path="equipment/"+path;
                    var equip=Script(folder,files,"pvf/"+path);
                    if (equip==null || !int.TryParse(Type.Match(equip).Groups[1].Value,out int code)) continue;
                    if (code is >=0 and <28) result[item]=new((byte)code,1000);
                    else if (added.TryGetValue(code,out var kind)) result[item]=kind;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                or InvalidOperationException or KeyNotFoundException or FormatException or JsonException)
            {
                // An optional extension must not prevent loading original sets or other packs.
                continue;
            }
        }
        return result;
    }
}
