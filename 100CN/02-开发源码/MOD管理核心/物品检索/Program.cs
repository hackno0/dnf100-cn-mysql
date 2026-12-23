using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using PvfCode;
using PvfCode.LoggerBase;
using ServiceLocator;

internal static class Program
{
    private const string ClientBase = "321DE6E0B65294B6B744ED404D206B8335660259189DBBC1EFE9CF55F99B6FF2";
    private const string PlainBase = "A0CAD5C6E833E22F5FDD1C084B20BD53AAA44BC7C6ADB6AB07686C0838FE143F";
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Utf8;
        // 仅在开发机构建时调用，不随启动器安装，也不读取客户端的当前合包或玩家缓存。
        Console.SetOut(TextWriter.Null);
        try
        {
            if (args is not ["--build-base", var tool, var client, var plain, var repairs, var target])
                throw new InvalidDataException("请通过生成索引.ps1 构建配套物品目录。");
            using var baseline = File.OpenRead(client);
            using var reference = File.OpenRead(plain);
            if (Convert.ToHexString(SHA256.HashData(baseline)) != ClientBase ||
                Convert.ToHexString(SHA256.HashData(reference)) != PlainBase)
                throw new InvalidDataException("原版 PVF 与本版明文参考不匹配，停止生成物品目录。");
            SetupLibraries(tool);
            Export(plain, repairs, target);
            return 0;
        }
        catch (Exception error)
        {
            while (error is TargetInvocationException { InnerException: { } cause }) error = cause;
            string reason = error switch
            {
                UnauthorizedAccessException => "没有读取文件的权限。",
                FileNotFoundException missing => $"缺少 {Path.GetFileName(missing.FileName)}。",
                InvalidDataException or DirectoryNotFoundException => error.Message,
                IOException => "文件被占用或读取中断。",
                _ => $"工具无法读取这份 PVF（{error.GetType().Name}）。"
            };
            Console.Error.WriteLine("物品目录未生成。" + reason.ReplaceLineEndings(" "));
            return 1;
        }
    }

    private static void SetupLibraries(string tool)
    {
        string[] libraries = [Path.Combine(tool, "后台程序"), Path.Combine(tool, "后台依赖")];
        if (!libraries.All(Directory.Exists)) throw new DirectoryNotFoundException("缺少本区中文 PVF 工具。");
        Directory.SetCurrentDirectory(tool);
        static string? Library(string[] roots, string? name)
        {
            if (string.IsNullOrEmpty(name) || name != Path.GetFileName(name)) return null;
            string filename = name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".dll";
            return roots.Select(root => Path.Combine(root, filename)).FirstOrDefault(File.Exists);
        }
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            Library(libraries, name.Name) is string path ? context.LoadFromAssemblyPath(path) : null;
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
            Library(libraries, name) is string path ? NativeLibrary.Load(path) : IntPtr.Zero;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // 在程序集定位器就绪后才加载中文工具。
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Export(string input, string repairs, string target)
    {
        ServiceContainer.Instance.AddService<Ilogger>(DispatchProxy.Create<Ilogger, CatalogLogger>());
        AppSetting.Instance = new AppSetting();
        AppSetting.Instance.PvfConfig.LoadMode = PvfLoadMode.Lazy;
        AppSetting.Instance.TreeSetting.EnableNameIndexOnOpen = false;
        AppSetting.Instance.PvfConfig.AutoTheBackupPvfConfig.AutoTheBackupPvfIsOpen = false;
        var pvf = new PvfGroup();
        if (!PlainNkpiReference.HasPlainHeader(input))
            throw new InvalidDataException("本区原版明文参考格式不符。");
        PlainNkpiReference.Open(pvf, input);
        pvf.PvfIsOpen = true;
        using var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionLevel.Optimal);
        using var output = new StreamWriter(gzip, Utf8, 65536) { NewLine = "\n" };
        output.WriteLine("CN100-v1 " + ClientBase);
        new ItemCatalog(pvf).Write(output, repairs);
        output.WriteLine("END");
    }
}


public class CatalogLogger : DispatchProxy
{
    private readonly Dictionary<string, object?> properties = new();
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        string name = method!.Name;
        if (name.StartsWith("set_")) { properties[name[4..]] = args![0]; return null; }
        if (name.StartsWith("get_") && properties.TryGetValue(name[4..], out var value)) return value;
        if (name is "GetStr" or "GetStrNoReplace") return args?[0]?.ToString() ?? "";
        if (name is "ShowDialog" or "ShowDialogResult" or "ShowSavePvfPackOptionsDialog" or "CreateLoadingWindow")
            throw new InvalidDataException("资源工具需要交互，已停止只读检索。");
        if (method.ReturnType == typeof(Task)) return Task.CompletedTask;
        if (method.ReturnType == typeof(string)) return "";
        return method.ReturnType.IsValueType && method.ReturnType != typeof(void)
            ? Activator.CreateInstance(method.ReturnType) : null;
    }
}
