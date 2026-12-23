using System.Text.Json;

internal sealed partial class LauncherWindow
{
    // 服务端决定开放状态。启动器只展示内置资料与 GM 实际开关，不再生成或滚动日历。
    private sealed record ActivityCalendar(bool AllDay,int[] BuiltIn);
    private static readonly Lazy<ActivityCalendar> ActivitySettings=new(() =>
    {
        using var input=typeof(LauncherWindow).Assembly.GetManifestResourceStream("CN100.ActivityPeriods.json")
            ?? throw new InvalidDataException("启动器缺少活动配置表。");
        var catalog=JsonSerializer.Deserialize<ActivityCalendar>(input);
        return catalog is {AllDay:true,BuiltIn:{Length:>0}} ? catalog :
            throw new InvalidDataException("内置活动配置版本与当前服务不一致。");
    });
}
