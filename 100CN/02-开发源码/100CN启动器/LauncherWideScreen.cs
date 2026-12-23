using System.Text.Json;

internal sealed partial class GameRuntime
{
    internal string WideScreenFile => Path.Combine(client, "100Plugins", "us100_widescreen.ini");
}

internal readonly record struct WideScreenPreference(bool Enabled, bool Valid)
{
    internal static WideScreenPreference Read(string file)
    {
        ModImport.CheckParents(file);
        try
        {
            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (source.Length is not (10 or 11 or 12)) return new(false, false);
            Span<byte> line = stackalloc byte[(int)source.Length];
            source.ReadExactly(line);
            if (line.SequenceEqual("WideMode=1"u8) || line.SequenceEqual("WideMode=1\n"u8) || line.SequenceEqual("WideMode=1\r\n"u8))
                return new(true, true);
            if (line.SequenceEqual("WideMode=0"u8) || line.SequenceEqual("WideMode=0\n"u8) || line.SequenceEqual("WideMode=0\r\n"u8))
                return new(false, true);
            return new(false, false);
        }
        catch (FileNotFoundException) { return new(true, true); }
    }

    internal static WideScreenPreference Save(string file, bool enabled)
    {
        ModImport.CheckParents(file);
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(enabled ? "WideMode=1\n"u8 : "WideMode=0\n"u8);
                stream.Flush(true);
            }
            ModImport.CheckParents(file);
            File.Move(temporary, file, true);
            created = false;
            var saved = Read(file);
            if (!saved.Valid || saved.Enabled != enabled) throw new IOException("宽屏开关未保存。");
            return saved;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }
}

internal sealed partial class LauncherWindow
{
    private void WideScreen(string command)
    {
        if (command is not ("wide:read" or "wide:0" or "wide:1")) return;
        bool saving = command != "wide:read";
        try
        {
            if (saving && (busy || preparing || exitRequested || !state.CanNpk))
            {
                Send(JsonSerializer.Serialize(new { type = "wide", error = "请在游戏退出、启动器空闲时调整真宽屏。" }));
                return;
            }
            var value = saving
                ? WideScreenPreference.Save(game.WideScreenFile, command == "wide:1")
                : WideScreenPreference.Read(game.WideScreenFile);
            string message = !value.Valid ? "真宽屏配置格式异常，已按原放大模式读取。切换开关可重新保存。"
                : !saving ? ""
                : value.Enabled ? "已开启真宽屏，下次开始游戏生效。" : "已关闭真宽屏，下次开始游戏恢复原放大取景。";
            Send(JsonSerializer.Serialize(new { type = "wide", enabled = value.Enabled, message }));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            string error = saving ? "真宽屏保存失败，请检查配置文件是否被占用。" : "无法读取真宽屏设置，已按原放大模式显示。";
            if (saving) Send(JsonSerializer.Serialize(new { type = "wide", error }));
            else Send(JsonSerializer.Serialize(new { type = "wide", enabled = false, error }));
        }
    }
}
