using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed class AuthPending
{
	private readonly object _gate = new object();

    private sealed record Entry(string Account, string Mac, DateTimeOffset Expires, SoloLogin.Bridge? Bridge);
    private readonly List<Entry> entries = new();
    private readonly TimeProvider clock;

    public AuthPending() : this(TimeProvider.System) { }
    internal AuthPending(TimeProvider time) => clock = time;

	public static string NormalizeMac(string? mac)
	{
		if (string.IsNullOrEmpty(mac))
		{
			return "";
		}
		string text = mac.Trim().ToLowerInvariant().Replace(":", "")
			.Replace("-", "")
			.Replace(".", "");
		if (text.Length != 12 || !text.All((char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
		{
			return "";
		}
		return text;
	}

    private void Remove(Entry item)
    {
        entries.Remove(item);
        item.Bridge?.Dispose();
    }

    private void Prune()
    {
        var now = clock.GetUtcNow();
        foreach (var item in entries.Where(x => x.Expires <= now).ToArray()) Remove(item);
    }

    public void Set(string account, string mac) => Set(account, mac, null);

    // Only reached after the original password and device checks. The normal
    // client report and the verified launch use the same one-use login.
    internal void Set(string account, string mac, SoloLogin.Bridge? bridge)
    {
        mac = NormalizeMac(mac);
        if (mac.Length == 0 || string.IsNullOrEmpty(account)) { bridge?.Dispose(); return; }
        Enqueue(account, mac, bridge);
    }

    // An empty key is reserved for a verified local profile. It is never
    // addressable through the legacy device lookup, even with an empty report.
    internal void SetLocalProfile(string account, SoloLogin.Bridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        if (string.IsNullOrEmpty(account)) { bridge.Dispose(); return; }
        Enqueue(account, string.Empty, bridge);
    }

    private void Enqueue(string account, string mac, SoloLogin.Bridge? bridge)
    {
        lock (_gate)
        {
            Prune();
            foreach (var old in entries.Where(x => x.Account == account && x.Mac == mac).ToArray()) Remove(old);
            entries.Add(new Entry(account, mac, clock.GetUtcNow().AddMinutes(5), bridge));
        }
    }

    public bool TryTake(string mac, out string account) =>
        Take(null, mac ?? "", null, out account, out _);

    internal bool Take(SoloLogin.Client? client, string? report, string? requested,
        out string account, out string mac)
    {
        account = mac = "";
        string key = NormalizeMac(report);
        lock (_gate)
        {
            Prune();
            // Resolve the authenticated bridge and its own game first. The game
            // and bridge can see different adapters on the same Windows host.
            var matches = client == null ? new List<Entry>() :
                entries.FindAll(x => x.Bridge?.Owns(client.Value) == true);
            if (matches.Count == 0)
            {
                // Legacy device reports need exactly one verified, unbound login.
                // A different launch on the same device is never a substitute.
                if (key.Length == 0) return false;
                matches = entries.FindAll(x => x.Mac == key);
                if (matches.Count != 1 || matches[0].Bridge != null) return false;
            }
            if (matches.Count != 1) return false;
            var found = matches[0];
            if (found.Mac.Length != 0 && report != null && key != found.Mac) return false;
            if (requested != null && requested != found.Account) return false;
            account = found.Account;
            mac = found.Mac;
            Remove(found);
            return true;
        }
    }
}
