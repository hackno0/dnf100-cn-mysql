#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace FreshRoot;

// A local server has exactly one service root. Keep the hot paths free of disk IO.
// Each dispatch observes one revision, including both validation and payment.
internal static partial class GmPanelRates
{
    internal sealed record Rules(bool enabled = false, int equipment = 100, int world = 100,
        int epic = 100, int mythic = 100, int fatigue = 1, bool freeTickets = false, bool unlimitedEntries = false);
    private sealed record Saved(int version, string revision, Rules rules);

    private static readonly object Gate = new();
    private static readonly Rules Baseline = new();
    private static readonly AsyncLocal<Rules?> Request = new();
    private static volatile Rules effective = Baseline;
    private static string? path;
    private static Rules Current => Request.Value ?? effective;
    internal static int Equipment => Current.equipment;
    internal static int World => Current.world;
    internal static int Epic => Current.epic;
    internal static int Mythic => Current.mythic;
    internal static bool FreeTickets => Current.freeTickets;
    internal static bool UnlimitedEntries => Current.unlimitedEntries;
    internal static bool FreeFatigue => Current.fatigue == 0;
    internal static int Cost(int original) => checked(original * Current.fatigue);
    internal static int Scale(int original,int percent,int max) =>
        (int)Math.Min(max, (long)original * percent / 100);

    internal readonly struct Scope : IDisposable
    {
        private readonly Rules? previous;
        internal Scope(Rules current)
        {
            previous = Request.Value;
            Request.Value = current;
        }
        public void Dispose() => Request.Value = previous;
    }
    internal static Scope Begin() => new(effective);

    internal static void Initialize(string root,FileLog log)
    {
        lock (Gate)
        {
            path = Path.Combine(Path.GetFullPath(root),"gm-rates.json");
            effective = Baseline;
            try
            {
                var data = Load();
                effective = data.rules.enabled ? data.rules : Baseline;
            }
            catch (Exception e) when (e is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                log.Write("GM 副本设置无法加载，保留原文件并使用默认规则。"+e.GetType().Name);
            }
        }
    }

    private static Rules Parse(JsonElement edit)
    {
        CheckFields(edit,"enabled","equipment","world","epic","mythic","fatigue","freeTickets","unlimitedEntries");
        return new(Flag(edit,"enabled"),Number(edit,"equipment",10000),Number(edit,"world",10000),
            Number(edit,"epic",10000),Number(edit,"mythic",10000),Number(edit,"fatigue",10),
            Flag(edit,"freeTickets"),Flag(edit,"unlimitedEntries"));
    }
    private static void CheckFields(JsonElement edit,params string[] names)
    {
        if (edit.ValueKind != JsonValueKind.Object || edit.EnumerateObject().Count()!=names.Length ||
            !names.All(n=>edit.TryGetProperty(n,out _))) throw new InvalidDataException("设置项有误，请重新打开。");
    }
    private static bool Flag(JsonElement edit,string name) =>
        edit.GetProperty(name).ValueKind switch
        {
            JsonValueKind.True=>true, JsonValueKind.False=>false,
            _=>throw new InvalidDataException("开关值无效。")
        };
    private static int Number(JsonElement edit,string name,int max) =>
        edit.GetProperty(name) is {ValueKind:JsonValueKind.Number} field &&
        field.TryGetInt32(out var value) && value>=0 && value<=max ? value :
            throw new InvalidDataException($"请输入 0 至 {max} 的整数。");

    private static Saved Load()
    {
        if (path==null) throw new InvalidOperationException("尚未加载本机服务设置。");
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
                throw new InvalidDataException("副本设置路径异常。");
            using var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if (stream.Length is <2 or >4096) throw new InvalidDataException("副本设置文件异常。");
            using var doc = JsonDocument.Parse(stream);
            var root=doc.RootElement;
            CheckFields(root,"version","revision","rules");
            if (Number(root,"version",1)!=1 ||
                root.GetProperty("revision") is not {ValueKind:JsonValueKind.String} id ||
                !Guid.TryParseExact(id.GetString(),"N",out var revision) || revision==Guid.Empty)
                throw new InvalidDataException("副本设置格式无效，已保留原件。");
            return new(1,revision.ToString("N"),Parse(root.GetProperty("rules")));
        }
        catch (FileNotFoundException) { return new(1,"new",Baseline); }
    }

    internal static object Read()
    {
        lock (Gate)
        {
            var saved=Load();
            var r=saved.rules;
            return new {r.enabled,r.equipment,r.world,r.epic,r.mythic,r.fatigue,r.freeTickets,r.unlimitedEntries,
                token=CharStore.GmToken(saved)};
        }
    }

    internal static object Write(JsonElement edit,string token)
    {
        var input=Parse(edit);
        lock (Gate)
        {
            var previous=Load();
            if (CharStore.GmToken(previous)!=token) throw new InvalidDataException("副本设置已更新，请刷新后再试。");
            var next=new Saved(1,Guid.NewGuid().ToString("N"),input);
            string temp=path+"."+next.revision+".tmp";
            bool created=false;
            try
            {
                using (var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;
                    JsonSerializer.Serialize(file,next);
                    file.Flush(true);
                }
                if (Load()!=previous) throw new InvalidDataException("副本设置已更新，请刷新后再试。");
                File.Move(temp,path!,overwrite:previous.revision!="new");
                created=false;
                if (Load()!=next) throw new IOException("副本设置回读不一致。");
                effective=input.enabled ? input : Baseline;
                return new {message=input.enabled ? "副本设置已保存。已结算的掉落、疲劳和奖励次数保持不变。" :
                    "已恢复默认副本规则，保留上次配置。"};
            }
            finally { if (created) File.Delete(temp); }
        }
    }
}
