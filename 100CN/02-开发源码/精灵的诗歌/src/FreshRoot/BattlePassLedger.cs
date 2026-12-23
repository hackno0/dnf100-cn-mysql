#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    private ActivityControl? _activitySwitches;
    internal ActivityControl ActivitySwitches =>
        LazyInitializer.EnsureInitialized(ref _activitySwitches,()=>new ActivityControl(StateDir));

    internal long PassRevision(string account)
    {
        lock (_gate) return _file.BattlePass.TryGetValue(account,out var state) ? state.Revision : -1;
    }

    internal bool PassLoginRecorded(string account,long day)
    {
        lock (_gate) return _file.BattlePass.TryGetValue(account,out var state) &&
            state.Day>=day && state.LastLoginDay>=day && state.WeeklyAnchor>=0;
    }

    // Both callers hold _gate. The pass and the ordinary win are in FileDb.
    // No later delivery, weekly special or town refresh can earn this pass twice.
    private CharRow? CommitRecommendedPass03(GameSession s,CharRow row,RecommendedWin03? win,
        Func<CharRow?> commit)
    {
        if(PostgresUp || win?.PassRank is not byte score || row.Id!=win.Character ||
            row.AccountId!=s.Account || s.DungeonEnteredAt.UtcTicks!=win.Entry ||
            s.DungeonId!=win.Dungeon || !s.SettlementStarted)return commit();
        var account=row.AccountId;
        _file.BattlePass.TryGetValue(account,out var old);
        var pass=old==null ? new BattlePassState {AccountId=account} : CopyPass(old);
        if(pass.AccountId!=account || pass.Revision==long.MaxValue || pass.Level is <1 or >100 ||
            pass.Experience<0 || pass.Claimed is not {Length:28} || pass.Daily==null ||
            pass.Weekly==null || pass.Seasonal==null ||
            !GameServer.ApplyPassClear(pass,s,score,proper:true))return commit();
        return CommitStagedPass(account,pass,old,commit);
    }

    private CharRow? CommitStagedPass(string account,BattlePassState pass,BattlePassState? old,
        Func<CharRow?> commit)
    {
        pass.Revision++;
        _file.BattlePass[account]=pass;
        CharRow? result=null;
        try
        {
            result=commit();
            return result;
        }
        finally
        {
            if(result==null)
            {
                if(old==null)_file.BattlePass.Remove(account);
                else _file.BattlePass[account]=old;
            }
        }
    }

    // 装扮、强化和团队钱包本身已在同一份单机存档内，复用原有的原子保存。
    // 缺材料、锁定物品、旧快照、保存失败都不能单独增加通行证任务次数。
    private CharRow? CommitWithPassFact(CharRow row,int type,int count,Func<CharRow?> commit,int param=-1,long raidEntry=0)
    {
        if (PostgresUp || type<0 || count<=0 || !ActivitySwitches.Enabled(2520)) return commit();
        lock (_gate)
        {
            if (!ActivitySwitches.Enabled(2520)) return commit();
            var account=row.AccountId;
            _file.BattlePass.TryGetValue(account,out var old);
            var pass=old==null ? new BattlePassState { AccountId=account } : CopyPass(old);
            if (pass.AccountId!=account || pass.Revision==long.MaxValue ||
                pass.Claimed is not {Length:28} || pass.Daily==null || pass.Weekly==null ||
                pass.Seasonal==null) return commit();
            if (raidEntry>0)
            {
                pass.ReservedRaid??=new();
                if (pass.ReservedRaid.TryGetValue(row.Id,out var prior) && prior!=null &&
                    prior.Entered==raidEntry && prior.Type==type && prior.Param==param) return commit();
            }
            bool changed=GameServer.ApplyCommittedPassFact(pass,type,count,param);
            if (raidEntry>0)
                // Even when today's row is absent or full, this run must not become
                // a new weekly credit if the remaining C46 arrives after Thursday 06:00.
                pass.ReservedRaid[row.Id]=new(raidEntry,type,param);
            else if (!changed) return commit();
            return CommitStagedPass(account,pass,old,commit);
        }
    }
}

public sealed partial class GameServer
{
    internal static bool ApplyCommittedPassFact(CharStore.BattlePassState pass,int type,int count,int param)
    {
        if (pass.Claimed is not {Length:28} || pass.Daily==null || pass.Weekly==null || pass.Seasonal==null)
            return false;
        bool refreshed=BattlePassRefresh(pass);
        return BattlePassApplyFact(pass,type,count,param) || refreshed;
    }

    // 原城镇刷新同时核对日期、人物、进度修订号。换图、回城、重开 GM 只读取进度，
    // 不重复登记登录，不自动领任务，不重复激活合同。
    private async Task RefreshPassViewAsync(Stream stream,GameSession s)
    {
        if (!BattlePassOpen())
        {
            s.BattlePassView=null;
            return;
        }
        if (_store.PostgresUp || !CurrentPlayer(s) || s.Selected is not {} row) return;
        long day=BattlePassDayNow();
        if (s.Phase!="Town" && (s.Phase is not ("Dungeon" or "DungeonSelect") ||
            _store.PassLoginRecorded(row.AccountId,day))) return;
        if (s.BattlePassView is {} shown && shown.Character==row.Id && shown.Day==day &&
            shown.Revision==_store.PassRevision(row.AccountId)) return;
        var pass=_store.GetBattlePass(row.AccountId);
        if (pass.Claimed is not {Length:28} || pass.AccountId!=row.AccountId) return;
        bool refreshed=BattlePassRefresh(pass);
        if (pass.Daily.Count!=6 || pass.Weekly.Count!=6 || pass.Seasonal.Count!=32) return;
        if (refreshed && !SaveBattlePass(s,pass)) return;
        if (s.Phase=="Town" && CurrentPlayer(s) && s.Selected?.Id==row.Id && BattlePassOpen())
            await SendBattlePassProjectionAsync(stream,s,pass);
    }
}
