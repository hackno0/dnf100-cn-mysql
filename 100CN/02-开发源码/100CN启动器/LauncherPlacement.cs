// PerMonitorV2 下工作区、Bounds 和鼠标位置均为屏幕像素，负坐标的副屏也按其原点计算。
internal sealed partial class LauncherWindow
{
    private readonly Point launchAt = Cursor.Position;
    private bool fitQueued;

    internal static Rectangle FitBounds(Rectangle area, Rectangle current, bool center)
    {
        int w = Math.Min(area.Width, Math.Max(Math.Min(area.Width,780),current.Width));
        int h = Math.Min(area.Height,Math.Max(Math.Min(area.Height,500),current.Height));
        return new Rectangle(
            center ? area.Left+(area.Width-w)/2 : Math.Clamp(current.Left,area.Left,area.Right-w),
            center ? area.Top+(area.Height-h)/2 : Math.Clamp(current.Top,area.Top,area.Bottom-h),w,h);
    }

    private void FitWindow(Screen screen,bool center,bool initial=false)
    {
        var area=screen.WorkingArea;
        if(area.Width<1||area.Height<1||WindowState!=FormWindowState.Normal)return;
        MinimumSize=new Size(Math.Min(780,area.Width),Math.Min(500,area.Height));
        var target=initial ? new Rectangle(0,0,Math.Min(1518,area.Width-32),Math.Min(915,area.Height-32)) : Bounds;
        Bounds=FitBounds(area,target,center);
    }

    protected override void OnLoad(EventArgs e)
    {
        // 无边框窗体在初始化时可能先创建 300 × 300 的句柄。等实际样式和 DPI 生效再定位。
        base.OnLoad(e);
        FitWindow(Screen.FromPoint(launchAt),true,true);
    }

    private void CenterLauncher(Screen screen)
    {
        if(WindowState!=FormWindowState.Normal)WindowState=FormWindowState.Normal;
        FitWindow(screen,true);
        FitPage();
    }

    private void QueueFit()
    {
        if(fitQueued||!IsHandleCreated||IsDisposed||Disposing)return;
        fitQueued=true;
        BeginInvoke(()=>{
            fitQueued=false;
            if(IsDisposed||Disposing)return;
            FitWindow(Screen.FromControl(this),false);
            FitPage();
        });
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        // 显示器、分辨率和任务栏工作区变化。平常拖动、切页不打断用户的位置。
        if(m.Msg==0x007E || (m.Msg==0x001A && m.WParam==47))QueueFit();
    }
}
