using System.Globalization;
using System.IO.Compression;
using System.Diagnostics;

internal sealed class BackupStore(string workspace, string serverDir)
{
    private const string AutomaticPrefix = "单机存档-";
    private const string ManualPrefix = "手动存档-";
    private readonly string stateDir = Path.Combine(serverDir, "state");
    public string Folder { get; } = Path.Combine(new LocalPaths(workspace).Backup, "独立单机存档备份");

    public string? CreateManual()
    {
        if (!Directory.Exists(stateDir)) return null;

        Directory.CreateDirectory(Folder);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        string stem = ManualPrefix + stamp;
        string file = stem + ".zip";
        if (File.Exists(Path.Combine(Folder, file))) file = $"{stem}-{Guid.NewGuid():N}.zip";
        string output = Path.Combine(Folder, file);
        string service = Path.Combine(new LocalPaths(workspace).Core, "FreshRoot.exe");
        ModImport.CheckParents(service);
        ModImport.CheckParents(output);
        var info = new ProcessStartInfo(service)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = serverDir,
            WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "backup-mysql", "--root", serverDir, "--output", output }
        };
        // The paired core holds server.lock until its consistent MySQL backup
        // is flushed and renamed. Do not test for a retired local player file.
        using var command = Process.Start(info) ?? throw new IOException("无法启动 MySQL 备份。");
        var stdout = command.StandardOutput.ReadToEndAsync();
        var stderr = command.StandardError.ReadToEndAsync();
        if (!command.WaitForExit(180000))
        {
            command.Kill(entireProcessTree: false);
            command.WaitForExit(5000);
            throw new IOException("MySQL 备份超过等待时间，请检查备份目录及服务日志。");
        }
        Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();
        if (command.ExitCode != 0 || !File.Exists(output))
            throw new IOException("MySQL 备份未完成，请确认数据库可用、服务已停止且配套核心完整。");
        return file;
    }

    public object[] List()
    {
        var folder = new DirectoryInfo(Folder);
        if (!folder.Exists) return [];

        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
            RecurseSubdirectories = false
        };
        var candidates = folder.EnumerateFiles("*.zip", options)
            .Where(file => file.Name.StartsWith(AutomaticPrefix, StringComparison.Ordinal) ||
                           file.Name.StartsWith(ManualPrefix, StringComparison.Ordinal))
            .OrderByDescending(file => file.LastWriteTimeUtc);

        var result = new List<object>(100);
        foreach (var file in candidates)
        {
            try
            {
                // 仅查 ZIP 目录，不解压、不解析任何角色数据。
                using var archive = ZipFile.OpenRead(file.FullName);
                if (archive.GetEntry("mysql/native100.json") == null) continue;
                string[] files = archive.GetEntry("state/" + SoloProfile.FileName) == null
                    ? ["mysql/native100.json"] : ["mysql/native100.json", "state/" + SoloProfile.FileName];
                result.Add(new
                {
                    name = file.Name,
                    time = file.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    size = FormatSize(file.Length),
                    kind = file.Name.StartsWith(ManualPrefix, StringComparison.Ordinal) ? "手动" : "自动",
                    files
                });
                if (result.Count == 100) break;
            }
            catch (InvalidDataException) { } // 损坏、占用或刚刚被移动的单份备份不影响其他条目。
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return result.ToArray();
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1_073_741_824 => $"{bytes / 1073741824d:0.##} GB",
        >= 1_048_576 => $"{bytes / 1048576d:0.##} MB",
        >= 1_024 => $"{bytes / 1024d:0.##} KB",
        _ => $"{bytes} B"
    };
}
