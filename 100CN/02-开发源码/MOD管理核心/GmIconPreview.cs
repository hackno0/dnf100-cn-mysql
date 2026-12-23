using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Text.RegularExpressions;

internal static partial class ModSpriteMerge
{
    // 每次检索只解析结果页的图集。与合成器共用目录校验、V2 帧表和链接处理。
    internal static Dictionary<(string,int),string> PreviewIcons(string root,IEnumerable<(string Path,int Frame)> rows,Action<string> log)
    {
        var result=new Dictionary<(string,int),string>();
        if(!Directory.Exists(root))return result;
        var groups=rows.Where(x=>x.Frame>=0&&!string.IsNullOrEmpty(x.Path)).Distinct()
            .GroupBy(x=>"sprite/"+x.Path.Replace('\\','/').TrimStart('/').ToLowerInvariant().Replace("sprite/",""))
            .Where(g=>Regex.IsMatch(g.Key,@"^sprite/[a-z0-9_ /.-]+\.img$")&&!g.Key.Contains("..")).ToArray();
        if(groups.Length==0)return result;
        var images=new OriginalImages(root,groups.Select(x=>x.Key).ToHashSet(),log);
        var overrides=new Dictionary<string,byte[]>();
        try
        {
            foreach(var prefix in new[]{"!ext100CN_*","000_100CN_*","sprite_item_m*"})
            foreach(string file in Directory.EnumerateFiles(root,prefix+".npk").Order(StringComparer.OrdinalIgnoreCase))
            {
                if(overrides.Count==groups.Length)break;
                images.ReadOverrides(file,overrides);
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){log("图标覆盖包不可读。"+e.Message);}
        foreach(var group in groups)
        {
            try
            {
                var img=overrides.GetValueOrDefault(group.Key)??images.Get(group.Key);
                if(img==null||Parse(img) is not {} frames)continue;
                foreach(var item in group)
                    if(Png(frames,item.Frame) is {} png) result[item]="data:image/png;base64,"+png;
            }
            catch(Exception e) when(e is IOException or InvalidDataException or ArgumentException or OverflowException or UnauthorizedAccessException)
            {log("跳过无效图标 "+group.Key);}
        }
        return result;
    }

    private static string? Png(Frame[] frames,int n)
    {
        for(int j=0;j<32&&(uint)n<frames.Length;j++)
        {
            var f=frames[n];var h=f.Entry.Span;
            int type=BitConverter.ToInt32(h),codec=BitConverter.ToInt32(h[4..]);
            if(type==17){n=codec;continue;}
            if(type is <14 or >16||codec is not (5 or 6))return null;
            int w=BitConverter.ToInt32(h[8..]),height=BitConverter.ToInt32(h[12..]);
            if(w is <1 or >256||height is <1 or >256)return null;
            byte[] raw=new byte[w*height*(type==16?4:2)];
            using var input=new MemoryStream(f.Data.ToArray());
            if(codec==6){using var z=new ZLibStream(input,CompressionMode.Decompress);z.ReadExactly(raw);}
            else input.ReadExactly(raw);
            using var bitmap=new Bitmap(w,height,PixelFormat.Format32bppArgb);
            for(int p=0;p<w*height;p++)
            {
                int c=type==16?BitConverter.ToInt32(raw,p*4):BitConverter.ToUInt16(raw,p*2);
                var color=type switch{
                    14=>Color.FromArgb((c>>15)*255,((c>>10)&31)*255/31,((c>>5)&31)*255/31,(c&31)*255/31),
                    15=>Color.FromArgb((c>>12)*17,((c>>8)&15)*17,((c>>4)&15)*17,(c&15)*17),
                    _=>Color.FromArgb(c)};
                bitmap.SetPixel(p%w,p/w,color);
            }
            using var buffer=new MemoryStream();
            bitmap.Save(buffer,ImageFormat.Png);
            return Convert.ToBase64String(buffer.ToArray());
        }
        return null;
    }
}
