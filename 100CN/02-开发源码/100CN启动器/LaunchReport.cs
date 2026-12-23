using System.Text;
using System.Text.RegularExpressions;

// 只取这次请求新写入的启动、退出行。不同进程或旧日志的退出码不能当作本次结果。
internal sealed class LaunchReport
{
    private readonly string path;
    private readonly long start;
    private readonly DateTime? created;
    private static readonly Regex Status=new(
        @"(?m)^[^\r\n]{0,48} game-(started|exited) pid=(\d{1,10})(?: exitCode=(0x[0-9A-Fa-f]{8}))?\r?$",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    public readonly record struct Exit(int Id,string Code);

    private LaunchReport(string path,long start,DateTime? created)
    {this.path=path;this.start=start;this.created=created;}

    public static LaunchReport? Mark(string directory)
    {
        try
        {
            var file=new FileInfo(Path.Combine(directory,"Logs","launcher.log"));
            ModImport.CheckParents(file.FullName);
            return file.Exists?new(file.FullName,file.Length,file.CreationTimeUtc):new(file.FullName,0,null);
        }
        catch(Exception){return null;}
    }

    public Exit? RecentExit(int? expected=null) => ReadAttempt(expected).Exited;

    public (int? Started,Exit? Exited) ReadAttempt(int? expected=null)
    {
        try
        {
            var file=new FileInfo(path);
            if(!file.Exists||file.Length<=start||file.Length-start>64*1024||
                (created.HasValue&&file.CreationTimeUtc!=created.Value))return default;
            ModImport.CheckParents(path);
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            stream.Position=start;
            var delta=new byte[(int)(file.Length-start)];
            stream.ReadExactly(delta);
            int? launched=null;
            Exit? result=null;
            foreach(Match match in Status.Matches(Encoding.UTF8.GetString(delta)))
            {
                if(!int.TryParse(match.Groups[2].Value,out int pid)||pid<=0)continue;
                if(match.Groups[1].Value=="started")
                {
                    if(launched.HasValue&&launched.Value!=pid)return default;
                    launched=pid;
                }
                else if(pid==launched&&(expected==null||pid==expected)&&match.Groups[3].Success)
                    result=new Exit(pid,match.Groups[3].Value);
            }
            return (launched,result);
        }
        catch(Exception){return default;}
    }
}
