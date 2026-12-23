using System.Security.Cryptography;

internal sealed partial class GameRuntime
{
    private void PrepareSoloDirectory()
    {
        ModImport.CheckParents(serviceDir);
        Directory.CreateDirectory(serviceDir);
        // 只带入两个非玩家配置，不复制旧 state、旧日志或任何账号资料。
        foreach(string file in new[]{"config.json","channel_info.etc"})
        {
            string dest=Path.Combine(serviceDir,file);
            ModImport.CheckParents(dest);
            if(File.Exists(dest))continue;
            string src=Path.Combine(oldService,file);
            ModImport.CheckParents(src);
            Require(src);
            string temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
            try { File.Copy(src,temp); File.Move(temp,dest); }
            finally { if(File.Exists(temp))File.Delete(temp); }
        }
        RequireService();
        InstallClientUpdate();
    }

    // 只处理首次交付的旧版和已确认误装的调研版，保留其他构建。
    private void InstallClientUpdate()
    {
        const string original="1818BCAECBA86E3D70CA9B5CCB850E8D7316EB44132954EE6CD8A7430FBA616C";
        const string research="9B27774653BAB347F26AFB7DBC03CEFEB4349CE96EBA8D275094350F00C7CD91";
        const string after="F8775BD401691A24BAC44EF6D91FB4E565EE27E2E787EC26EA8A6AB13A2549E4";
        string incoming=Path.Combine(AppContext.BaseDirectory,"首次准备","us100_client.dll");
        if(!File.Exists(incoming))return;
        var dest=Path.Combine(client,"100Plugins","us100_client.dll");
        ModImport.CheckParents(dest);
        ModImport.CheckParents(incoming);
        static string Digest(string p)
        {
            using var f=File.OpenRead(p);
            return Convert.ToHexString(SHA256.HashData(f));
        }
        if(!File.Exists(dest))return;
        string before=Digest(dest);
        if(before!=original && before!=research)return;
        bool HasMatchingShortcuts()
        {
            string plugin=Path.Combine(client,"100Plugins","us100_shortcuts.dll");
            ModImport.CheckParents(plugin);
            return File.Exists(plugin) && Digest(plugin)==ShortcutPreferences.PickupMessageBinary;
        }
        if(before==research && !HasMatchingShortcuts())return;
        if(!Read().CanPvf)throw new IOException("准备独立单机前，请先退出游戏并关闭服务。");
        if(Digest(incoming)!=after)throw new IOException("配套的单机组件已改变，已保留原文件。");
        string reason=before==research ? "典藏内辅宿主恢复" : "0.4单机首次准备";
        string backup=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Backups.Folder)!,"版本回退",
            reason+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"),"us100_client.dll"));
        ModImport.CheckParents(backup);
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        string stage=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.Copy(incoming,stage);
            if(Digest(stage)!=after || Digest(dest)!=before ||
               (before==research && !HasMatchingShortcuts()) || !Read().CanPvf)
                throw new IOException("准备期间客户端状态已改变，请稍后再试。");
            File.Replace(stage,dest,backup);
            Log((before==research ? "已恢复典藏内辅宿主" : "独立单机组件已更新")+"，上一版保留在 "+backup);
        }
        finally { if(File.Exists(stage))File.Delete(stage); }
    }
}
