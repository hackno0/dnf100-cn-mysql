using System;using System.Linq;using System.Collections.Generic;using System.Text.Json;using System.IO.Compression;
namespace FreshRoot;
public static class EquipmentMetadata {
 // Snapshot of [equipment type] and shop sale price from the client PVF.
 private static readonly Lazy<Dictionary<long,int[]>> WearSale = new(() => {
     using var f = typeof(EquipmentMetadata).Assembly.GetManifestResourceStream("FreshRoot.wear-sale.json.gz")!;
     using var z = new GZipStream(f,CompressionMode.Decompress);
     var wear=JsonSerializer.Deserialize<Dictionary<long,int[]>>(z)!;
     foreach(var entry in ModCatalog.Data.Kinds)
         if(entry.Value=="[title name]")wear.TryAdd(entry.Key,[17,-1]);
     return wear;
 });
 public static int WornSlot(long id) => WearSale.Value.TryGetValue(id,out var row) ? row[0] : -1;
 public static int SellPrice(long id) => PcRoomRental.IsRental(id) || PrivilegeRentals.Contains(id) ? 0 : WearSale.Value.TryGetValue(id,out var row) ? row[1] : -1;
 private static readonly Lazy<Dictionary<int,int[]>> Data=new(()=>{
     using var f=typeof(EquipmentMetadata).Assembly.GetManifestResourceStream("FreshRoot.equipment-meta.json.gz")!;
     using var z=new GZipStream(f,CompressionMode.Decompress);
     var data=JsonSerializer.Deserialize<Dictionary<int,int[]>>(z)!;
     foreach(var entry in ModCatalog.Data.Kinds)
     {
         if(ModCatalog.Flag(entry.Key) is {} medal)
         {
             data.TryAdd(checked((int)entry.Key),[medal.Rarity,medal.Level,0]);
             continue;
         }
         int grade=GiftCatalog.CollectionGrade(entry.Key);
         int rarity=grade>0 ? grade-1 : entry.Value is "[title name]" or "[creature]" ? 2 : 0;
         data.TryAdd(checked((int)entry.Key),[rarity,1,0]);
     }
     return data;
 });
 public static int Rarity(long id)=>Data.Value.TryGetValue((int)id,out var r)?r[0]:-1;
 public static int Level(long id)=>Data.Value.TryGetValue((int)id,out var r)?r[1]:0;
 private static readonly Lazy<Dictionary<int,int>> PriceData=new(()=>{using var f=typeof(EquipmentMetadata).Assembly.GetManifestResourceStream("FreshRoot.equipment-price.json.gz")!;using var z=new GZipStream(f,CompressionMode.Decompress);return JsonSerializer.Deserialize<Dictionary<int,int>>(z)!;});
 public static int Price(long id)=>PriceData.Value.TryGetValue((int)id,out var p)?p:-1;
}
