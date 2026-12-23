using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

internal sealed partial class ModManager
{
    private const string SpriteTarget="ImagePacks2/!ext100CN_0000_sprites.npk";

    private static bool ValidExtraTarget(string? target)
    {
        if(target==SpriteTarget || target=="audio.xml")return true;
        if(target==null || !target.StartsWith("Video/",StringComparison.Ordinal))return false;
        ModImport.ValidatePath("video/"+target[6..],"video");
        return true;
    }

    private string BackupExtra(string target,string hash)
    {
        if(!ValidExtraTarget(target)||!ValidHash(hash))throw new InvalidDataException("原件记录格式错误。");
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ToLowerInvariant())));
        return Path.Combine(home,"媒体原件",key,hash+".bin");
    }

    private static void ValidateAvi(string path)
    {
        using var stream=File.OpenRead(path);
        Span<byte> header=stackalloc byte[16];
        stream.ReadExactly(header);
        if(header.SequenceEqual("Neople Video Fil"u8))
        {
            // 100CN 本版动画多带 32 字节外层，两个长度分别为有效载荷和含对齐的长度。
            Span<byte> envelope=stackalloc byte[16];
            stream.ReadExactly(envelope);
            uint size=BinaryPrimitives.ReadUInt32LittleEndian(envelope[8..]);
            uint padded=BinaryPrimitives.ReadUInt32LittleEndian(envelope[12..]);
            if(size<12||size>padded||padded+32L>stream.Length)
                throw new InvalidDataException($"视频 {Path.GetFileName(path)} 的外层长度不完整。");
            stream.ReadExactly(header);
        }
        long length=BinaryPrimitives.ReadUInt32LittleEndian(header[4..8])+8L;
        if(!header[..4].SequenceEqual("RIFF"u8)||!header[8..12].SequenceEqual("AVI "u8)||
            length<16||length>stream.Length-(stream.Position-16))
            throw new InvalidDataException($"视频 {Path.GetFileName(path)} 缺少完整的 AVI 数据。");
    }

    private Catalog PrepareExtras(Catalog before,Catalog next,string work,List<Swap> changes,
        Dictionary<string,int> npkOwners)
    {
        var prior=(before.Extra??[]).ToDictionary(x=>x.Target,Names);
        var installed=new List<InstalledExtra>();
        var audio=new List<(string Owner,string Path,string File)>();
        var sprite=new List<(string Owner,string Path,string File)>();
        var videos=new Dictionary<string,(string Owner,string Source)>(Names);
        var used=new HashSet<string>(Names);
        int rank=-1,skipped=0;
        foreach(var p in Ordered(next.Packs).Reverse())
        {
            ++rank;
            foreach(var f in p.Files.Where(f=>f.Kind is "audio" or "sprite" or "video"))
            {
                string source=Source(p,f);
                RequireHash(source,f.Hash);
                string owner=$"{p.Name} [{p.Id[..8]}]";
                if(f.Kind=="audio")audio.Add((owner,f.Path,source));
                else if(f.Kind=="sprite")
                {
                    var key=ModSpriteMerge.TargetPath(f.Path);
                    if(npkOwners.TryGetValue(key,out int winner)&&winner<rank)skipped++;
                    else sprite.Add((owner,f.Path,source));
                }
                else
                {
                    string path="Video/"+f.Path[6..];
                    if(!videos.TryAdd(path,(owner,source)))log($"视频 {path} 采用「{videos[path].Owner}」，跳过「{owner}」。");
                }
            }
        }
        if(skipped!=0)log($"按优先级保留整包图像，跳过 {skipped} 个低优先级散图输入。");
        void Stage(string target,Action<string?,string> produce)
        {
            if(!ValidExtraTarget(target)||!used.Add(target))throw new InvalidDataException("媒体目标无效或重复。"+target);
            var live=Path.Combine(client,target);
            ModImport.CheckParents(live);
            bool existing=prior.TryGetValue(target,out var record);
            string? old=existing?record!.Hash:(File.Exists(live)?Hash(live):null);
            if(!existing&&old!=null&&target==SpriteTarget)throw new IOException("同名散图包不在本次清单中，已保留。");
            RequireHash(live,old);
            string? originalHash=existing?record!.Baseline:old;
            string? originalFile=null;
            if(originalHash!=null)
            {
                originalFile=BackupExtra(target,originalHash);
                ModImport.CheckParents(originalFile);
                if(!existing&&!File.Exists(originalFile))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(originalFile)!);
                    var copy=Path.Combine(work,"媒体原件-"+NewId());
                    File.Copy(live,copy);
                    RequireHash(copy,originalHash);
                    File.Move(copy,originalFile);
                }
                RequireHash(originalFile,originalHash);
            }
            string staged=Staged(work,changes.Count);
            produce(originalFile,staged);
            string hash=Hash(staged);
            installed.Add(new InstalledExtra(target,hash,originalHash));
            if(hash!=old)changes.Add(new Swap(target,old,hash));
            else File.Delete(staged);
        }

        if(sprite.Count>0)Stage(SpriteTarget,(_,staged)=>
        {
            ModSpriteMerge.Build(Path.Combine(client,"ImagePacks2"),sprite,staged,log);
            if(NpkIndex.Read(staged).Kind!="image")throw new InvalidDataException("散图未生成图像包。");
        });
        if(audio.Count>0)Stage("audio.xml",(source,staged)=>
        {
            if(source==null)throw new InvalidDataException("缺少本版 audio.xml，保留原组合。");
            File.WriteAllBytes(staged,ModAudioMerge.Build(File.ReadAllBytes(source),audio,log));
        });
        foreach(var (target,video) in videos)
            Stage(target,(_,staged)=>{ File.Copy(video.Source,staged);ValidateAvi(staged); });
        foreach(var item in prior.Values)
        {
            if(used.Contains(item.Target))continue;
            RequireHash(Path.Combine(client,item.Target),item.Hash);
            if(item.Baseline==item.Hash)continue;
            if(item.Baseline!=null)
            {
                var backup=BackupExtra(item.Target,item.Baseline);
                RequireHash(backup,item.Baseline);
                File.Copy(backup,Staged(work,changes.Count));
            }
            changes.Add(new Swap(item.Target,item.Hash,item.Baseline));
        }
        return next with {Extra=installed.ToArray()};
    }

    private void PublishDetails(string work,string revision)
    {
        try
        {
            string source=Path.Combine(work,"合并明细.txt");
            if(!File.Exists(source))return;
            string dir=Path.Combine(home,"合并记录");
            ModImport.CheckParents(dir);
            Directory.CreateDirectory(dir);
            File.Copy(source,Path.Combine(dir,revision+".txt"));
        }
        catch(Exception ex){log("组合已生效，未能另存合并明细。"+ex.Message);}
    }
}
