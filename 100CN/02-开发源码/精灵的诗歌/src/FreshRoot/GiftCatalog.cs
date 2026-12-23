using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace FreshRoot;

// Frozen from this server's Script.pvf. No reward IDs supplied by a client are trusted.
public static partial class GiftCatalog
{
    private static readonly Lazy<Dictionary<long,string>> Definitions = new(() => Load("gift-resources"));
    private static readonly Lazy<Dictionary<long,string>> Kinds = new(() => Load("equipment-kinds"));
    private static Dictionary<long,string> Load(string name)
    {
        var asm=typeof(GiftCatalog).Assembly;
        using var raw=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith(name+".json.gz")))!;
        using var gzip=new GZipStream(raw,CompressionMode.Decompress);
        var result=JsonSerializer.Deserialize<Dictionary<long,string>>(gzip)!;
        if (name=="gift-resources")
        {
            FestivalTradeGoods.AddJoustBoxes(result);
            SummerFruit.AddBoxes(result);
            GoldenDust.Add(result);
        }
        foreach(var entry in name=="equipment-kinds" ? ModCatalog.Data.Kinds : ModCatalog.Data.Gifts)
            result.TryAdd(entry.Key,entry.Value);
        return result;
    }
    internal const long PureBloodAura=401590142;
    public static bool IsTitle(long id) => Kinds.Value.TryGetValue(id, out var kind) && kind == "[title name]";
    public static bool IsCreature(long id) => PetProgress.Known(id) || (Kinds.Value.TryGetValue(id, out var kind) && kind.Contains("creature"));
    public static int AvatarSlot(long id)
    {
        if(!Kinds.Value.TryGetValue(id,out var kind))return -1;
        string[] slots={"hat avatar","hair avatar","face avatar","coat avatar","pants avatar","shoes avatar","breast avatar","waist avatar","skin avatar","aurora avatar","weapon avatar","aura skin avatar"};
        return Array.IndexOf(slots,kind.Trim('[',']'));
    }
    public sealed record Reward(long Item,long Count,string Kind,int Model=3,int Ability=0,int Upgrade=0,byte Forge=0);
    public sealed record Plan(ushort Slot,long Source,List<(int Slot,long ItemId,long Count)> Inventory,
        List<(int Slot,long ItemId,int Period,long PurchasedAt,long Count,int Ability)> Avatars,
        List<Reward> Rewards,List<int> NewAvatarSlots)
    { public List<PetItem> Pets {get;init;} = new(); public uint OpenCount {get;init;}=1; internal long StoneEnd {get;init;} }
    // Values may contain bracketed quoted strings, so delimit only a tag at line start.
    private static string Section(string text,string tag)
    {
        var m=Regex.Match(text,@"(?m)^\["+Regex.Escape(tag)+@"\]\s*\r?\n(.*?)(?=^\[|\z)",RegexOptions.Singleline|RegexOptions.Multiline);
        return m.Success?m.Groups[1].Value.Trim():"";
    }
    private static long[] Numbers(string text)
    {
        var cells=text.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
        return cells.Select(c=>long.TryParse(c,out var n)?n:throw new InvalidDataException("Gift contains a nonnumeric reward field")).ToArray();
    }
    private static MatchCollection Categories(string text) =>
        Regex.Matches(text,@"(?ms)^\[booster select category\]\s*(.*?)^\[/booster select category\]");

    // MOD-0002 的档次只跟随本次合并成功的礼盒。三觉金银款和命运至尊取实际发装扮的子盒。
    // 使用与开盒相同的分类和四元组，套装限八个常规部位。SAO、ALO 单件皮肤独立保留本版 2 档。
    private static readonly Lazy<Dictionary<long,int>> CollectionGrades=new(() =>
    {
        var result=new Dictionary<long,int>();
        if(!ModCatalog.OutfitTiersEnabled)return result;
        foreach(var (box,text) in ModCatalog.Data.Gifts)
        {
            int grade=box switch
            {
                490985035 or 490985036 => 2,
                490718429 or >=490985001 and <=490985020 or >=490985031 and <=490985034 => 3,
                >=490980010 and <=490980025 or >=490980030 and <=490980045 or 490718486 or
                490948162 or 490948161 or 490718089 or 490719662 or 490719042 or 490717909 or 490716381 => 4,
                _ => 0
            };
            if(grade==0)continue;
            foreach(Match group in Categories(text))
            {
                var items=Numbers(Section(group.Groups[1].Value,"avatar"));
                for(int i=0;i+3<items.Length;i+=4)
                {
                    long id=items[i];
                    int slot=AvatarSlot(id);
                    if(grade==2 ? slot!=8 : slot is <0 or >7)continue;
                    if(!result.TryAdd(id,grade) && result[id]!=grade)
                        throw new InvalidDataException($"典藏礼盒中装扮 {id} 的品级不一致。");
                }
            }
        }
        return result;
    });
    internal static int CollectionGrade(long item)=>CollectionGrades.Value.GetValueOrDefault(item);
    private static readonly HashSet<long> CreatureConsumableIds = new(){ 24L, 25L, 26L };
    public static bool IsCreatureConsumable(long id) => CreatureConsumableIds.Contains(id);
    public static bool IsCreatureArtifact(long id) =>
        id is >0 and <=uint.MaxValue && PetArtifacts.Items.ContainsKey((uint)id) || Kinds.Value.TryGetValue(id, out var kind) && kind.Contains("artifact");
    private static string Kind(long id,string declared)
    {
        if(AvatarSlot(id)>=0)return "avatar";
        if(IsCreatureConsumable(id))return "creature_food";
        if(IsCreatureArtifact(id))return "creature_artifact";
        if(PetProgress.Known(id))return "creature";
        if(Kinds.Value.TryGetValue(id,out var kind))
        {
            if(kind.Contains("creature"))return "creature";
            if(kind.Contains("avatar"))throw new InvalidDataException("Unrecognized special avatar kind: "+kind);
            return "equipment";
        }
        return declared;
    }
    internal static bool AutoOpenSeal(long id) =>
        SealCatalog.AutoOpen(id) && Definitions.Value.TryGetValue(id,out var text) &&
        Section(text,"random option unseal")=="1";
    public static bool Contains(long id)=>Definitions.Value.ContainsKey(id);
    internal static int? OriginalSellPrice(long id)
    {
        if(!Definitions.Value.TryGetValue(id,out var text))return null;
        var match=Regex.Match(text,@"\[value\]\s*(-?\d+)");
        if(!match.Success || !long.TryParse(match.Groups[1].Value,out long value))return null;
        // The same supplied pricetable.tbl rate used by original ore sales.
        return value<=0?0:checked((int)Math.Min(int.MaxValue,value/5));
    }
    internal static bool GrowthItem(long id) => id is >=490025807 and <=490025875 or 490025990 or 490025991
        or >=490026027 and <=490026030 or >=490026170 and <=490026173;
    // The two attendance choices, Danjin and May choices share both flags.
    // The "epic exchange" flag concerns the Dark Soul Converter only.
    internal static bool BlockEpicExchange(long box) =>
        box is 490022662 or 490025787 or 490026093 or 490026292 or 490026293 or ElfRewards.EpicChoice or 490025833 or 490025848 or 490025859;
    internal static bool GrowthBoundGear(long box) => BlockEpicExchange(box) ||
        box is 490025808 or 490025809 or 490025810 or 490025834 or 490025836 or 490025837 or
            >=490025840 and <=490025845 or 490025847;
    public static Plan Build(CharRow row,byte[] body,ushort opcode,long now,long stoneEnd)
    {
        if(opcode==510||body.Length<6)return BuildOne(row,body,opcode,now,stoneEnd);
        uint count=BitConverter.ToUInt32(body,2);
        if(count is <1 or >100)throw new InvalidDataException("Gift batch count must be between one and one hundred");
        if(count==1)return BuildOne(row,body,opcode,now,stoneEnd);
        // A nested box can occupy the same slot. Only the original stack belongs to this request.
        ushort slot=BitConverter.ToUInt16(body,0);
        var stack=CharStore.GetInventory(row).SingleOrDefault(i=>i.Slot==slot);
        if(stack.ItemId<=0 || stack.Count<count)
            throw new InvalidDataException("礼盒数量不足。");
        if(PassItems.CargoTool(stack.ItemId)!=0)
            throw new InvalidDataException("金库扩展券请一次只使用一个。");
        var single=(byte[])body.Clone();BitConverter.GetBytes(1u).CopyTo(single,2);
        Plan final=null;var rewards=new List<Reward>();var slots=new List<int>();
        for(int i=0;i<count;i++){
            final=BuildOne(row,single,opcode,now,stoneEnd);
            if(final.Source!=stack.ItemId)throw new InvalidDataException("礼盒堆叠已变化。");
            rewards.AddRange(final.Rewards);slots.AddRange(final.NewAvatarSlots);
            if(rewards.Count>4096)throw new InvalidDataException("Gift batch contains too many rewards");
            row=CharStore.PreviewGift(row,final);
        }
        return final with{Rewards=rewards,NewAvatarSlots=slots,OpenCount=count};
    }
    private static Plan BuildOne(CharRow row,byte[] body,ushort opcode,long now,long stoneEnd)
    {
        if(body.Length<3)throw new InvalidDataException("Gift request is truncated");
        ushort slot=BitConverter.ToUInt16(body,0);
        var inventory=CharStore.GetInventory(row).ToList();
        var source=inventory.SingleOrDefault(i=>i.Slot==slot);
        if(source.ItemId<=0 || source.Count<1 || !Definitions.Value.TryGetValue(source.ItemId,out var text))
            throw new InvalidDataException("No gift definition for the item in this slot");
        // These two legacy boxes reference 54 IDs absent from both
        // equipment.lst and the active palace template set. Keep the box.
        if(PalaceGifts.Incomplete(source.ItemId))
            throw new InvalidDataException("本版玉荣索引不全，已保留礼盒。");
        if(source.ItemId==ElfRewards.WeeklyBox && inventory.Any(i=>i.ItemId==ElfRewards.WeeklyPass))
            throw new InvalidDataException("物品栏中只能持有一张无尽之裂缝注视者通行证。");
        var runeBox=RuneGifts.Box(source.ItemId);
        if(runeBox!=null && !runeBox.Allowed(row))
            throw new InvalidDataException("当前职业不能使用该护石或符文礼盒。");
        if(!GrowingRelic.Allowed(source.ItemId,row.Job))
            throw new InvalidDataException("此支援礼盒仅供女格斗家使用。");
        if(CharStore.LockedInBag(row,slot))
            throw new InvalidDataException("礼盒所在格已锁定。");
        foreach(var policy in new[]{"usable date","enable period","usable count","use limit","set epic exchange instance type","set disjoint instance type","set ban transport stone"})
        {
            if(RestrictedChoiceBox(source.ItemId) && policy is "set disjoint instance type" or "set ban transport stone")continue;
            if(policy=="set disjoint instance type" && (source.ItemId==ElfRewards.SetBox||GrowingRelic.Box(source.ItemId)||GrowthBoundGear(source.ItemId)||runeBox!=null||PcRoomRental.Box(source.ItemId)))continue;
            if(policy=="set epic exchange instance type" && (BlockEpicExchange(source.ItemId) || AssaultExchange.BoundGift(source.ItemId)))continue;
            if(Regex.IsMatch(text,@"(?m)^\["+Regex.Escape(policy)+@"\]"))
                throw new InvalidDataException("Gift requires an unavailable source policy: "+policy);
        }
        string minimum=Section(text,"minimum level"),maximum=Section(text,"maximum level");
        if((int.TryParse(minimum,out var min)&&row.Level<min)||(int.TryParse(maximum,out var max)&&row.Level>max))
            throw new InvalidDataException("Character level does not meet this gift's requirement");
        string type=Section(text,"stackable type");
        var rewards=new List<Reward>();
        if(opcode==510)
        {
            if(body.Length!=3 || body[2]!=0 || !type.StartsWith("`[usable cera package]`"))
                throw new InvalidDataException("Invalid fixed package request");
            long[] values=Numbers(Section(text,"package data"));
            if(values.Length==0 || values.Length%2!=0)throw new InvalidDataException("Invalid package data");
            for(int i=0;i<values.Length;i+=2)rewards.Add(new(values[i],values[i+1],Kind(values[i],"stackable")));
        }
        else
        {
            if(body.Length<6 || BitConverter.ToUInt32(body,2)!=1)throw new InvalidDataException("Gift opens must be one complete transaction");
            if(type.StartsWith("`[booster selection]`"))
                ReadSelection(text,body,rewards,source.ItemId);
            else if(type.StartsWith("`[booster]`") || type.StartsWith("`[booster random]`"))
            {
                if(body.Length!=6 && !(body.Length==8 && body[6]==0 && body[7]==0))throw new InvalidDataException("Random gift must not contain client-chosen rewards");
                if(runeBox!=null)runeBox.Draw(row,rewards);
                else ReadRandom(text,rewards);
                // All 20 CN first-clear descriptions explicitly promise one 490025699.
                // Only the item goes to the bag. Research is earned on actual use.
                if(ElfRewards.FirstBox(source.ItemId) && rewards.Any(r=>r.Item==WorldTreeStory.Reward) &&
                    !rewards.Any(r=>r.Item==ElfRewards.ResearchItem))
                    rewards.Add(new(ElfRewards.ResearchItem,1,"stackable"));
            }
            else throw new InvalidDataException("Item is not a booster gift");
        }
        // 490023517 lists the permanent aura under [etc]. Never send it to
        // the tradable, disassemblable equipment bag if the avatar index is absent.
        if (source.ItemId==490023517 && (rewards.Count!=1 ||
            rewards[0] is not {Item:PureBloodAura,Count:1,Kind:"avatar"} || AvatarSlot(PureBloodAura)!=9))
            throw new InvalidDataException("纯血者光环缺少本版装扮资料，保留礼盒。");
        if(runeBox!=null)
        {
            if(rewards.Count!=runeBox.Count)throw new InvalidDataException("护石与符文数量有误。");
            for(int i=0;i<rewards.Count;i++)
            {
                var reward=rewards[i];
                if(reward.Count!=1 || RuneBook.Find(reward.Item) is not { } entry || runeBox.Own && !entry.Own(row))
                    throw new InvalidDataException("护石或符文不符合该礼盒的转职要求。");
                rewards[i]=reward with{Kind="growth-stone"};
            }
        }
        else if(PassItems.CargoTool(source.ItemId) is >0 and var tool)
        {
            if(rewards.Count!=1 || rewards[0].Item!=tool || rewards[0].Count!=1)
                throw new InvalidDataException("金库扩展券和本版容量不符。");
            if(CharStore.GetCargoStage(row)>=PassItems.CargoStage(tool))
                throw new InvalidDataException("当前金库已达到扩展券的容量。");
            rewards[0]=rewards[0] with {Kind="pass-cargo"};
        }
        else if(source.ItemId==490710351)
        {
            // In this surprise box four one-day contracts use the [etc] pool.
            // Keep the original draw. A drawn 490710283 is itself a box.
            if(rewards.Count!=1)throw new InvalidDataException("探险记惊喜礼盒内容不符。");
            if(rewards[0].Item is 10000391 or 43 or 30 or 2660703)
            {
                if(rewards[0].Count!=1 || !PremiumContracts.Rules.TryGetValue(rewards[0].Item,out var rule) ||
                    rule.Seconds!=86400)throw new InvalidDataException("契约时长不符。");
                rewards[0]=rewards[0] with {Kind="premium"};
            }
        }
        else if(ModCatalog.Data.Gifts.ContainsKey(source.ItemId) &&
            (source.ItemId==490985041 || rewards.Any(r=>ModCatalog.Flag(r.Item)!=null)))
        {
            if(source.ItemId==490985041 && (rewards.Count!=1 ||
                rewards[0].Item is <260923001 or >260923317 || ModCatalog.Flag(rewards[0].Item)==null))
                throw new InvalidDataException("请选择一枚有效的异界勋章。");
            for(int i=0;i<rewards.Count;i++)
            {
                var r=rewards[i];
                if(ModCatalog.Flag(r.Item)==null)continue;
                if(r.Kind!="equipment" || r.Count!=1 || r.Upgrade!=0 || r.Forge!=0 ||
                   !MedalDaphne.Data.Value.Flags.ContainsKey(r.Item))
                    throw new InvalidDataException("作品勋章登记、数量或强化状态错误。");
                rewards[i]=r with {Kind="growth-medal"};
            }
        }
        else if(PassItems.MedalBox(source.ItemId))
        {
            if(rewards.Count!=1 || rewards[0].Count!=1 ||
                !(source.ItemId==490710317 ? MedalDaphne.Data.Value.Flags.ContainsKey(rewards[0].Item)
                    : MedalDaphne.Data.Value.Gems.ContainsKey(rewards[0].Item)))
                throw new InvalidDataException("勋章或守护珠资料不符。");
            rewards[0]=rewards[0] with {Kind="growth-medal"};
        }
        else if(source.ItemId is 490021775 or 490021625)
        {
            // 累积在线得好礼的源表把 42 写在 stackable，把守护珠写在 etc。
            // 保留界面用的原始编号，入账走角色复活币和独立勋章栏。
            for(int i=0;i<rewards.Count;i++)
            {
                var grant=rewards[i];
                if(source.ItemId==490021775 && grant.Item==42 && grant.Count is >=1 and <=5)
                    rewards[i]=grant with {Kind="coin"};
                else if(source.ItemId==490021625 && grant.Count==1 &&
                        MedalDaphne.Data.Value.Gems.ContainsKey(grant.Item))
                    rewards[i]=grant with {Kind="growth-medal"};
                else throw new InvalidDataException("在线礼盒的内容与本版奖励表不一致。");
            }
        }
        else if(GrowthItem(source.ItemId))
        {
            for(int i=0;i<rewards.Count;i++)
            {
                var reward=rewards[i];
                // 42 是普通复活币，和 1 一同计入角色复活币槽。勋章和护石使用独立背包。
                if(reward.Item is 42 or 1)rewards[i]=reward with{Kind="coin"};
                else if(source.ItemId==490025817 && reward.Item==110)rewards[i]=reward with{Kind="silver"};
                else if(source.ItemId is 490025835 or 490025839 && MedalDaphne.Dedicated(reward.Item))
                    rewards[i]=reward with{Kind="growth-medal"};
            }
        }
        if(rewards.Count==0 || rewards.Count>4096 || rewards.Any(r=>r.Item<=0 || r.Item>=uint.MaxValue || r.Count<1 || r.Count>int.MaxValue))
            throw new InvalidDataException("Invalid gift reward identity or count");
        // Plan every row first. Failure leaves both the source and all rewards untouched.
        int at=inventory.FindIndex(i=>i.Slot==slot);
        int consume=GoldenDust.Cost(source.ItemId);
        if(source.Count<consume)throw new InvalidDataException("材料数量不足。");
        if(source.Count==consume)inventory.RemoveAt(at);else inventory[at]=(slot,source.ItemId,source.Count-consume);
        // [need material] belongs to purchase. Ribek's seven boxes also have [booster material].
        if(AeternaCN.OutfitBox(source.ItemId))
            inventory=CharStore.PlanExpeditionOutfit(row,slot,source.ItemId,rewards);
        var avatars=CharStore.GetAvatarInventory(row).ToList();var added=new List<int>();var pets=PetInventory.Read(row);
        foreach(var reward in rewards)
        {
            if(EpicPieceCN.SelectBox(source.ItemId))
            {
                if (reward.Kind!="stackable" || !EpicPieceCN.ValidGift(source.ItemId,reward.Item,reward.Count))
                    throw new InvalidDataException("史诗碎片与本版图鉴不符，已保留礼盒。");
                continue;
            }
            if(reward.Kind is "premium" or "silver" or "pass-cargo" or "growth-stone" or "growth-medal" || AdventureRules.Currency(reward.Item) != TeamCurrency.None)continue;
            if(reward.Kind=="coin")
            {
                long balance=inventory.Where(i=>i.ItemId==1).Sum(i=>i.Count);
                if(balance<0 || balance>int.MaxValue-reward.Count || inventory.Any(i=>i.Slot==1 && i.ItemId!=1))
                    throw new InvalidDataException("复活币栏无法继续存入，礼盒已保留。");
                inventory.RemoveAll(i=>i.ItemId==1);
                inventory.Add((1,1,balance+reward.Count));
                continue;
            }
            if(reward.Kind=="creature")
            {
                for(long n=0;n<reward.Count;n++)
                {
                    int free=CharStore.FirstFreeSlot(pets.Where(p=>p.Slot>=0&&p.Slot<=159).Select(p=>p.Slot).ToHashSet(),0,159);
                    if(free<0)throw new InvalidDataException("Pet inventory is full");
                    uint serial=checked(pets.Where(p=>PetInventory.IsCreatureSlot(p.Slot)).Select(p=>p.Serial).DefaultIfEmpty(0u).Max()+1);
                    pets.Add(PetProgress.New(free,(uint)reward.Item,serial));
                }
                continue;
            }
            if(reward.Kind=="creature_artifact")
            {
                for(long n=0;n<reward.Count;n++)
                {
                    int free=CharStore.FirstFreeSlot(pets.Where(p=>PetInventory.IsArtifactSlot(p.Slot)).Select(p=>p.Slot).ToHashSet(),160,215);
                    if(free<0)throw new InvalidDataException("Pet artifact inventory is full");
                    pets.Add(new PetItem(free,(uint)reward.Item,1u));
                }
                continue;
            }
            if(reward.Kind=="creature_food")
            {
                int existingFood=pets.FindIndex(p=>PetInventory.IsFoodSlot(p.Slot)&&p.Item==(uint)reward.Item);
                if(existingFood>=0)
                {
                    var oldFood=pets[existingFood];
                    long total=checked((long)oldFood.Serial+reward.Count);
                    if(total>int.MaxValue)throw new InvalidDataException("Pet food stack capacity exceeded");
                    pets[existingFood]=oldFood with{Serial=(uint)total};
                }
                else
                {
                    int free=CharStore.FirstFreeSlot(pets.Where(p=>PetInventory.IsFoodSlot(p.Slot)).Select(p=>p.Slot).ToHashSet(),216,271);
                    if(free<0)throw new InvalidDataException("Pet food inventory is full");
                    pets.Add(new PetItem(free,(uint)reward.Item,(uint)reward.Count));
                }
                continue;
            }
            if(reward.Kind=="avatar")
            {
                // PVF avatar tuple field 3 is a socket-row index, not a duration.
                if(reward.Model is <0 or >65535)throw new InvalidDataException("Invalid avatar socket row");
                for(long count=0;count<reward.Count;count++)
                {
                    int free=CharStore.FirstFreeSlot(avatars.Select(a=>a.Slot).ToHashSet(),0,CharStore.LastAvatarSlot(row));
                    if(free<0)throw new InvalidDataException("Avatar inventory is full");
                    avatars.Add((free,reward.Item,3,now,1,reward.Ability));added.Add(free);
                }
            }
            else
            {
                if(reward.Kind is not ("etc" or "stackable" or "equipment" or "emblem" or "booster"))
                    throw new InvalidDataException("Unsupported gift reward kind: "+reward.Kind);
                // List 47 and 48 have their own capacity, checked once
                // for the whole batch at commit. Do not stage on list 0.
                if(JadeInventory.IsCompass(reward.Item) || JadeInventory.IsJade(reward.Item))continue;
                if (!CharStore.PlaceInBag(row,inventory,reward.Item,reward.Count,out _,
                    gear:reward.Kind=="equipment",emblem:reward.Kind=="emblem",stoneEnd:stoneEnd))
                    throw new InvalidDataException("Gift cannot fit in unlocked inventory slots");
            }
        }
        return new(slot,source.ItemId,inventory,avatars,rewards,added){Pets=pets,StoneEnd=stoneEnd};
    }
    private static void ReadSelection(string text,byte[] body,List<Reward> rewards,long source)
    {
        if(body.Length<14 || body.Length>2305 || body[^1]!=0)throw new InvalidDataException("Incomplete gift selection");
        var categories=Categories(text);
        string chosen=null;
        foreach(Match block in categories)
        {
            var header=Regex.Match(block.Groups[1].Value,@"^\s*(\d+)\s+(\d+)\s+");
            if(header.Success && int.Parse(header.Groups[1].Value)==body[6] && int.Parse(header.Groups[2].Value)==body[7])
            {if(chosen!=null)throw new InvalidDataException("Ambiguous gift category");chosen=block.Groups[1].Value[header.Length..];}
        }
        if(chosen==null)throw new InvalidDataException("Gift category or color is not in the resource");
        int upgrade=0;
        byte forge=0;
        if(DarkDimensionCN.RemodelGift(source))
        {
            if (!int.TryParse(Section(chosen,"booster equipment upgrade"),out upgrade) ||
                upgrade!=DarkDimensionCN.RemodelStep(source))
                throw new InvalidDataException("轮回装备的改造阶段与原礼盒不符。");
            chosen=Regex.Replace(chosen,@"(?m)^\[booster equipment upgrade\]\s*\d+\s*","");
        }
        else if(source is >=10325863 and <=10325865)
        {
            if (Section(chosen,"booster equipment grade")!="5")
                throw new InvalidDataException("奥兹玛史诗自选礼盒品级不符。");
            chosen=Regex.Replace(chosen,@"(?m)^\[booster equipment grade\]\s*5\s*","");
        }
        else if(source==490015890)
        {
            // Grade 3 is a category label on this STK-only selection.
            if(Section(chosen,"booster equipment grade")!="3")
                throw new InvalidDataException("杜罗西武器宝珠礼盒等级不符。");
            chosen=Regex.Replace(chosen,@"(?m)^\[booster equipment grade\]\s*3\s*","");
        }
        else if(source==490018657)
        {
            if(Section(chosen,"booster equipment grade")!="4" ||
               !int.TryParse(Section(chosen,"booster equipment upgrade"),out upgrade) || upgrade!=10 ||
               !byte.TryParse(Section(chosen,"booster equipment separate"),out forge) || forge!=3)
                throw new InvalidDataException("租赁武器属性与本版数据不符。");
            chosen=Regex.Replace(chosen,@"(?m)^\[booster equipment (?:grade|upgrade|separate)\]\s*\d+\s*","");
        }
        else if(source==490025833 || GrowingRelic.Forge(source)>0)
        {
            if(!int.TryParse(Section(chosen,"booster equipment upgrade"),out upgrade) ||
               !byte.TryParse(Section(chosen,"booster equipment separate"),out forge) ||
               (source==490025833 ? (upgrade!=12||forge!=8) : (upgrade!=10||forge!=GrowingRelic.Forge(source))))
                throw new InvalidDataException("成长活动武器属性与本版数据不符。");
            chosen=Regex.Replace(chosen,@"(?m)^\[booster equipment (?:upgrade|separate)\]\s*\d+\s*","");
        }
        var products=new List<Reward>();
        foreach(Match block in Regex.Matches(chosen,@"(?ms)^\[([^/\]\r\n]+)\]\s*(.*?)^\[/\1\]"))
        {
            string kind=block.Groups[1].Value;
            if(kind is not ("avatar" or "equipment" or "stackable" or "etc" or "creature" or "emblem"))
                throw new InvalidDataException("Unsupported gift category field: "+kind);
            long[] values=Numbers(block.Groups[2].Value);int width=kind=="avatar"?4:2;
            if(values.Length==0 || values.Length%width!=0)throw new InvalidDataException("Malformed gift reward tuple");
            for(int i=0;i<values.Length;i+=width)
            {
                if(kind=="avatar" && values[i+3]!=0)throw new InvalidDataException("Unsupported avatar resource period");
                // 本版有的武器子箱列在 [equipment] 内，有的防具列在 [etc] 内。
                string actual=source==490023449 && values[i]==10316033 ? "stackable" : Kind(values[i],kind);
                // CN100 adventure shop lists selection boxes under [equipment].
                // Only the outer gift yields a consumable. The next choice is gear.
                if(source is 10312673 or 10316423 or 10316424 && kind=="equipment" &&
                    values[i+1]==1 && !Kinds.Value.ContainsKey(values[i]) &&
                    Definitions.Value.TryGetValue(values[i],out var child) &&
                    Section(child,"stackable type").StartsWith("`[booster selection]`",StringComparison.Ordinal))
                    actual="stackable";
                // Dorothy's earring and weapon bead boxes list consumables
                // under [equipment]. The five referenced STKs are enchant waste.
                if(kind=="equipment" && values[i+1]==1 &&
                    (source==490023405 && values[i]==490023399 ||
                     source==490015890 && values[i] is >=490015891 and <=490015894))
                    actual="stackable";
                // The flower box and both journey boxes store the 23 emblems under [equipment].
                if(source is 490025791 or 490026188 or 490026189)
                {
                    if(kind!="equipment" || values[i+1]!=1 || !MedalDaphne.Data.Value.Emblems.ContainsKey(values[i]))
                        throw new InvalidDataException("徽章和本版礼盒内容不符。");
                    actual="emblem";
                }
                // 波西亚的指引 12443..12445。原表把九个 STK 子礼盒列在 [equipment]。
                if(source==490022958)
                {
                    if(values[i] is <490022959 or >490022967 || values[i+1]!=1 || !Contains(values[i]))
                        throw new InvalidDataException("8级神器装备礼盒的子礼盒与本版不符。");
                    actual="stackable";
                }
                // These two tables put jars and common materials under [equipment].
                if(source==ElfRewards.SetBox || source==490025695)
                {
                    if(values[i+1]!=1 || !(source==ElfRewards.SetBox ? ElfRewards.SetJar(values[i]) : ElfRewards.Gem(values[i])))
                        throw new InvalidDataException("精灵活动礼盒内容与原表不符。");
                    actual="stackable";
                }
                if(GrowingRelic.Box(source))
                {
                    if(GrowingRelic.Child(source,values[i]))actual="stackable";
                    else if(GrowingRelic.Equipment(values[i]))actual="equipment";
                    else throw new InvalidDataException("圣物产物与原版不一致。");
                }
                products.Add(new(values[i],values[i+1],actual,kind=="avatar"?(int)values[i+2]:3));
            }
        }
        // Reject modifiers rather than silently issuing an incorrectly configured item.
        string remainder=Regex.Replace(chosen,@"(?ms)^\[([^/\]\r\n]+)\]\s*(.*?)^\[/\1\]","").Trim();
        if(remainder.Length!=0 || products.Count==0)throw new InvalidDataException("Gift has unsupported category modifiers");
        // 10314743 的 0/0 类首尾均列 101000878×1。自选一件，合并完全相同的候选。
        if(source==10314743)products=products.Distinct().ToList();
        int selection=int.Parse(Section(text,"booster selection num"));int count=selection==0?products.Count:selection;
        if(count<1 || count>255)throw new InvalidDataException("Invalid gift selection count");
        int attrOffset=8+4*count;
        if(attrOffset>=body.Length || body.Length!=10+4*count+5*body[attrOffset])throw new InvalidDataException("Gift choices do not match the resource count");
        var ids=Enumerable.Range(0,count).Select(i=>(long)BitConverter.ToUInt32(body,8+4*i)).ToArray();
        if(ids.Distinct().Count()!=ids.Length || ids.Any(id=>products.All(p=>p.Item!=id)) || (selection==0&&!ids.ToHashSet().SetEquals(products.Select(p=>p.Item))))
            throw new InvalidDataException("Client selected a reward outside this gift");
        var abilities=new Dictionary<long,int>();
        for(int i=0;i<body[attrOffset];i++)
        {
            int pos=attrOffset+1+5*i;long id=BitConverter.ToUInt32(body,pos);int ability=body[pos+4];
            // Some 0.5.0 gifts use native equipment, so a MOD-only lookup misses them.
            // Preserve each actual box/item pairing and any future selectable options.
            if(ModCatalog.Data.Gifts.ContainsKey(source) && Kinds.Value.TryGetValue(id,out var registered) &&
               LegacyGiftPacks.FixedAvatar(source,id,registered) && !AvatarOptionRules.HasGiftOptions(id) &&
               (!ModCatalog.Data.Avatars.TryGetValue(id,out var entry) ||
                entry is { AbilityCase: 0, Options.Length: 0 }))
            {
                if(ability is not (0 or byte.MaxValue))
                    throw new InvalidDataException("该武器装扮或光环没有可选属性。");
                ability=0;
            }
            if(ability==byte.MaxValue && MayRewardsCN.PandaGift(source) && MayRewardsCN.PandaOutfit(id))
                ability=0;
            // All 16 job groups in the Danjin set only contain a fixed helmet and cape.
            if(ability==byte.MaxValue && source==490026193)ability=0;
            if(ability==byte.MaxValue && AeternaCN.OutfitBox(source))ability=0;
            // 森中仙灵的原版武器装扮和光环没有可选属性，FF 代表无选项。
            if(ability==byte.MaxValue && source is 490710900 or 490710901 &&
               ForestOutfits.Rules.TryGetValue(id,out var original) &&
               original is { AbilityCase: 0, Options.Length: 0 })
                ability=0;
            // 作品内的固定武器装扮、光环。FF 是客户端的无选项标记，不接受伪造属性。
            // 本版联动原件直接引用原编号，没有额外的装备增量或 ModRules.Avatar。
            if(ModCatalog.Data.Gifts.ContainsKey(source) && !AvatarOptionRules.HasGiftOptions(id) &&
               (source is 490985121 or 490985131 && id is 101600023 or 101600024 or 112600021 ||
                source is 490985124 or 490985134 && id is 101590023 or 101590024 ||
                ModCatalog.Data.Kinds.TryGetValue(id,out var kind) && kind is "[weapon avatar]" or "[aurora avatar]" &&
                ModCatalog.Data.Avatars.TryGetValue(id,out var avatar) &&
                avatar is { AbilityCase: 0, Options.Length: 0 }))
            {
                if(ability is not (0 or byte.MaxValue))
                    throw new InvalidDataException("该武器装扮或光环没有可选属性。");
                ability=0;
            }
            if(!ids.Contains(id) || ability==255 || !abilities.TryAdd(id,ability) || products.Single(p=>p.Item==id).Kind!="avatar")
                throw new InvalidDataException("Invalid gift avatar option");
        }
        foreach(long id in ids)
        {
            var selected=abilities.TryGetValue(id,out int option) ? option : (int?)null;
            var product=products.Single(p=>p.Item==id);
            if(AeternaCN.OutfitBox(source) && selected.GetValueOrDefault()!=0)
                throw new InvalidDataException("永恒大陆套装无可选属性。");
            if(source==490026193 && (products.Count!=2 || selection!=0 || product.Kind!="avatar" ||
                product.Count!=1 || selected.GetValueOrDefault()!=0))
                throw new InvalidDataException("土罐头盔和斗篷须选同一组，两件都没有可选属性。");
            if(MayRewardsCN.PandaGift(source) &&
                (product.Kind!="avatar" || !MayRewardsCN.PandaOutfit(id) || selected.GetValueOrDefault()!=0))
                throw new InvalidDataException("熊猫装扮没有可选属性。");
            int ability=product.Kind=="avatar" && SewingCatalogCN.Box(source)
                ? AvatarOptionRules.SewingOption(id,selected) : AvatarOptionRules.GiftOption(id,selected,source);
            rewards.Add(product with { Ability=ability,Upgrade=upgrade,Forge=forge });
        }
    }
    private static void ReadRandom(string text,List<Reward> rewards)
    {
        var region=Regex.Match(text,@"(?ms)^\[booster info\]\s*(.*?)^\[/booster info\]");
        if(!region.Success)throw new InvalidDataException("Missing random gift pools");
        string content=region.Groups[1].Value;
        var blocks=Regex.Matches(content,@"(?ms)^\[([^/\]\r\n]+)\]\s*(.*?)^\[/\1\]");
        if(Regex.Replace(content,@"(?ms)^\[([^/\]\r\n]+)\]\s*(.*?)^\[/\1\]","").Trim().Length!=0)
            throw new InvalidDataException("Unsupported random gift pool modifier");
        foreach(Match pool in blocks)
        {
            string kind=pool.Groups[1].Value;
            if(kind is not ("etc" or "equipment" or "stackable" or "emblem" or "booster" or "avatar" or "creature" or "cera"))
                throw new InvalidDataException("Unsupported conditional random gift pool: "+kind);
            long[] values=Numbers(pool.Groups[2].Value);int width=kind=="avatar"?5:3;
            if(values.Length<1 || values[0]<1 || values[0]>255 || (values.Length-1)%width!=0)throw new InvalidDataException("Invalid random gift pool shape");
            long total=0;
            for(int i=1;i<values.Length;i+=width){if(values[i+1]<0)throw new InvalidDataException("Negative gift probability");total=checked(total+values[i+1]);}
            if(total<=0 || total>int.MaxValue)throw new InvalidDataException("Invalid gift total probability");
            for(int draw=0;draw<values[0];draw++)
            {
                int ticket=RandomNumberGenerator.GetInt32((int)total);long cumulative=0;
                for(int i=1;i<values.Length;i+=width)
                {
                    cumulative+=values[i+1];if(ticket>=cumulative)continue;
                    if(kind=="avatar" && (values[i+3]!=0 || values[i+4]<0 || values[i+4]>=255))throw new InvalidDataException("Unsupported random avatar period/ability");
                    rewards.Add(new(values[i],values[i+2],kind=="cera"?(values[i]==1?"coin":PremiumContracts.Rules.ContainsKey(values[i])?"premium":Kind(values[i],"stackable")):Kind(values[i],kind),3,kind=="avatar"?(int)values[i+4]:0));break;
                }
            }
        }
    }
    public static byte[] Opened(Plan plan)
    {
        using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);
        writer.Write((byte)1);writer.Write((byte)0);writer.Write((uint)plan.Source);writer.Write(plan.Slot);writer.Write(plan.OpenCount);writer.Write(0u);writer.Write((ushort)plan.Rewards.Count);
        foreach(var reward in plan.Rewards){writer.Write((uint)reward.Item);writer.Write((uint)reward.Count);writer.Write((byte)0);writer.Write((byte)1);}
        return stream.ToArray();
    }
}


