#nullable enable
using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // The owner lookup can be inconclusive when the connection first opens.
    // Retry once on that exact connection before its first login command.
    private static void RecheckLoginOwner(GameSession s, ushort op, ref bool pending)
    {
        if (!pending || op is not (1 or 2 or 8 or 585)) return;
        pending = false;
        if (s.IsLoopback && s.LoginClient == null && !s.Authed && !s.LoginRejected &&
            s.Account == null && s.Selected == null && s.Stream is NetworkStream stream)
            s.LoginClient = SoloLogin.GameClient(stream.Socket);
    }

    // The password check precedes launching the client. C585 and a verified
    // bridge/child relationship are two ways to locate that same pending login.
    private bool BindSolo(GameSession s, string? report = null, string? requested = null)
    {
        if (s.LoginRejected || !s.IsLoopback || s.Authed || s.Account != null || s.Selected != null ||
            _pending == null || !_pending.Take(s.LoginClient, report, requested, out var account, out var mac))
            return false;
        s.Mac = mac;
        s.Account = account;
        s.Authed = true;
        _log.Write(mac.Length == 0 ? "DIAG session-account from=local-profile"
            : report == null ? "DIAG session-account from=verified-solo-launch"
                            : "DIAG session-account from=pending-login-by-mac");
        return true;
    }

    // A switch can start with C585, the roster request or a C2 report. All
    // three must consume the same one-use ticket for this game instance.
    private bool BindChannel(GameSession s, string remote, string? report = null)
    {
        if (!s.IsLoopback || s.LoginRejected || s.Authed || s.Account != null || s.Selected != null ||
            _handoff == null) return false;
        bool local = _handoff.TryTakeLocal(remote, s.LoginClient, out var account);
        if (!local && (string.IsNullOrEmpty(report) ||
            !_handoff.TryTake(report, remote, s.LoginClient, out account))) return false;
        s.Account = account;
        s.Mac = local ? string.Empty : report;
        s.Authed = true;
        s.ChannelReconnect = true;
        s.Roster = _store.ListCharacters(account);
        _log.Write(local ? "DIAG session-account from=local-profile-handoff"
                         : "DIAG session-account from=channel-handoff");
        return true;
    }

    private async Task LoginReportAsync(Stream stream, GameSession s, string remote, byte[] body)
    {
        // A late report cannot rebind an owner. Only a verified profile can
        // resolve a report without an adapter or with a placeholder.
        if (s.Account != null || s.LoginRejected) return;
        var mac = body.Length >= 20 ? AuthPending.NormalizeMac(Encoding.ASCII.GetString(body, 8, 12)) : "";
        _log.Write("DIAG op585 login-report");
        if ((body.Length != 8 && body.Length < 20) ||
            (!BindChannel(s, remote, mac) && !BindSolo(s, mac)))
        {
            s.LoginRejected = true;
            await LoginRetryAsync(stream, s);
            return;
        }
        await FinishLoginListAsync(stream, s);
    }

    private async Task LoginListAsync(Stream stream, GameSession s)
    {
        if ((s.Authed && s.Account != null) || BindChannel(s, s.RemoteAddress ?? "") || BindSolo(s))
        {
            s.LoginListDue = null;
            await SendRosterAsync(stream, s);
            return;
        }
        // Keep reading this connection. Waiting inside C8 would block a late C585.
        // The client may request the roster immediately after a failed report.
        // Reply to C8, but do not show the same retry prompt twice.
        if (s.LoginListDue == 0) await SendAsync(stream, s, 1, 8, Packets.Fail(1), "fail-userinfo-unauth");
        else if (s.LoginRejected) await LoginRetryAsync(stream, s);
        else s.LoginListDue ??= Environment.TickCount64 + 1500;
    }

    private async Task FinishLoginListAsync(Stream stream, GameSession s)
    {
        if (!s.LoginListDue.HasValue || !s.Authed || s.Account == null) return;
        s.LoginListDue = null;
        await SendRosterAsync(stream, s);
    }

    private Task CheckLoginWaitAsync(Stream stream, GameSession s) =>
        !s.Authed && s.LoginListDue is > 0 && Environment.TickCount64 >= s.LoginListDue.Value
            ? LoginRetryAsync(stream, s) : Task.CompletedTask;

    private async Task LoginRetryAsync(Stream stream, GameSession s)
    {
        // A zero deadline means we notified the player. We never replay create/select.
        s.LoginListDue = 0;
        await SendAsync(stream, s, 1, 8, Packets.Fail(1), "fail-userinfo-unauth");
        await ActivityFeedbackAsync(stream, s, "未能确认本次登录，请退出游戏后在启动器重新点击“开始游戏”。");
        _log.Write("DIAG login-retry 未能确认本次登录，请退出游戏后重新开始。");
    }
}
