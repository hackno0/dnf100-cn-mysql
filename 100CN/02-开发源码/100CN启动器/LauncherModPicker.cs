using System.Text.Json;

internal sealed partial class LauncherWindow
{
    // 页面只提交本次视图中的编号。路径在宿主内生成，确认时再次核对。
    private sealed record PickEntry(string Name, string Path, bool Directory);
    private sealed class ModSelection
    {
        public readonly TaskCompletionSource<string[]> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<PickEntry> Places = [];
        public PickEntry[] Items = [];
        public string? Location;
        public bool Reading;
        public int View;
    }
    private ModSelection? modPicker;
    private int pickerSequence;

    private static void CheckPickerPath(string path,bool directory)
    {
        if(!Path.IsPathFullyQualified(path)||path.Length<3||!char.IsAsciiLetter(path[0])||
            path[1]!=':'||path[2]!='\\'||new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("请选择本机磁盘。");
        // 从盘符逐层检查，不穿过可能通向网络位置的链接。
        string here=path[..3];
        foreach(string part in path[3..].Split('\\',StringSplitOptions.RemoveEmptyEntries))
        {
            here=Path.Combine(here,part);
            if((File.GetAttributes(here)&(FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System))!=0)
                throw new IOException("请选择普通的本地目录或文件。");
        }
        ModImport.CheckParents(path);
        if(directory ? !Directory.Exists(path) : !File.Exists(path) || Path.GetExtension(path).ToLowerInvariant() is not (".npk" or ".zip" or ".pvf"))
            throw new IOException("文件或目录已变动，请刷新。");
    }

    private async Task<string[]> ChooseModSourceAsync()
    {
        var p = new ModSelection();
        string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,Environment.SpecialFolderOption.DoNotVerify);
        string root=Path.GetDirectoryName(Path.GetDirectoryName(game.Logs))!;
        void Place(string name,string path)
        {
            if(Path.IsPathFullyQualified(path)&&char.IsAsciiLetter(path[0]))
                p.Places.Add(new(name,Path.GetFullPath(path),true));
        }
        Place("桌面",Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolderOption.DoNotVerify));
        if(Path.IsPathFullyQualified(home))Place("下载",Path.Combine(home,"Downloads"));
        string authors=Path.Combine(root,"03-MOD开发","作品");
        if(Directory.Exists(authors))Place("作者作品",authors);
        Place("单机目录",root);
        foreach(var disk in DriveInfo.GetDrives())
            if(disk.DriveType is DriveType.Fixed or DriveType.Removable)Place(disk.Name,disk.Name);
        modPicker=p;
        try
        {
            PublishPicker(p,"");
            return await p.Done.Task;
        }
        finally { if(modPicker==p)modPicker=null; }
    }

    private void PublishPicker(ModSelection p,string error)
    {
        bool reply=p.View!=0;
        p.View=++pickerSequence;
        Send(JsonSerializer.Serialize(new {
            type="modPicker",reply,view=p.View,places=p.Places.Select(x=>x.Name),
            current=p.Location??"",up=p.Location!=null&&Path.GetDirectoryName(p.Location)!=null,
            items=p.Items.Select(x=>new {name=x.Name,dir=x.Directory}),error
        }));
    }
    private void CancelModPicker()
    {
        modPicker?.Done.TrySetResult([]);
        modPicker=null;
    }

    private static PickEntry[] ReadPickerItems(string directory)
    {
        CheckPickerPath(directory,true);
        var options=new EnumerationOptions { RecurseSubdirectories=false,IgnoreInaccessible=false,
            AttributesToSkip=FileAttributes.Hidden|FileAttributes.System|FileAttributes.ReparsePoint };
        var list=new List<PickEntry>();
        foreach(var f in new DirectoryInfo(directory).EnumerateFileSystemInfos("*",options))
        {
            bool dir=(f.Attributes&FileAttributes.Directory)!=0;
            if(!dir&&(f.Extension.ToLowerInvariant() is not (".npk" or ".zip" or ".pvf")))continue;
            if(list.Count>=50000)throw new IOException("当前目录内容过多，请先将作品放入独立目录。");
            list.Add(new(f.Name,f.FullName,dir));
        }
        return list.OrderByDescending(x=>x.Directory).ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private async Task HandlePickerAsync(string action)
    {
        var p=modPicker;
        if(p==null||!busy||IsDisposed||action.Length>320000)return;
        var cmd=action.Split(':',4);
        if(cmd.Length<3||cmd[0]!="picker"||!int.TryParse(cmd[1],out var view)||view!=p.View)return;
        if(cmd[2]=="cancel"){CancelModPicker();return;}
        if(p.Reading)return;
        p.Reading=true;
        try
        {
            string arg=cmd.Length>3?cmd[3]:"";
            if(cmd[2]=="pick")
            {
                string[] files;
                if(arg.Length==0&&p.Location!=null&&Path.GetDirectoryName(p.Location)!=null)
                    files=[p.Location];
                else if(arg.Length>0)
                    files=arg.Split(',').Select(s=>p.Items[int.Parse(s)]).Distinct()
                        .Select(e=>e.Directory?throw new IOException("请打开目录后再添加。"):e.Path).ToArray();
                else throw new IOException("先打开作品目录或勾选文件。");
                await Task.Run(()=>{foreach(var path in files)CheckPickerPath(path,arg.Length==0);});
                if(modPicker!=p)return;
                Send(JsonSerializer.Serialize(new {type="modPickerDone",view=p.View}));
                p.Done.TrySetResult(files);
                modPicker=null;
                return;
            }
            var location=cmd[2] switch {
                "place"=>p.Places[int.Parse(arg)].Path,
                "open" when p.Items[int.Parse(arg)].Directory=>p.Items[int.Parse(arg)].Path,
                "up" when p.Location!=null=>Path.GetDirectoryName(p.Location),
                "refresh"=>p.Location,
                _=>null
            };
            if(location==null)throw new IOException("请选择左侧常用位置或磁盘。");
            var items=await Task.Run(()=>ReadPickerItems(location));
            if(modPicker!=p)return;
            p.Items=items;
            p.Location=location;
            PublishPicker(p,"");
        }
        catch(Exception ex)
        {
            if(modPicker==p)PublishPicker(p,ex is IOException ? ex.Message : "无法打开这个位置，请换一个本机目录。");
        }
        finally {p.Reading=false;}
    }
}
