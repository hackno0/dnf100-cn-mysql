using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed partial class LauncherWindow
{
    // 只编辑快捷助手设置中已有的功能开关。键位、面板入口及角色的出售品质不由页面写入。
    private async Task HandleShortcutsAsync(string action)
    {
        if (IsDisposed || !initialized) return;
        bool saving = action.StartsWith("shortcuts:save:", StringComparison.Ordinal);
        if (action != "shortcuts:load" && !saving) return;
        void Error(string message) => Send(JsonSerializer.Serialize(new { type = "shortcuts", error = message }));
        if (busy || exitRequested)
        {
            Error("启动器正在处理其他操作，请稍后重新读取。");
            return;
        }
        try
        {
            string file = game.ShortcutFile;
            int sequence=loadSequence;
            var prefs = await Task.Run(() => ShortcutPreferences.Load(file));
            if (IsDisposed || !initialized || sequence!=loadSequence) return;
            if (saving)
            {
                if (action.Length > 90) throw new InvalidDataException("快捷助手设置无效。");
                var parts = action.Split(':');
                if (parts.Length != 4 || parts[2] != prefs.Revision)
                    throw new InvalidDataException("设置已在其他窗口更改，请重新读取后再调整。");
                if (busy || exitRequested || !game.Read().CanNpk)
                    throw new InvalidOperationException("请等待当前操作完成并退出游戏后再保存开关。");
                prefs.ApplySwitches(parts[3]);
                // 最后一轮核对及不足 1 KB 的写入同步完成，避免与「开始游戏」交错。
                prefs.Save(file, () => !busy && !exitRequested && game.Read().CanNpk);
                prefs = ShortcutPreferences.Load(file);
                game.Log("已保存快捷助手开关，下次启动游戏时生效。");
            }
            Send(JsonSerializer.Serialize(new {
                type = "shortcuts", saved = saving, revision = prefs.Revision, rows = prefs.Rows(),
                editable = game.Read().CanNpk
            }));
        }
        catch (Exception ex)
        {
            game.Log("快捷助手设置未完成。"+ex.Message);
            Error(ex is InvalidDataException or InvalidOperationException ? ex.Message
                : "无法读写快捷助手设置，请检查文件占用和权限后重新读取。");
        }
    }
}

internal sealed class ShortcutPreferences
{
    private static readonly string[] Ids = ["settings","pickup","sell","disjoint","left","right","up","down"];
    private static readonly string[] Titles = ["打开快捷助手","一键拾取","一键出售","一键分解","向左顺图","向右顺图","向上顺图","向下顺图"];
    // 仅对已知的 0.3 实装件采用第 3 版缺省项。其他新版由快捷助手保存的明确格式识别。
    private const string V3Binary="93EBD9302190BD2ADA1106060FAA28FD542833986DA98B7A0CFB69F9BB4DA76D";
    private const string NativeMessageBinary="E4B878C6D08AB00CF23F292B0C5CE26B4FFCCA25988976017222D8762D05B10D";
    internal const string PickupMessageBinary="3EBE985C39C5F6A136E4776C856D63044B2541850835FDD56998714F58D6B379";
    private const string WideScreenBinary="05E627AA8D69A84637635FE1BF6534DD9FE58B6585E2E32E245289A3115A2363";
    private const string WideRenderBinary="B1E8C75236AADF940BA4B0CE9BB1CA4E036E38CB012EFE74BECA61DE24BB9CAE";
    private const string WideTownBinary="D2E576DC7C653E39EAF598042A3E98801244E3B39A3BEC6B10A191B19013F7CD";
    private const string WideAllMapsBinary="EBAD2ED1A891FDAF51EA9426FF064136B1CBFF16B07E49CA6F2D024EF8D25779";
    private const string WideTransitionBinary="3BF7B92DE7C2B10A5AD1E6B8C37F36CAAA41FF53366A440ECA9368E2554D2A44";
    private static bool HasDisjointDefaults(string build) => build is V3Binary or NativeMessageBinary or PickupMessageBinary or WideScreenBinary or WideRenderBinary or WideTownBinary or WideAllMapsBinary or WideTransitionBinary;
    private const string V2Binary="2FA65EE4AA8A4F832D49D3ED1331D0BD4C6D4B72CE93C66F2325F17E0B813285";
    private int Format=>keys.Length==8?3:2;
    private static int Slot(int i,bool v3)=>!v3&&i>=3?i+1:i;
    private readonly record struct Binding(int Key, int Mods, bool Enabled);
    // 对应 shortcut_keys.h 的 0.2 缺省值。0.3 保留旧键位，冲突时关闭新增的快捷操作。
    private Binding[] keys = [
        new(36,0,true), new(116,1,true), new(118,1,true), new(37,2,true),
        new(39,2,true), new(38,2,true), new(40,2,true)
    ];
    public string Revision { get; private set; } = "default";

    private void AddDisjoint()
    {
        var binding=new Binding(119,1,true);
        keys=[..keys[..3],binding with {Enabled=!keys.Contains(binding)},..keys[3..]];
    }

    private static string KeyName(int key) => key switch
    {
        >= 48 and <= 57 or >= 65 and <= 90 => ((char)key).ToString(),
        >= 112 and <= 135 => "F"+(key-111),
        >= 96 and <= 105 => "Num "+(key-96),
        37=>"←", 39=>"→", 38=>"↑", 40=>"↓", 36=>"Home", 35=>"End", 45=>"Insert", 46=>"Delete",
        33=>"PgUp", 34=>"PgDn", 9=>"Tab", 8=>"退格", 32=>"空格", 13=>"回车",
        106=>"Num *", 111=>"Num /", 107=>"Num +", 109=>"Num -", 110=>"Num .",
        186=>";", 191=>"/", 192=>"~", 219=>"[", 220=>"\\", 221=>"]", 222=>"'", 187=>"=",
        189=>"-", 188=>",", 190=>".", _=>""
    };

    private static string Combo(Binding b) =>
        ((b.Mods & 1) != 0 ? "Ctrl + " : "") + ((b.Mods & 2) != 0 ? "Alt + " : "") +
        ((b.Mods & 4) != 0 ? "Shift + " : "") + KeyName(b.Key);

    private static InvalidDataException Unsupported() =>
        new("快捷助手配置不完整或版本不匹配，已保留原文件。请先在游戏内打开快捷助手检查并保存。");

    private void Validate()
    {
        if (!keys[0].Enabled) throw Unsupported();
        for (int i=0; i<keys.Length; i++)
        {
            Binding b = keys[i];
            if (b.Mods is < 0 or > 7 || KeyName(b.Key).Length == 0 ||
                (b.Key == 36 && b.Mods == 5) ||
                ((b.Mods & 2) != 0 && (b.Key is 115 or 9 or 32 or 13 || (b.Key == 46 && (b.Mods & 1) != 0))))
                throw Unsupported();
            if (!b.Enabled) continue;
            for (int j=0; j<i; j++)
                if (keys[j] == b)
                    throw new InvalidDataException($"「{Titles[Slot(j,Format==3)]}」和「{Titles[Slot(i,Format==3)]}」都使用 {Combo(b)}，请先在游戏里改键。");
        }
    }

    public static ShortcutPreferences Load(string file)
    {
        ModImport.CheckParents(file);
        string dll = Path.Combine(Path.GetDirectoryName(file)!, "us100_shortcuts.dll");
        ModImport.CheckParents(dll);
        if (!File.Exists(dll)) throw new InvalidDataException("快捷助手已停用或组件缺失。请检查 us100_shortcuts.dll。");
        string build;
        using(var stream=File.OpenRead(dll))build=Convert.ToHexString(SHA256.HashData(stream));
        var settings = new ShortcutPreferences();
        byte[] bytes;
        try
        {
            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (source.Length is <= 0 or >= 1024) throw Unsupported();
            bytes = new byte[(int)source.Length];
            source.ReadExactly(bytes);
        }
        catch (FileNotFoundException)
        {
            if(HasDisjointDefaults(build))settings.AddDisjoint();
            else if(build!=V2Binary)throw Unsupported();
            return settings;
        }
        string[] lines = Encoding.ASCII.GetString(bytes).Replace("\r\n","\n").Split('\n');
        if (lines.Length<3||lines[0]!="[Hotkeys]"||lines[1] is not ("version=2" or "version=3")||lines[^1]!="")
            throw Unsupported();
        bool v3=lines[1]=="version=3";
        if(v3&&build==V2Binary)throw Unsupported();
        if(v3)settings.AddDisjoint();
        if(lines.Length!=settings.keys.Length+3)throw Unsupported();
        static int Number(string value) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int result) ? result : throw Unsupported();
        for (int i=0; i<settings.keys.Length; i++)
        {
            string prefix = Ids[Slot(i,v3)]+"=";
            if (!lines[i+2].StartsWith(prefix, StringComparison.Ordinal)) throw Unsupported();
            var fields = lines[i+2][prefix.Length..].Split(',');
            if (fields.Length != 3 || fields[2] is not ("0" or "1")) throw Unsupported();
            settings.keys[i] = new(Number(fields[0]), Number(fields[1]), fields[2]=="1");
        }
        if(!v3&&HasDisjointDefaults(build))settings.AddDisjoint();
        settings.Validate();
        settings.Revision = Convert.ToHexString(SHA256.HashData(bytes));
        return settings;
    }

    public object[] Rows() => keys.Select((b,i) =>
        (object)new { id=Ids[Slot(i,Format==3)], name=Titles[Slot(i,Format==3)], combo=Combo(b), enabled=b.Enabled }).ToArray();

    public void ApplySwitches(string values)
    {
        if (values.Length != keys.Length-1 || values.Any(c => c is not ('0' or '1')))
            throw new InvalidDataException("请重新读取快捷助手设置。");
        for (int i=1; i<keys.Length; i++) keys[i] = keys[i] with { Enabled=values[i-1]=='1' };
        Validate();
    }

    public void Save(string file, Func<bool> canSave)
    {
        var content = new StringBuilder($"[Hotkeys]\r\nversion={Format}\r\n");
        for (int i=0; i<keys.Length; i++)
        {
            Binding b = keys[i];
            content.Append(FormattableString.Invariant($"{Ids[Slot(i,Format==3)]}={b.Key},{b.Mods},{(b.Enabled ? 1 : 0)}\r\n"));
        }
        string temp = file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using (var writer = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                writer.Write(Encoding.ASCII.GetBytes(content.ToString()));
                writer.Flush(true);
            }
            var current=Load(file);
            if (current.Revision != Revision||current.Format!=Format)
                throw new InvalidOperationException("设置已更改，未覆盖原文件。请重新读取。");
            if (!canSave()) throw new InvalidOperationException("游戏正在启动或运行，请退出后再保存。");
            if (Revision == "default") File.Move(temp,file);
            else File.Replace(temp,file,null);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
