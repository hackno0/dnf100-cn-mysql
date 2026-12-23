#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using CN100.Mods;

namespace FreshRoot;

// 持有单机服务锁时只读已提交的版本。所有礼盒、装备和商店共享这一份快照。
internal static class ModCatalog
{
    private static readonly Lazy<ModRules> Snapshot=new(Read);
    internal static ModRules Data=>Snapshot.Value;
    private static bool _stormWeek;
    private static bool _gallery;
    private static bool _outfitTiers;
    private static bool _collectionEnabled;
    internal static bool CollectionEnabled { get { _=Data; return _collectionEnabled; } }
    internal static bool GalleryEnabled { get { _=Data; return _gallery; } }
    internal static bool OutfitTiersEnabled { get { _=Data; return _outfitTiers; } }
    private static bool IsCollection(JsonElement p,bool tiersOnly)=>
        (!p.TryGetProperty("RepairKey",out var key)||key.ValueKind==JsonValueKind.Null) &&
        p.GetProperty("Enabled").GetBoolean() && p.GetProperty("Files").EnumerateArray().Any(f=>
          f.GetProperty("Kind").GetString()=="merge" && (
              f.GetProperty("Path").GetString()=="merge/string/itemshop.chn.str" &&
              f.GetProperty("Hash").GetString() is "845AC400042B460FB3DE5E11EB308FAA601410156218EA9BB2709AD3F3E828C4" or
                  "69098EE9299B99910C6CBEEFF7491BBC79FFDDB12D76514E7CB49697921B16D4" or
                  "E94A2811630A10EF492EB32F8A90D25348840F35FA3B2F84C3A08522C044A1FA" ||
              !tiersOnly && f.GetProperty("Path").GetString()=="merge/string/equipment.chn.str" &&
              f.GetProperty("Hash").GetString() is "B26228492CA8FF475F129A37D1A7E507A78C48259EAB17045688B74C8178A4EC" or
                  "70674904F34699E391099560F77811B68C33645529E5E0FD4DD6D3F3C2119A0D"));
    internal static bool StormWeekEnabled { get { _=Data; return _stormWeek; } }

    // Query only the committed, validated PVF snapshot used for this server
    // lifetime. Never infer inclusion from a launcher setting or an add-on.
    private static readonly System.Collections.Generic.HashSet<string> Repairs=new(StringComparer.Ordinal);
    internal static bool HasRepair(string key)
    {
        _=Data;
        return Repairs.Contains(key);
    }
    private static System.Collections.Generic.Dictionary<long,BeastKind> _beasts=new();
    internal static System.Collections.Generic.IReadOnlyDictionary<long,BeastKind> Beasts
    {
        get { _=Data; return _beasts; }
    }

    // 停用只撤销本包专属卡片的显示，原装备保存的卡号不变。五张本版卡始终可见。
    internal static bool ShowCard(uint id) => id!=0 && (id is not (490714347 or 490716493 or
        >=490718031 and <=490718034 or >=490718055 and <=490718058 or 490718645 or 490718646) ||
        Data.CardFame.ContainsKey(id));

    // 仅阻止已停用物品走通用药剂扣减，附魔和开盒仍须由本次规则授权。
    internal static bool ReservedConsumable(long id) => id is
        >=490716348 and <=490716354 or >=490717944 and <=490717951 or >=490718456 and <=490718462 or
        490712246 or 490712247 or 490712249 or 490712261 or 490712284 or 490712297 or 490712378 or
        490718089 or 490718426 or 490718428 or 490718446 or 490718486 or 490718507 or 490718581 or
        490719662 or >=490980010 and <=490980025 or >=490980029 and <=490980045 or 490980050 or
        490716272 or 490716309 or 490716334 or 490716381 or 490717743 or 490717908 or 490717909 or
        490717914 or 490717932 or 490718393 or 490718394 or 490718396 or 490718397 or 490718429 or
        490718454 or 490719042 or 490719162 or 490719189 or 490719191 ||
        id is >=490985001 and <=490985020 or >=490985031 and <=490985036 or 490985041 or 490985050 or 490985051 or
            >=490985061 and <=490985072 or >=490985081 and <=490985084 or >=490985091 and <=490985094 or
            >=490985101 and <=490985104 or >=490985111 and <=490985114 or
            >=490985121 and <=490985124 or >=490985131 and <=490985134 ||
        LegacyGiftPacks.Protected(id);

    // 本次合并的货币按独立作品登记，未登记时不给买卖或掉落权限。
    internal static ModRules.Coin? Coin(long item) =>
        Data.Coins!=null && Data.Coins.TryGetValue(item,out var coin) ? coin : null;

    // 停用作品后保护已有典藏币，避免被普通杂物回收价吞掉。
    internal static bool HiddenCollectionCoin(long item) => item==490985050 && Coin(item)==null;

    // 典藏专属页、至尊、普通、天空共 49 个在售礼盒及配套 24 个子盒的 [value] 均为 0。
    // 未启用时不让留存盒按普通杂物出售。旧版本及独立作者的在售商品保留原规则。
    internal static bool ProtectedCoinGift(long item)
    {
        if(item is >=490985081 and <=490985084 or >=490985091 and <=490985094 or
            >=490985101 and <=490985104 or >=490985111 and <=490985114 or
            >=490985121 and <=490985124 or >=490985131 and <=490985134)
        {
            // 只保护本页在售母盒联动的子盒，避免把独立作者的商品按本包计价。
            long parent=490985031+(item-490985081)/10;
            return !Data.Gifts.ContainsKey(item) || (Coin(490985050)!=null &&
                Data.Shop.Any(x=>x.Item==parent && x.Material==490985050));
        }
        if(item is not (490712378 or 490718507 or 490948162 or 490948161 or 490718089 or
            490719662 or 490719042 or 490717909 or 490716381 or 490718429 or
            >=490985001 and <=490985020 or >=490985031 and <=490985036 or 490985041 or
            >=490985061 and <=490985072)) return false;
        return !Data.Gifts.ContainsKey(item) || (Coin(490985050)!=null &&
            Data.Shop.Any(x=>x.Item==item && (x.Material==490985050 || item==490985041)));
    }

    // 作品勋章仅由本次规则授权，第三方作者不需要典藏包的商店、页名或文件摘要。
    internal static ModRules.Flag? Flag(long id) =>
        Data.Flags!=null && Data.Flags.TryGetValue(id,out var flag) &&
        Data.Kinds.TryGetValue(id,out var kind) && kind=="[flag]" ? flag : null;
    internal static bool HiddenFlag(long id) =>
        id is >=260923001 and <=260923317 && Flag(id)==null;

    internal static void LoadForSession(FileLog fileLog)
    {
        var rules=Data;
        if(rules.Pvf.Length>0)
            fileLog.Write($"MOD 规则已加载，礼盒 {rules.Gifts.Count}，装备 {rules.Kinds.Count}，宠物 {rules.Pets.Count}，商店条目 {rules.Shop.Count}，宝珠 {rules.Beads.Count}。");
    }

    private static ModRules Read()
    {
        string client=SoloLogin.ClientDirectory;
        string home=Path.Combine(client,"extend","100CN管理");
        if(File.Exists(Path.Combine(home,"待提交.json")))throw new InvalidDataException("上次作品切换中断，请先在 MOD 管理中恢复。");
        string path=Path.Combine(home,"清单.json");
        if(!File.Exists(path))return new();
        using var handle=File.OpenRead(path);
        using var doc=JsonDocument.Parse(handle);
        var root=doc.RootElement;
        bool active=root.GetProperty("Packs").EnumerateArray().Any(p=>p.GetProperty("Enabled").GetBoolean() &&
            p.GetProperty("Files").EnumerateArray().Any(f=>f.GetProperty("Kind").GetString() is "pvf" or "merge"));
        string? expected=root.GetProperty("AppliedPvfHash").GetString();
        if(!active && expected==null)return new();
        const string message="本机服务和已启用的作品资料不一致，请先在 MOD 管理中停用资料作品再重新启用。";
        if(!active || expected?.Length!=64 || !root.TryGetProperty("ServerRules",out var blob)
            || blob.ValueKind!=JsonValueKind.String || !blob.TryGetBytesFromBase64(out var bytes)
            || bytes.Length is <=0 or >16777216 || !root.TryGetProperty("ServerRulesHash",out var digest)
            || digest.GetString()!=Convert.ToHexString(SHA256.HashData(bytes)))
            throw new InvalidDataException(message);
        var result=JsonSerializer.Deserialize<ModRules>(bytes);
        if(result?.Version!=1 || result.Pvf!=expected)throw new InvalidDataException(message);
        if(result.Kinds.Any(p=>p.Value=="[flag]" && result.Flags?.ContainsKey(p.Key)!=true) ||
           result.Flags!=null && result.Flags.Any(p=>p.Key is <=0 or >int.MaxValue ||
                p.Value is not {Level:>=1 and <=100,Rarity:>=0 and <=9,Jobs.Length:>0,Fame:>=0 and <=65535} ||
                !result.Kinds.TryGetValue(p.Key,out var type) || type!="[flag]"))
            throw new InvalidDataException(message);
        if(result.Coins!=null && result.Coins.Any(pair=>pair.Key is <=0 or >int.MaxValue ||
                pair.Value is not {Sell:>0,DropPerTenThousand:>=0 and <=10000} ||
                !result.StackLimits.TryGetValue(pair.Key,out int cap) || cap is <1 or >65535 ||
                result.Gifts.ContainsKey(pair.Key) || result.Kinds.ContainsKey(pair.Key)) ||
           result.Shop.Any(s=>s.Cera<0 || s.Cera>0 && s.Material==0 ||
                s.Material!=0 && (result.Coins?.ContainsKey(s.Material)!=true ||
                    s.Cera==0 && !result.Gifts.ContainsKey(s.Item)) ||
                result.Coins?.ContainsKey(s.Item)==true && (s.Material!=0 || s.Limit!=result.StackLimits[s.Item])))
            throw new InvalidDataException(message);
        using var pvf=File.OpenRead(Path.Combine(client,"Script.pvf"));
        if(Convert.ToHexString(SHA256.HashData(pvf))!=expected)throw new InvalidDataException(message);
        _beasts=UniqueBeasts.Registered(home,root,result);
        _stormWeek=StormWeekly.Included(root);
        var packs=root.GetProperty("Packs").EnumerateArray();
        _outfitTiers=packs.Any(p=>IsCollection(p,true));
        _collectionEnabled=_outfitTiers || packs.Any(p=>IsCollection(p,false));
        if(_collectionEnabled)
        {
            bool Flag(string key,bool fallback=false)=>root.TryGetProperty("CollectionOptions",out var flags)
                && flags.ValueKind==JsonValueKind.Object && flags.TryGetProperty(key,out var bit)
                && bit.ValueKind is JsonValueKind.True or JsonValueKind.False ? bit.GetBoolean() : fallback;
            _gallery=Flag("Gallery",true);
            _stormWeek=Flag("Storm");
        }
        foreach(var p in root.GetProperty("Packs").EnumerateArray())
            if (p.TryGetProperty("RepairKey",out var key) && key.ValueKind==JsonValueKind.String &&
                key.GetString() is {Length:>0} name && p.GetProperty("Enabled").GetBoolean() &&
                p.GetProperty("Files").EnumerateArray().Any(f=>f.GetProperty("Kind").GetString() is "pvf" or "merge"))
                Repairs.Add(name);
        return result;
    }
}
