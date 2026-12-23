using System;
using System.Collections.Generic;

namespace FreshRoot;

// Local profiles carry no adapter key. A switch belongs to the same game
// process instance and IP for 30s. Legacy logins still require their MAC.
public sealed class ChannelHandoff
{
    private sealed record Ticket(string Account, string Mac, string Ip, DateTimeOffset Expires, SoloLogin.Client? Owner);
    private readonly List<Ticket> tickets = new();
    private readonly FileLog? log;

    public ChannelHandoff(FileLog? log = null) => this.log = log;

    public void Grant(string account, string mac, string remoteIp) => Grant(account, mac, remoteIp, null);

    internal void Grant(string account, string mac, string remoteIp, SoloLogin.Client? owner)
    {
        bool local = mac == string.Empty && owner.HasValue;
        mac = local ? string.Empty : AuthPending.NormalizeMac(mac);
        string ip = IpOf(remoteIp);
        if ((!local && mac.Length == 0) || string.IsNullOrEmpty(account) || ip.Length == 0) return;
        lock (tickets)
        {
            var now = DateTimeOffset.UtcNow;
            tickets.RemoveAll(t => t.Expires <= now ||
                (t.Account == account && t.Mac == mac && (!local || t.Owner == owner)));
            tickets.Add(new Ticket(account, mac, ip, now.AddSeconds(30), owner));
        }
    }

    public bool TryTake(string mac, string remoteIp, out string account) => TryTake(mac, remoteIp, null, out account);

    internal bool TryTake(string mac, string remoteIp, SoloLogin.Client? owner, out string account)
    {
        account = "";
        mac = AuthPending.NormalizeMac(mac);
        return mac.Length != 0 && Consume(mac, remoteIp, owner, out account);
    }

    internal bool TryTakeLocal(string remoteIp, SoloLogin.Client? owner, out string account)
    {
        account = "";
        return owner.HasValue && Consume(string.Empty, remoteIp, owner, out account);
    }

    private bool Consume(string mac, string remoteIp, SoloLogin.Client? owner, out string account)
    {
        account = "";
        string ip = IpOf(remoteIp);
        if (ip.Length == 0) return false;
        lock (tickets)
        {
            var now = DateTimeOffset.UtcNow;
            tickets.RemoveAll(t => t.Expires <= now);
            var matches = tickets.FindAll(t => t.Mac == mac && t.Ip == ip && t.Owner == owner);
            if (matches.Count != 1)
            {
                if (matches.Count > 1) log?.Write("channel-handoff ambiguous, login again");
                return false;
            }
            account = matches[0].Account;
            tickets.Remove(matches[0]);
            return true;
        }
    }

	private static string IpOf(string? remote)
	{
		if (string.IsNullOrEmpty(remote))
		{
			return "";
		}
		int idx = remote.LastIndexOf(':');
		if (idx > 0)
		{
			return remote.Substring(0, idx);
		}
		return remote;
	}
}
