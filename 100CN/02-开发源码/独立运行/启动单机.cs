using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("100CN 典藏端 · 启动单机")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyInformationalVersion("1.0")]

internal static class StartSolo
{
    // 用 Windows 自带的 .NET Framework 4 启动。即使缺 .NET 10 也能提示安装桌面运行时。
    [STAThread]
    private static int Main(string[] args)
    {
        bool check=args.Length==1 && args[0]=="--check";
        if(args.Length!=0 && !check)return 2;
        try
        {
            var here=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            bool release=here.Name=="服务端";
            string folder=Path.Combine(here.FullName,release ? "100CN典藏启动器" : @"06-版本成品\单机版本\100CN典藏启动器");
            string exe=Path.Combine(folder,"100CN启动器.exe");
            foreach(string suffix in new[]{".exe",".dll",".deps.json",".runtimeconfig.json"})
                if(!File.Exists(Path.ChangeExtension(exe,suffix)))
                    throw new FileNotFoundException("缺少 100CN启动器"+suffix+"。请完整解压，保留同级的「服务端」和「客户端」，恢复同版启动器。");
            var probe=new ProcessStartInfo(exe,"--check-runtime"){
                UseShellExecute=false, WorkingDirectory=folder, CreateNoWindow=true,
                RedirectStandardOutput=true, RedirectStandardError=true, StandardOutputEncoding=Encoding.UTF8
            };
            probe.EnvironmentVariables["DOTNET_DISABLE_GUI_ERRORS"]="1";
            string report;
            using(var child=Process.Start(probe))
            {
                var error=child.StandardError.ReadToEndAsync();
                report=child.StandardOutput.ReadToEnd().Trim();
                child.WaitForExit();
                error.Wait();
                if(child.ExitCode==20 && report.Length!=0)throw new InvalidOperationException(report);
                if(child.ExitCode!=0 || report.Length==0)
                    throw new InvalidOperationException("无法载入 100CN 启动器。请安装或修复 Microsoft .NET 10 桌面运行时（Windows Desktop Runtime x64，可用离线安装程序），再试一次。\n检查代码 "+child.ExitCode);
            }
            if(check)Write(report);
            else using(Process.Start(new ProcessStartInfo(exe){WorkingDirectory=folder,UseShellExecute=false})){}
            return 0;
        }
        catch(Exception e)
        {
            if(check)Write(e.Message);
            else MessageBox.Show(e.Message,"100CN 典藏端 · 启动检查",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return 1;
        }
    }

    private static void Write(string text)
    {
        using(var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)))output.WriteLine(text);
    }
}
