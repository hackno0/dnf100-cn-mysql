using System.Security.Cryptography;
using System.Text.Json;

internal sealed partial class GameRuntime
{
    // 设置随独立单机根目录走，不写入角色存档，也不修改服务端的 config.json。
    internal string PerkSettings(string action, GameState snapshot, bool idle) =>
        SoloPerks.Handle(Path.Combine(serviceDir, "solo-perks.json"), action,
            idle && !snapshot.Playing && snapshot.Grace == 0);
}

internal readonly record struct SoloPerks(int PcRoom, bool BlackDiamond, string Revision)
{
    private static readonly SoloPerks Default = new(2, false, "new");

    private static SoloPerks Read(string file)
    {
        ModImport.CheckParents(file);
        byte[] bytes;
        try
        {
            if ((File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException();
            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (source.Length is < 1 or > 4096) throw new InvalidDataException();
            bytes = new byte[(int)source.Length];
            source.ReadExactly(bytes);
        }
        catch (FileNotFoundException) { return Default; }
        catch (DirectoryNotFoundException) { return Default; }
        using var json = JsonDocument.Parse(bytes);
        var data = json.RootElement;
        if (data.ValueKind != JsonValueKind.Object || data.EnumerateObject().Count() != 3 ||
            !data.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out int schema) || schema != 1 ||
            !data.TryGetProperty("pcRoom", out var room) || room.ValueKind != JsonValueKind.Number ||
            !room.TryGetInt32(out int level) || level is < 0 or > 3 ||
            !data.TryGetProperty("blackDiamond", out var diamond) ||
            diamond.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException();
        return new(level, diamond.GetBoolean(), Convert.ToHexString(SHA256.HashData(bytes)));
    }

    private static SoloPerks Save(string file, int pcRoom, bool blackDiamond, string revision)
    {
        if (Read(file).Revision != revision) throw new InvalidOperationException();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        ModImport.CheckParents(file);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, pcRoom, blackDiamond });
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                target.Write(bytes);
                target.Flush(true);
            }
            // 打开设置后有其他来源修改了配置，保留对方的修改。
            if (Read(file).Revision != revision) throw new InvalidOperationException();
            File.Move(temporary, file, overwrite: revision != "new");
            created = false;
            var saved = Read(file);
            if (saved.PcRoom != pcRoom || saved.BlackDiamond != blackDiamond) throw new IOException();
            return saved;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }

    // 仅由启动器本地主页面调用。请求序号用于丢弃已关闭弹窗的迟到回执。
    internal static string Handle(string file, string action, bool canEdit)
    {
        const string type = "perks";
        string[] args = action.Length <= 112 ? action.Split(':') : [];
        int id = 0;
        string Error(string error) => JsonSerializer.Serialize(new { type, id, error });
        if (args.Length < 3 || args[0] != "perks" || !int.TryParse(args[1], out id) || id < 1)
            return Error("设置请求无效，请重新打开设置。");
        if (!canEdit) return Error("请在游戏退出、启动器空闲时调整特权。");
        try
        {
            SoloPerks value;
            if (args is [_, _, "read"]) value = Read(file);
            else if (args is [_, _, "save", "0" or "1" or "2" or "3", "0" or "1", _])
                value = Save(file, args[3][0] - '0', args[4] == "1", args[5]);
            else return Error("设置选项无效，请重新打开设置。");
            return JsonSerializer.Serialize(new {
                type, id, pcRoom = value.PcRoom, blackDiamond = value.BlackDiamond,
                revision = value.Revision, saved = args[2] == "save"
            });
        }
        catch (InvalidOperationException) { return Error("设置已被更改，请重新打开查看。"); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            return Error("solo-perks.json 格式或路径异常，已保留原文件。下次登录时两项特权均关闭。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Error("无法读写设置，请检查文件权限或占用情况。");
        }
    }
}
