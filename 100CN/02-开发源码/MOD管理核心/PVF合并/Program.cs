using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;
using PvfCode;
using PvfCode.LoggerBase;
using ServiceLocator;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            if(args.Length!=1)throw new ArgumentException("请在启动器中启用作品。");
            var transaction=new DirectoryInfo(Path.GetFullPath(args[0]));
            var home=transaction.Parent?.Parent;
            if(home?.Name!="100CN管理" || home.Parent?.Name!="extend" || home.Parent.Parent==null
                || transaction.Parent?.Name!="事务" || !Guid.TryParseExact(transaction.Name,"N",out _)
                || !string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                    Path.Combine(transaction.FullName,"合并组件"),StringComparison.OrdinalIgnoreCase))
                throw new IOException("请在启动器中启用作品。");
            string client=home.Parent.Parent.FullName;
            foreach(var name in new[]{"DNF.exe","sk.dat","Script.pvf"})
                if(!File.Exists(Path.Combine(client,name)))throw new IOException($"本版客户端缺少 {name}，请恢复完整客户端。");
            string deps=AppContext.BaseDirectory;
            AssemblyLoadContext.Default.Resolving+=(_,n)=>{
                string path=Path.Combine(deps,n.Name+".dll");
                return File.Exists(path)?AssemblyLoadContext.Default.LoadFromAssemblyPath(path):null;
            };
            AssemblyLoadContext.Default.ResolvingUnmanagedDll+=(_,name)=>{
                string path=Path.Combine(deps,name.EndsWith(".dll")?name:name+".dll");
                return File.Exists(path)?NativeLibrary.Load(path):IntPtr.Zero;
            };
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Run(home.FullName,transaction.FullName);
        }
        catch(Exception ex)
        {
            while(ex is TargetInvocationException && ex.InnerException!=null)ex=ex.InnerException;
            Console.Error.WriteLine("PVF 合并未完成。"+ex.Message);
            return 1;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run(string home,string work)
    {
        ServiceContainer.Instance.AddService<Ilogger>(DispatchProxy.Create<Ilogger,ModLogger>());
        AppSetting.Instance=new AppSetting();
        AppSetting.Instance.PvfConfig.LoadMode=PvfLoadMode.Lazy;
        AppSetting.Instance.TreeSetting.EnableNameIndexOnOpen=false;
        AppSetting.Instance.PvfConfig.AutoTheBackupPvfConfig.AutoTheBackupPvfIsOpen=false;
        // 配套的读取库以资料所在目录定位本版客户端。只在这里暂存副本和候选；
        // 现用文件的替换仍须经过外层的停服、摘要校验和事务提交。
        string client=Directory.GetParent(home)!.Parent!.FullName;
        string active=Path.Combine(client,"Script.pvf");
        string prefix=Path.Combine(client,".cn100-"+Path.GetFileName(work));
        string copy=prefix+".base.pvf",candidate=prefix+".pending.pvf";
        if(File.Exists(candidate)||File.Exists(copy))throw new IOException("候选文件已存在，请重新操作。");
        using var original=File.OpenRead(Path.Combine(home,"原版.pvf"));
        using var current=File.OpenRead(active);
        var baseline=System.Security.Cryptography.SHA256.HashData(original);
        bool isBase=baseline.SequenceEqual(System.Security.Cryptography.SHA256.HashData(current));
        bool madeCopy=false;
        try
        {
            if(!isBase)
            {
                original.Position=0;
                using var temp=new FileStream(copy,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                madeCopy=true;
                original.CopyTo(temp);
            }
            ModArchiveAdapter.Build(isBase?active:copy,work,candidate);
            File.Move(candidate,Path.Combine(work,"新包.pvf"));
        }
        finally
        {
            if(madeCopy)File.Delete(copy);
            if(File.Exists(candidate))File.Delete(candidate);
        }
        return 0;
    }
}

public class ModLogger:DispatchProxy
{
    private readonly Dictionary<string,object?> props=new();
    protected override object? Invoke(MethodInfo? method,object?[]? args)
    {
        string name=method!.Name;
        if(name.StartsWith("set_")){props[name[4..]]=args![0];return null;}
        if(name.StartsWith("get_")&&props.TryGetValue(name[4..],out var val))return val;
        if(name is "GetStr" or "GetStrNoReplace")return args?[0]?.ToString()??"";
        if(name is "ShowDialog" or "ShowDialogResult" or "ShowSavePvfPackOptionsDialog" or "CreateLoadingWindow")
            throw new InvalidOperationException("资源工具请求交互，已保留原有作品。");
        if(method.ReturnType==typeof(Task))return Task.CompletedTask;
        if(method.ReturnType==typeof(string))return "";
        return method.ReturnType.IsValueType&&method.ReturnType!=typeof(void)?Activator.CreateInstance(method.ReturnType):null;
    }
}
