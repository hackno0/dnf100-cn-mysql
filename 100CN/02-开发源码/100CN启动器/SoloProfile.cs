using System.Security.Cryptography;
using System.Text;

// 每个独立存档只有一个本机身份。保持 FreshRoot 的正常建档与校验流程。
// 不导入旧版账号，不在启动参数、配置或日志里保存明文。
internal sealed class SoloProfile
{
    internal const string FileName = "solo-profile.dat";
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("100CN.LocalPlayer.v1");
    private readonly string path;
    private readonly byte[] data;
    internal bool NewProfile => data[0]==0;
    internal string Name => "solo"+Convert.ToHexString(data.AsSpan(1,8)).ToLowerInvariant();
    internal string Proof => Convert.ToHexString(data.AsSpan(9,16));

    private SoloProfile(string file,byte[] decoded) { path=file;data=decoded; }

    internal static void Prepare(string state)
    {
        string file=Path.Combine(state,FileName);
        ModImport.CheckParents(file);
        Directory.CreateDirectory(state);
        if(File.Exists(file))
        {
            var existing=Open(state);
            existing.Clear();
            return;
        }
        if(File.Exists(Path.Combine(state,"store.json")))
            throw new IOException("独立单机已有存档，但缺少配套的本机身份文件。请保留现场并从同一份备份恢复。");
        var data=RandomNumberGenerator.GetBytes(25);
        data[0]=0;
        var profile=new SoloProfile(file,data);
        try { profile.Save(false); }
        finally { profile.Clear(); }
    }

    internal static SoloProfile Open(string state)
    {
        string file=Path.Combine(state,FileName);
        ModImport.CheckParents(file);
        try
        {
            if(!File.Exists(file)||new FileInfo(file).Length>16384)throw new CryptographicException();
            byte[] data=ProtectedData.Unprotect(File.ReadAllBytes(file),Purpose,DataProtectionScope.CurrentUser);
            if(data.Length!=25||data[0]>1)throw new CryptographicException();
            return new SoloProfile(file,data);
        }
        catch(CryptographicException e)
        {
            throw new IOException("无法读取本机身份。请使用创建独立存档时的 Windows 用户，并保留配套备份。",e);
        }
    }

    internal void Complete()
    {
        if(!NewProfile)return;
        data[0]=1;
        Save(true);
    }

    private void Save(bool replace)
    {
        byte[] value=ProtectedData.Protect(data,Purpose,DataProtectionScope.CurrentUser);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                output.Write(value);
                output.Flush(true);
            }
            File.Move(temp,path,replace);
        }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }

    internal void Clear()=>CryptographicOperations.ZeroMemory(data);
}
