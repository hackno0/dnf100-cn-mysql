internal sealed partial class LauncherWindow
{
    private bool modPending, modListRequested;
    private int? queuedMods;
    private string? modStatusError;

    private void RefreshModPending()
    {
        // 有未完成的切换时必须阻止开服和登录，但仍要让玩家能够先正常关服。
        try
        {
            modPending=game.Mods.HasPending;
            if(!modPending&&queuedMods==null)
            {
                try {queuedMods=game.Mods.PlanForLaunch().Count;}
                catch(Exception ex)
                {
                    // 清单本身的错误由管理页或启动前核对报告，不把它误认成中断记录。
                    queuedMods=0;
                    game.Log("读取 MOD 选择失败。"+ex.Message);
                }
            }
            modStatusError=null;
        }
        catch(Exception ex)
        {
            modPending=true;
            if(modStatusError!=ex.Message) game.Log("读取 MOD 恢复状态失败。"+ex.Message);
            modStatusError=ex.Message;
        }
    }

    // 页面可能在开服、备份、弹窗或导入过程中刚好切到 MOD 管理。合并这些刷新请求，
    // 等当前操作结束后再读取，避免看到切换到一半的清单。
    private Task FlushModList() =>
        modListRequested && !busy && !exitRequested && initialized && !IsDisposed
            ? ExecuteMods("list") : Task.CompletedTask;

    private async Task ExecuteMods(string request)
    {
        if(IsDisposed||request.Length>100)return;
        if(request=="list")modListRequested=true;
        if(busy||exitRequested||!initialized)return;

        int colon=request.IndexOf(':');
        string action=colon<0?request:request[..colon];
        string? id=colon<0?null:request[(colon+1)..];
        bool feature=action is "galleryOn" or "galleryOff" or "stormOn" or "stormOff";
        if(feature || action is "enable" or "disable" or "remove" or "undoRemove")
        {
            if(string.IsNullOrEmpty(id)||id.Length>80 ||
                id.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='-'&&c!='_'))return;
        }
        else if(action=="apply")
        {
            if(!Guid.TryParseExact(id,"N",out _))return;
        }
        else if(id!=null||action is not ("list" or "add" or "open" or "disableAll" or "recover"))return;

        busy=true;
        bool refresh=action!="open", resumeCatalog=false;
        try
        {
            if(action=="open"){ShowFolder(game.Mods.Folder);return;}
            working=action switch
            {
                "list"=>"正在读取 MOD 清单",
                "add"=>"正在选择作品",
                _ when feature=>"正在保存典藏 MOD 选项",
                "apply"=>"正在核对待应用的改动",
                "enable" or "disable" or "disableAll" or "remove" or "undoRemove"=>"正在保存 MOD 选择",
                _=>"正在恢复 MOD 资源"
            };
            PushState();
            if(action=="list")return;
            if(!RefreshState())throw new InvalidOperationException("无法确认本机运行状态。"+lastError);
            if(feature&&!state.CanPvf)throw new InvalidOperationException("请等待游戏与本机服务退出后再保存选项。");
            if(modPending && action!="recover")
                throw new InvalidOperationException("上次 MOD 切换未完成，请先在 MOD 管理恢复。");

            if(action=="recover"&&!modPending)return;
            if(state.CanStop && action=="recover")
            {
                string next=working;
                ProgressText("正在保存存档，准备恢复 MOD");
                await game.StopAsync(state.Pid);
                if(!RefreshState()||!state.CanPvf)
                    throw new IOException("存档还未写入完成，本次没有更改作品。");
                ProgressText(next);
            }
            await game.Mods.PauseCatalogAsync();
            resumeCatalog=true;
            string result;
            if(action=="apply")
            {
                // 只在游戏、服务均退出后允许立即应用。保留已选组合，不操作游戏、存档和服务。
                if(!state.CanPvf)throw new InvalidOperationException("请等待游戏和本机服务退出，或在下次开始游戏时应用。");
                var plan=await Task.Run(game.Mods.PlanForLaunch);
                if(plan.Revision!=id||plan.Count==0)
                    throw new IOException("选择已经变化，请刷新列表再确认。");
                if(exitRequested||!RefreshState()||!state.CanPvf||modPending)
                    throw new IOException("运行状态已经变化，未开始合并。");
                ProgressText($"正在应用 {plan.Count} 项 MOD 改动");
                var applied=await Task.Run(()=>game.Mods.ApplyForLaunch(plan));
                result=$"已应用 {plan.Count} 项改动，游戏未启动。"+applied.Note;
            }
            else if(action is "add")
            {
                var paths=await ChooseModSourceAsync();
                if(paths.Length==0)return;
                working="正在添加作品";
                PushState();
                result=await Task.Run(()=>game.Mods.Import(paths));
            }
            else if(action=="recover")
            {
                if(!state.CanPvf)
                    throw new InvalidOperationException("请先退出游戏，等待存档写入完成后再恢复 MOD。");
                result=await Task.Run(game.Mods.Recover);
            }
            else
            {
                result=await Task.Run(()=>game.Mods.Change(action,id));
            }
            Notify(result);
        }
        catch(Exception ex)
        {
            refresh=true;
            Notify("MOD 操作未完成。"+ex.Message,true);
        }
        finally
        {
            if(resumeCatalog&&!IsDisposed&&!exitRequested)_=game.Mods.WarmCatalogAsync();
            if(!IsDisposed && (refresh||modListRequested))
            {
                queuedMods=null;
                modListRequested=false;
                try
                {
                    string list=await Task.Run(game.Mods.ListJson);
                    Send(list);
                    modListRequested=false;
                }
                catch(Exception ex)
                {
                    Send("{\"type\":\"mods\",\"unavailable\":true}");
                    Notify("无法读取 MOD 清单。"+ex.Message,true);
                }
            }
            busy=false;working="";
            if(!IsDisposed){RefreshState();PushState(true);}
        }
    }

    // 自动应用与手动立即应用复用同一事务。只有开始游戏允许进入开服流程。
    private async Task<(int ServicePid,string Revision)> PrepareModsForPlayAsync(int displayedPid)
    {
        ProgressText("正在核对内置修复与拓展");
        var plan=await Task.Run(game.Mods.PlanForLaunch);
        if(exitRequested)return (0,"");
        if(!RefreshState()||!state.CanPrepare||state.Pid!=displayedPid||modPending)
            throw new IOException("游戏或服务状态已变化，已取消本次启动。");
        if(plan.NeedsPvf)
        {
            if(state.CanStop)
            {
                ProgressText("正在保存存档，准备更新游戏资料");
                await game.StopAsync(state.Pid);
                displayedPid=0;
            }
            if(exitRequested)return (0,"");
            if(!RefreshState()||!state.CanPvf)
                throw new IOException("本机服务仍在使用资料，已取消合并和启动。");
        }
        ProgressText(plan.NeedsPvf?"正在合并内置修复与拓展":
            plan.Count>0?"正在应用拓展资源":"正在核对游戏资源");
        try
        {
            var applied=await Task.Run(()=>game.Mods.ApplyForLaunch(plan));
            if(plan.Count>0)Notify($"已应用 {plan.Count} 项 MOD 改动。"+applied.Note);
            else if(plan.NeedsPvf)Notify("已应用内置修复，保留原有拓展选择。");
            return (displayedPid,applied.Revision);
        }
        catch(Exception ex)
        {
            throw new IOException("游戏资料准备未完成，游戏没有启动。\n"+ex.Message,ex);
        }
        finally
        {
            if(plan.Count>0||plan.NeedsPvf){modListRequested=true;queuedMods=null;}
            if((plan.Count>0||plan.NeedsPvf)&&!exitRequested&&!IsDisposed)_=game.Mods.WarmCatalogAsync();
        }
    }
}
