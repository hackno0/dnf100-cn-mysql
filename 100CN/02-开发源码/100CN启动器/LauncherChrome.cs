using System.Drawing.Drawing2D;

internal sealed partial class LauncherWindow
{
    private readonly EventWaitHandle wake=new(false,EventResetMode.AutoReset,@"Local\CN100DesktopLauncherWake");
    private readonly Panel surface=new(){Dock=DockStyle.Fill};
    private readonly TableLayoutPanel startup=new(){Dock=DockStyle.Fill,RowCount=3,ColumnCount=1};
    private readonly Label startupLabel=new(){AutoSize=true,Anchor=AnchorStyles.None,TextAlign=ContentAlignment.MiddleCenter,
        ForeColor=Color.FromArgb(237,214,170),Text="正在加载典藏端…"};
    private readonly Button reload=DarkButton("重新加载");
    private int loadSequence;

    private static Button DarkButton(string label)
    {
        var button=new Button {Text=label,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
            BackColor=Color.FromArgb(35,45,63),ForeColor=Color.AntiqueWhite,FlatStyle=FlatStyle.Flat,
            Padding=new Padding(14,5,14,5),Anchor=AnchorStyles.Top};
        button.FlatAppearance.BorderColor=Color.FromArgb(141,126,98);
        return button;
    }

    private void CreateShell()
    {
        FormBorderStyle=FormBorderStyle.None;
        Opacity=0;
        var bar=new Panel {Dock=DockStyle.Top,Height=34,BackColor=Color.FromArgb(14,19,32)};
        var caption=new Label {Dock=DockStyle.Fill,Padding=new Padding(16,0,0,0),
            Font=new Font("Microsoft YaHei UI",9),TextAlign=ContentAlignment.MiddleLeft,
            ForeColor=Color.FromArgb(232,213,178),Text=$"100CN  典藏端  {DisplayVersion}    /    独立单机"};
        bar.Controls.Add(caption);
        void ToggleSize()
        {
            if(WindowState==FormWindowState.Maximized) WindowState=FormWindowState.Normal;
            else {MaximizedBounds=Screen.FromControl(this).WorkingArea;WindowState=FormWindowState.Maximized;}
        }
        Point? drag=null;
        caption.MouseDoubleClick+=(_,e)=>{if(e.Button==MouseButtons.Left){drag=null;ToggleSize();}};
        caption.MouseDown+=(_,e)=>{if(e.Button==MouseButtons.Left)drag=e.Location;};
        caption.MouseUp+=(_,_)=>drag=null;
        caption.MouseMove+=(_,e)=>{
            if(drag is not Point anchor || e.Button!=MouseButtons.Left)return;
            if(WindowState==FormWindowState.Maximized)
            {
                if(Math.Abs(e.Y-anchor.Y)<5)return;
                var ratio=anchor.X/(double)Width;
                WindowState=FormWindowState.Normal;
                drag=anchor=new Point((int)(Width*ratio),anchor.Y);
            }
            Location=new Point(MousePosition.X-anchor.X,MousePosition.Y-anchor.Y);
        };
        var titles=new[]{"最小化","最大化或还原","关闭启动器"};
        // 右停靠从最后加入的控件开始布局，关闭按钮始终位于最右。
        for(int i=0;i<titles.Length;i++)
        {
            int action=i;
            var b=new Button {Dock=DockStyle.Right,Width=46,FlatStyle=FlatStyle.Flat,
                AccessibleName=titles[i],BackColor=bar.BackColor,Cursor=Cursors.Hand,TabStop=true};
            b.FlatAppearance.BorderSize=0;
            b.FlatAppearance.MouseOverBackColor=i==2?Color.FromArgb(162,56,53):Color.FromArgb(42,51,72);
            b.Paint+=(_,e)=>{
                var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
                float x=b.ClientSize.Width/2f,y=b.ClientSize.Height/2f;
                using var pen=new Pen(Color.FromArgb(243,232,216),1.2f);
                if(action==0)g.DrawLine(pen,x-5,y+3,x+5,y+3);
                else if(action==1)
                {
                    if(WindowState==FormWindowState.Maximized){
                        g.DrawRectangle(pen,x-6,y-3,9,9);
                        g.DrawLines(pen,new PointF[]{new(x-3,y-4),new(x-3,y-6),new(x+6,y-6),new(x+6,y+3),new(x+4,y+3)});
                    }else g.DrawRectangle(pen,x-5,y-5,10,10);
                }
                else {g.DrawLine(pen,x-5,y-5,x+5,y+5);g.DrawLine(pen,x-5,y+5,x+5,y-5);}
            };
            b.Click+=(_,_)=>{if(action==0)WindowState=FormWindowState.Minimized;else if(action==1)ToggleSize();else Close();};
            bar.Controls.Add(b);
        }
        Resize+=(_,_)=>bar.Invalidate(true);
        startup.RowStyles.Add(new RowStyle(SizeType.Percent,50));
        startup.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        startup.RowStyles.Add(new RowStyle(SizeType.Percent,50));
        startupLabel.MaximumSize=new Size(580,0);
        startupLabel.Margin=new Padding(12,8,12,24);
        startup.Controls.Add(startupLabel,0,1);
        startup.Controls.Add(reload,0,2);
        reload.Visible=false;
        reload.Click+=async (_,_)=>{
            reload.Visible=false;startupLabel.Text="正在加载典藏端…";
            var previous=browser;
            browser=null;
            previous?.Dispose();
            await LoadView();
        };
        surface.Controls.Add(startup);
        // 保留无边框窗口的自由缩放。窄边和右下角都可拖动。
        var right=new Panel {Dock=DockStyle.Right,Width=4,Cursor=Cursors.SizeWE,BackColor=bar.BackColor};
        var bottom=new Panel {Dock=DockStyle.Bottom,Height=5,Cursor=Cursors.SizeNS,BackColor=bar.BackColor};
        var grip=new Panel {Dock=DockStyle.Right,Width=20,Cursor=Cursors.SizeNWSE,BackColor=Color.FromArgb(126,111,85)};
        bottom.Controls.Add(grip);
        foreach(var handle in new[]{right,bottom,grip})
        {
            Point origin=default;
            Size initial=default;
            handle.MouseDown+=(_,e)=>{
                if(e.Button!=MouseButtons.Left)return;
                origin=MousePosition;initial=Size;handle.Capture=true;
            };
            handle.MouseMove+=(_,e)=>{
                if(!handle.Capture||e.Button!=MouseButtons.Left||WindowState!=FormWindowState.Normal)return;
                Size=new Size(handle==bottom?initial.Width:Math.Max(MinimumSize.Width,initial.Width+MousePosition.X-origin.X),
                    handle==right?initial.Height:Math.Max(MinimumSize.Height,initial.Height+MousePosition.Y-origin.Y));
            };
            handle.MouseUp+=(_,_)=>handle.Capture=false;
        }
        Resize+=(_,_)=>{if(WindowState!=FormWindowState.Minimized)right.Visible=bottom.Visible=WindowState==FormWindowState.Normal;};
        Controls.Add(surface);
        Controls.Add(right);
        Controls.Add(bottom);
        Controls.Add(bar);
    }

    private void WakeIfRequested()
    {
        if(!wake.WaitOne(0))return;
        if(WindowState!=FormWindowState.Maximized)CenterLauncher(Screen.FromPoint(Cursor.Position));
        Show();BringToFront();Activate();
    }

    private async Task GuardLoadAsync(int sequence)
    {
        await Task.Delay(1400);
        if(IsDisposed||sequence!=loadSequence||pageReady)return;
        Opacity=1;
        await Task.Delay(13500);
        if(!IsDisposed&&sequence==loadSequence&&!pageReady)FailPage("等待本地界面超过 15 秒。");
    }

    private void RevealPage()
    {
        if(IsDisposed||browser==null)return;
        pageReady=true;
        startup.Visible=false;
        browser.Visible=true;
        browser.BringToFront();
        Opacity=1;
    }

    private void FailPage(string detail)
    {
        if(IsDisposed)return;
        loadSequence++;
        CancelPendingUi();
        game.Log("本地界面加载失败。"+detail);
        if(browser!=null)browser.Visible=false;
        startupLabel.Text="典藏端界面加载失败\n\n请确认界面文件和 WebView2 运行库完整，再重新加载。\n"+detail;
        reload.Visible=true;startup.Visible=true;startup.BringToFront();Opacity=1;
    }

    internal static void ReportStartupError(string message)
    {
        using var box=new Form { FormBorderStyle=FormBorderStyle.None,StartPosition=FormStartPosition.CenterScreen,
            ClientSize=new Size(540,230),BackColor=Color.FromArgb(17,26,40),ForeColor=Color.AntiqueWhite,
            Font=new Font("Microsoft YaHei UI",10),Text="100CN 典藏端" };
        var label=new Label{Dock=DockStyle.Fill,Padding=new Padding(24),Text="100CN 典藏端无法打开\n\n"+message};
        var close=DarkButton("关闭");close.DialogResult=DialogResult.OK;
        var foot=new FlowLayoutPanel {Dock=DockStyle.Bottom,FlowDirection=FlowDirection.RightToLeft,Height=65,Padding=new Padding(16,0,16,0)};
        foot.Controls.Add(close);box.Controls.Add(label);box.Controls.Add(foot);box.CancelButton=close;
        close.Click+=(_,_)=>box.Close();
        Application.Run(box);
    }
}
