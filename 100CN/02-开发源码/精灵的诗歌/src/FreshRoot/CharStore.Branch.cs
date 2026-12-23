using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore
{
    public static byte GetGrowType(CharRow row)
    {
        using var doc=JsonDocument.Parse(row.StateJson);
        byte stored = doc.RootElement.TryGetProperty("grow_type",out var value)?value.GetByte():(byte)0;
        return NormalizeCareer(row.Job,stored);
    }
    // These two .chr files have only [growtype 1]. Quests 2680, 5135
    // and 5139 use branch 0. Preserve the high nibble for each awakening.
    internal static byte NormalizeCareer(int job, byte grow) =>
        job is 9 or 10 && (grow & 15) == 1 ? (byte)(grow & 0xF0) : grow;
    public static byte ReadCreationBranch(ReadOnlySpan<byte> options)
    {
        if(options.IsEmpty)return 0;
        // V34 sends U16 reserved + FF 00 + U32 branch (8 bytes).
        // Also accept the extended form with an additional U32 reserved prefix.
        int prefixLength = options.Length switch { 8 => 4, 12 => 8, _ => 0 };
        if(prefixLength == 0
            || options[..(prefixLength-2)].IndexOfAnyExcept((byte)0)>=0
            || options[prefixLength-2]!=255 || options[prefixLength-1]!=0
            || options[prefixLength]>5
            || options[(prefixLength+1)..].IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("Unsupported character creation branch options");
        return options[prefixLength];
    }
    public CharRow SetGrowType(CharRow expected,byte grow) => SelectBranch(expected,grow,false);

    // The mail intent belongs to the same save as the real branch change. Selecting a
    // character with an existing branch or replaying C1880 cannot create a new intent.
    private const string GrowthJobMail = "level_acc_select_job_mail";
    internal CharRow SelectBranch(CharRow expected,byte grow,bool eventOpen)
    {
        if(!SkillBranches.HasBranch(expected.Job, grow) || GetGrowType(expected) != 0 || grow == 0) return null;
        var state=JsonNode.Parse(expected.StateJson)!.AsObject();state["grow_type"]=grow;
        if (eventOpen && expected.Level is >=1 and <100 && expected.Id>0 &&
            GetBladeSong(expected.AccountId, expected.Id).CharId==expected.Id && (grow&15)!=0)
            state[GrowthJobMail]=(int)(grow&15);
        GrantGrowthSkills(state, expected.Job, 0, expected.Level, grow, expected.Level);
        return CommitCharacterState(expected,state.ToJsonString());
    }

    internal static bool PendingGrowthJobMail(CharRow row)
    {
        if (row==null || !row.StateJson.Contains(GrowthJobMail,StringComparison.Ordinal)) return false;
        var state=JsonNode.Parse(row.StateJson)!.AsObject();
        return state[GrowthJobMail] is JsonValue value && value.TryGetValue<int>(out int branch) &&
            branch>0 && branch==(GetGrowType(row)&15) && SkillBranches.HasBranch(row.Job,branch);
    }

    internal CharRow FinishGrowthJobMail(CharRow expected)
    {
        if (!PendingGrowthJobMail(expected)) return expected;
        var state=JsonNode.Parse(expected.StateJson)!.AsObject();
        state.Remove(GrowthJobMail);
        return CommitCharacterState(expected,state.ToJsonString());
    }
}
public static class SkillBranches
{
    private static readonly Lazy<System.Collections.Generic.Dictionary<int,System.Collections.Generic.Dictionary<int,int[][]>>> InitialGrants=new(()=>{
        var asm=typeof(SkillBranches).Assembly;using var input=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith("initial-job-skills.json")))!;
        return JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<int,System.Collections.Generic.Dictionary<int,int[][]>>>(input)!;
    });
    // [max grow count] excludes unused branches even where stray skill rows remain.
    internal static bool HasBranch(int job, int branch) =>
        CharacterStats.HasBranch(job,branch) &&
        InitialGrants.Value.TryGetValue(job, out var groups) &&
        groups.TryGetValue(branch, out var rows) && rows.Length != 0;

    // A branch can explicitly cancel a shared rank. The sixth group in
    // atswordman.chr contains [skill] 1 0 1, overriding the base 1 1 1.
    private static System.Collections.Generic.IEnumerable<int[]> BasicGrants(int job,int branch,int level)
    {
        if (!InitialGrants.Value.TryGetValue(job,out var groups)) yield break;
        var extra = branch != 0 && groups.TryGetValue(branch,out var branchRows)
            ? branchRows : Array.Empty<int[]>();
        if (groups.TryGetValue(0,out var common))
            foreach (var row in common)
                if (row.Length == 3 && row[1] > 0 &&
                    !extra.Any(v=>v.Length==3 && v[0]==row[0] && v[1]==0 && v[2]<=level))
                    yield return row;
        foreach (var row in extra)
            if (row.Length == 3 && row[1] > 0) yield return row;
    }
    public static void Grant(System.Collections.Generic.Dictionary<int,(int Level,int Slot)> skills,byte grow,int level,int job=0)
    {
        var basic=BasicGrants(job,grow&15,level);
        var used=skills.Values.Select(s=>s.Slot).ToHashSet();
        foreach(var row in basic.Concat(AwakeningProfiles.SkillFloors(job,grow))) {
            if(row.Length!=3||row[2]>level||skills.TryGetValue(row[0],out var old)&&old.Level>=row[1])continue;
            var def=Get(job,row[0],grow);if(def==null)continue;
            int slot=skills.TryGetValue(row[0],out old)?old.Slot:SkillCatalog.AllocateSlot(used,def.Active);used.Add(slot);skills[row[0]]=(row[1],slot);
        }
    }
    public static int[][] Initial(byte grow,int level,int job=0)
    {
        var skills=job==0?SkillCatalog.InitialSkills.ToDictionary(s=>s[0],s=>(Level:s[1],Slot:s[2])):new System.Collections.Generic.Dictionary<int,(int Level,int Slot)>();
        Grant(skills,grow,level,job);return skills.Select(s=>new[]{s.Key,s.Value.Level,s.Value.Slot}).ToArray();
    }
    private sealed record Metadata(int[] Growth,int[] Max,int[] Cost,int[] Required,int[] Interval,int[] Prereq,bool Active,int[] Tp);
    private static readonly Lazy<System.Collections.Generic.Dictionary<int,System.Collections.Generic.Dictionary<int,Metadata>>> Data=new(()=>{
        var asm=typeof(SkillBranches).Assembly;using var input=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith("all-job-skills.json")))!;
        return JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<int,System.Collections.Generic.Dictionary<int,Metadata>>>(input)!;
    });
    public static SkillCatalog.Def Get(int id,byte grow) => Get(0,id,grow);
    public static SkillCatalog.Def Get(int job,int id,byte grow)
    {
        if(!Data.Value.TryGetValue(job,out var skills)||!skills.TryGetValue(id,out var data))return null;
        int branch=grow&15;if(branch>5)return null;
        int cap=data.Growth.Length>0?(data.Growth.Length>branch?data.Growth[branch]:0):data.Max.FirstOrDefault();
        int required=data.Required.FirstOrDefault(1);
        // Awake maxima are separate from the six base-career maxima in the PVF.
        int stage=grow>>4;int? awakeMax=AwakeningProfiles.Maximum(job,branch,stage,id);
        if(awakeMax.HasValue)cap=awakeMax.Value;
        // An awakening-only table has no unawakened ranks. Max is not a branch allowance.
        else if(stage==0 && data.Growth.Length==0 && AwakeningProfiles.Maximum(job,branch,1,id).HasValue)cap=0;
        if(stage<AwakeningProfiles.RequiredStage(job,branch,id))cap=0;
        if(!awakeMax.HasValue&&required>=50&&stage<(required>=95?3:required>=75?2:1)&&data.Growth.Any(v=>v==0))cap=0;
        return new(data.Tp.Length>0?data.Tp:data.Cost.Length>0?data.Cost:new[]{0},required,data.Interval.FirstOrDefault(),cap,data.Prereq,data.Tp.Length>0,data.Active);
    }
}
