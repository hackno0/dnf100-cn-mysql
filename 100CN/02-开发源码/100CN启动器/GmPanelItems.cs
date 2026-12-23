using System.Text.Json;

internal sealed partial class ModManager
{
    internal object PanelNames(JsonElement source)
    {
        var ids=new HashSet<int>();
        void Visit(JsonElement node)
        {
            if(node.ValueKind==JsonValueKind.Array){foreach(var e in node.EnumerateArray())Visit(e);}
            if(node.ValueKind!=JsonValueKind.Object)return;
            foreach(var pair in node.EnumerateObject())
            {
                if(pair.Name is "itemId" or "item" or "material"&&pair.Value.ValueKind==JsonValueKind.Number&&pair.Value.TryGetInt32(out int n)&&n>0)
                    ids.Add(n);
                else Visit(pair.Value);
            }
        }
        Visit(source);
        if(ids.Count==0)return new{};
        var (file,digest)=LockPvf();
        using var lease=file;
        var rows=IndexFor(digest).Items.Where(x=>ids.Contains(x.id)).DistinctBy(x=>x.id).ToArray();
        var icons=ModSpriteMerge.PreviewIcons(Path.Combine(client,"ImagePacks2"),rows.Take(64).Select(x=>(x.icon,x.frame)),log);
        return rows.ToDictionary(x=>x.id,x=>new{x.name,icon=icons.GetValueOrDefault((x.icon,x.frame))});
    }

    // 发件和装扮管理共用当前已提交的物品目录，一次校验整单。
    internal IDisposable HoldPanelItems(JsonElement items)
    {
        if(items.GetArrayLength() is < 1 or > 9)throw new InvalidDataException("请选 1 至 9 件物品。");
        var (file,digest)=LockPvf();
        try
        {
            var index=IndexFor(digest);
            foreach(var p in items.EnumerateArray())
            {
                var id=p.GetProperty("itemId").GetInt32();
                var count=p.GetProperty("count").GetInt32();
                var name=p.GetProperty("name").GetString();
                var path=p.GetProperty("path").GetString();
                if(id<=0 || count<1||count>1000000 || IsJewelAttribute(id))throw new InvalidDataException("物品或数量无效。");
                var match=index.Items.FirstOrDefault(x=>x.id==id&&x.name==name&&x.path==path);
                if(match==null)throw new InvalidDataException($"当前客户端没有匹配的 {name} #{id}，请启用对应作品再试。");
                if(match.kind!="道具" && count!=1 && !(match.kind=="装备"&&count<=9))throw new InvalidDataException("装备、宠物和皮肤每份限一件。");
            }
            return file;
        }
        catch{file.Dispose();throw;}
    }
}

