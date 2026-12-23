using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public static class Program
{
	public static async Task<int> Main(string[] args)
	{
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		try
		{
			string root = Directory.GetCurrentDirectory();
			int num = Array.IndexOf(args, "--root");
			if (num >= 0)
			{
				if (num + 1 >= args.Length)
				{
					throw new ArgumentException("--root requires a directory");
				}
				root = Path.GetFullPath(args[num + 1]);
			}
			Directory.CreateDirectory(root);
			FileLog fileLog = new FileLog(root);
			string text = args.FirstOrDefault() ?? "status";
			AppConfig appConfig = AppConfig.Load(root, fileLog);
            appConfig.Market.Validate();
            appConfig.Network.Validate();
            appConfig.Remote.Validate();
            if (appConfig.Remote.Enabled) SoloLogin.ConfigureRemoteClientDirectory(appConfig.Remote.ClientDirectory);
			int ipArg = Array.IndexOf(args, "--game-ip");
			if (ipArg >= 0 && args.ElementAtOrDefault(ipArg + 1) != "127.0.0.1")
				throw new ArgumentException("本地单机版只支持 127.0.0.1");
			appConfig.PublicAddress = IPAddress.Loopback.ToString();
			switch (text)
			{
			case "run":
				return await RunAsync(root, appConfig, fileLog);
			case "start":
				return Start(root, fileLog);
			case "stop":
				return Stop(root, fileLog);
			case "status":
				return Status(root, appConfig, fileLog);
			case "preflight":
				return Preflight(root, appConfig, fileLog);
			case "initialize-db":
			{
                CharStore.InitializeMySql(appConfig);
				CharStore charStore3 = new CharStore(appConfig, fileLog, root);
				var (flag2, text4) = charStore3.InitializeDb();
				fileLog.Write("initialize-db " + (flag2 ? "PASS " : "FAIL ") + text4 + " backend=" + charStore3.Backend);
				return (!flag2) ? 1 : 0;
			}
			case "validate-db":
			{
				CharStore charStore2 = new CharStore(appConfig, fileLog, root);
				var (flag, text3) = charStore2.ValidateDb();
				fileLog.Write("validate-db " + (flag ? "PASS " : "FAIL ") + text3 + " backend=" + charStore2.Backend);
				return (!flag) ? 1 : 0;
			}
            case "backup-mysql":
            {
                string destination = RequiredArgument(args, "--output");
                using var saveLock = LockState(root);
                MySqlNativeStorage.CreateBackup(appConfig, destination, Path.Combine(root, "state", "solo-profile.dat"));
                Console.WriteLine("MySQL backup completed.");
                return 0;
            }
            case "inspect-backup":
                Console.WriteLine(JsonSerializer.Serialize(MySqlNativeStorage.InspectBackup(RequiredArgument(args, "--input"))));
                return 0;
            case "restore-mysql":
            {
                string source = RequiredArgument(args, "--input");
                using var saveLock = LockState(root);
                MySqlNativeStorage.RestoreBackup(appConfig, source);
                Console.WriteLine("MySQL backup restored into the fresh empty database.");
                return 0;
            }
			case "create-account":
			{
				string[] array = args.Where((string a) => a != "--root" && a != root).ToArray();
				if (array.Length < 3)
				{
					Console.WriteLine("usage: create-account <account> <password> [--root <dir>]");
					return 1;
				}
				using var saveLock = LockState(root);
				CharStore charStore = new CharStore(appConfig, fileLog, root);
				charStore.CreateAccount(array[1], array[2]);
				fileLog.Write("create-account " + array[1] + " backend=" + charStore.Backend);
				return 0;
			}
			default:
				Console.WriteLine("Commands: run | start | stop | status | preflight | initialize-db | validate-db | backup-mysql --output <zip> | inspect-backup --input <zip> | restore-mysql --input <zip> | create-account <account> <password>");
				Console.WriteLine("Options: --root <dir>  (100CN local only)");
				return 1;
			}
		}
		catch (Exception value)
		{
			Console.Error.WriteLine(value);
			return 1;
		}
	}

    private static string RequiredArgument(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        if (index < 0 || index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
            throw new ArgumentException(name + " requires a file path");
        return Path.GetFullPath(args[index + 1]);
    }

	private static string PidPath(string root)
	{
		return Path.Combine(root, "state", "server.pid");
	}

	private static string ReadyPath(string root)
	{
		return Path.Combine(root, "state", "ready");
	}

	private static string StopPath(string root) => Path.Combine(root, "state", "stop.request");

	private static FileStream LockState(string root)
	{
		Directory.CreateDirectory(Path.Combine(root, "state"));
		return File.Open(Path.Combine(root, "state", "server.lock"), FileMode.OpenOrCreate,
			FileAccess.ReadWrite, FileShare.None);
	}

	private static int[] GamePorts(AppConfig cfg, ChannelTable table) =>
		table.Endpoints.Select(e => e.Port).Append(cfg.GamePort).Distinct().Order().ToArray();

	private static TcpListener Listen(int port, List<TcpListener> listeners, IPAddress address)
	{
		var listener = new TcpListener(address, port);
		try { listener.Start(); }
		catch (SocketException e)
		{
			listener.Stop();
			throw new IOException($"本机端口 {port} 无法启动。{e.Message}", e);
		}
		listeners.Add(listener);
		return listener;
	}

	// 频道地址由目录下发。保留固定登录、主服、中继地址及其他频道的原编号，
	// 附加端口冲突时直接持有替代监听，避免先探测再绑定产生时间差。
	private static (ChannelTable Table, TcpListener[] Games) BindGamePorts(
		AppConfig cfg, ChannelTable table, FileLog log, List<TcpListener> listeners)
	{
		var ports = GamePorts(cfg, table);
		var reserved = new HashSet<int> { cfg.ChannelPort, cfg.RelayPort, cfg.GmPort, AuthHttpHost.Port };
		var unavailable = new HashSet<int>(ports);
		unavailable.UnionWith(reserved);
		var moved = new Dictionary<int, int>();
		int next = ChannelTable.ExtraPortStart;
		bool TryListen(int port, out TcpListener listener)
		{
			try { listener = Listen(port, listeners,cfg.NativeListenAddress); return true; }
			catch (IOException e) when (e.InnerException is SocketException
				{ SocketErrorCode: SocketError.AddressAlreadyInUse or SocketError.AccessDenied })
			{
				listener = null;
				return false;
			}
		}
		TcpListener Bind(int port)
		{
			if (port == cfg.GamePort || port < ChannelTable.ExtraPortStart)
				return Listen(port, listeners,cfg.NativeListenAddress);
			if (!reserved.Contains(port) && TryListen(port, out var original)) return original;
			while (next < ChannelTable.ExtraPortLimit)
			{
				int candidate = next++;
				if (unavailable.Contains(candidate) || !TryListen(candidate, out var target)) continue;
				moved.Add(port, candidate);
				var def = table.Endpoints.First(e => e.Port == port).Def;
				log.Write($"频道 {def.Group}/{def.Id} {def.Name} 的本机端口 {port} 被占用或保留，本次改用 {candidate}。");
				return target;
			}
			throw new IOException($"附加频道端口 {port} 不可用，未能分配其他本机端口。");
		}
		var games = ports.Select(Bind).ToArray();
		return (moved.Count == 0 ? table : new ChannelTable(table, moved), games);
	}

	private static async Task<int> RunAsync(string root, AppConfig cfg, FileLog log)
	{
		using var stateLock = LockState(root);
		ModCatalog.LoadForSession(fileLog: log);
		using var cts = new CancellationTokenSource();
		var listeners = new List<TcpListener>();
		var workers = new List<Task>();
		GmPipeHost gm = null;
        RemoteGateway remoteGateway = null;
        RemoteGmWebHost remoteGm = null;
		string pid = Environment.ProcessId.ToString();
		void OnCancel(object sender, ConsoleCancelEventArgs e)
		{
			e.Cancel = true;
			cts.Cancel();
		}

		File.Delete(ReadyPath(root));
		File.Delete(StopPath(root));
		File.WriteAllText(PidPath(root), pid);
		Console.CancelKeyPress += OnCancel;
		try
		{
			var store = new CharStore(cfg, log, root);
			string script = Path.Combine(root, cfg.ChannelScriptPath);
			if (!File.Exists(script)) throw new FileNotFoundException("缺少频道表", script);
			var table = ChannelTable.Load(script, log, store.ActivitySwitches.Enabled(NeoDimensionCN.Event));
			if (table.Endpoints.Count == 0) throw new InvalidDataException("频道表无可用频道");
			var channel = Listen(cfg.ChannelPort, listeners,cfg.NativeListenAddress);
			var bound = BindGamePorts(cfg, table, log, listeners);
			table = bound.Table;
			var games = bound.Games;
			var relay = Listen(cfg.RelayPort, listeners,cfg.NativeListenAddress);
			log.Write($"freshroot starting backend={store.Backend} channels={table.Channels.Count} public={cfg.PublicAddress} ports={string.Join(",", listeners.Select(l => ((IPEndPoint)l.LocalEndpoint).Port))}");
			var pending = new AuthPending();
            var remotePeers = cfg.Remote.Enabled ? new RemotePeerRegistry() : null;
			var game = new GameServer(cfg, store, log, pending, table, new ChannelHandoff(log)) { RemotePeers = remotePeers };
			var auth = new AuthHttpHost(store, log, pending,cfg.NativeListenAddress);
			workers.Add(auth.RunAsync(cts.Token));
			gm = new GmPipeHost(root, new GmApplication(store, game, log, root), log)
			{
				ProfileLogin = (pipe, payload) => SoloLogin.AuthorizeProfile(pipe, payload, store, pending),
                LauncherLogin = (pipe, payload) => SoloLogin.AuthorizeLauncher(pipe, payload, store, pending)
			};
			gm.Start();
			workers.Add(new ChannelServer(cfg, table, log, game.ChannelOnline).RunAsync(channel, cts.Token));
			workers.Add(game.RunRelayAsync(relay, cts.Token));
			workers.AddRange(games.Select(listener => game.RunAsync(listener, cts.Token)));
            if (cfg.Remote.Enabled) {
                remoteGateway = new RemoteGateway(cfg.Remote, store, log, remotePeers,
                    GamePorts(cfg, table).Append(cfg.ChannelPort).Append(cfg.RelayPort), GamePorts(cfg, table));
                workers.Add(remoteGateway.RunAsync(cts.Token));
                if (cfg.Remote.GmEnabled) {
                    remoteGm = new RemoteGmWebHost(cfg.Remote, new GmApplication(store, game, log, root), store, log);
                    workers.Add(remoteGm.RunAsync(cts.Token));
                }
            }
			// A completed placeholder would immediately stop the server via Task.WhenAny.
			if (cfg.Market.Enabled)
				workers.Add(game.StartAuctionBot(cts.Token));
			else
				log.Write("auction-services closed items=0 consignment=0 bot=0");
			var serviceEnded = Task.WhenAny(workers);
			log.Write("freshroot ready");
			File.WriteAllText(ReadyPath(root), pid);
			while (!cts.IsCancellationRequested)
			{
				if (serviceEnded.IsCompleted)
				{
					await await serviceEnded;
					throw new IOException("本地服务意外退出");
				}
				if (File.Exists(StopPath(root)) && File.ReadAllText(StopPath(root)).Trim() == pid) break;
				await Task.Delay(250, cts.Token);
			}
		}
		catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
		catch (Exception ex)
		{
			log.Write($"本机服务异常退出 {ex.GetType().Name} {ex.Message}");
			throw;
		}
		finally
		{
			Console.CancelKeyPress -= OnCancel;
			File.Delete(ReadyPath(root));
			cts.Cancel();
			try
			{
				if (gm != null) await gm.StopAsync();
				try { await Task.WhenAll(workers); }
				catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
			}
			finally
			{
				foreach (var listener in listeners) listener.Stop();
                    remoteGateway?.Dispose();
                    remoteGm?.Dispose();
				File.Delete(StopPath(root));
				File.Delete(PidPath(root));
				log.Write("freshroot stopped");
			}
		}
		return 0;
	}

	private static int Start(string root, FileLog log)
	{
		var info = new ProcessStartInfo(Environment.ProcessPath)
		{
			WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true
		};
		if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
			info.ArgumentList.Add(typeof(Program).Assembly.Location);
		info.ArgumentList.Add("run");
		info.ArgumentList.Add("--root");
		info.ArgumentList.Add(root);
		using var child = Process.Start(info);
		log.Write($"start spawned pid={child.Id}");
		for (int i = 0; i < 200 && !child.HasExited; i++)
		{
			if (File.Exists(ReadyPath(root)) && File.ReadAllText(ReadyPath(root)).Trim() == child.Id.ToString()) return 0;
			Thread.Sleep(100);
		}
		return 1;
	}

	private static int Stop(string root, FileLog log)
	{
		string path = PidPath(root);
		if (!File.Exists(path) || !int.TryParse(File.ReadAllText(path), out int pid)) return 1;
		// Only the server holding this save directory lock can consume this request.
		string tmp = StopPath(root) + "." + Environment.ProcessId;
		File.WriteAllText(tmp, pid.ToString());
		File.Move(tmp, StopPath(root), true);
		for (int i = 0; i < 200; i++)
		{
			if (!File.Exists(path) || File.ReadAllText(path).Trim() != pid.ToString()) return 0;
			Thread.Sleep(100);
		}
		log.Write("stop timeout, no process was force-killed");
		return 1;
	}

	private static int Status(string root, AppConfig cfg, FileLog log)
	{
		string path = PidPath(root);
		bool flag = false;
		if (File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out var result))
		{
			try
			{
				flag = !Process.GetProcessById(result).HasExited;
			}
			catch
			{
				flag = false;
			}
		}
		bool flag2 = flag && File.Exists(ReadyPath(root)) && File.ReadAllText(ReadyPath(root)) == File.ReadAllText(path);
		log.Write($"status alive={flag} ready={flag2} channelPort={cfg.ChannelPort} gamePort={cfg.GamePort} log={log.Path}");
		Console.WriteLine(JsonSerializer.Serialize(new
		{
			alive = flag,
			ready = flag2
		}));
		return (!flag) ? 1 : 0;
	}

	private static int Preflight(string root, AppConfig cfg, FileLog log)
	{
		int fails = 0;
		var store = new CharStore(cfg, log, root);
		var script = Path.Combine(root, cfg.ChannelScriptPath);
		var channelTable = ChannelTable.Load(script, log, store.ActivitySwitches.Enabled(NeoDimensionCN.Event));
		Check("config", ok: true, $"channel={cfg.ChannelPort} game={cfg.GamePort} public={cfg.PublicAddress}");
		Check("channel-script", File.Exists(script) && channelTable.Endpoints.Count > 0,
			$"channels={channelTable.Channels.Count} endpoints={channelTable.Endpoints.Count}");
		var fixedPorts = new[] { cfg.ChannelPort, cfg.RelayPort, AuthHttpHost.Port };
		var listeners = new List<TcpListener>();
		try
		{
			var bound = BindGamePorts(cfg, channelTable, log, listeners);
			var ports = GamePorts(cfg, bound.Table).Concat(fixedPorts).ToArray();
			Check("ports-unique", ports.Distinct().Count() == ports.Length, $"loopback ports={ports.Length}");
			foreach (var port in GamePorts(cfg, bound.Table))
				Check("port-free", true, "127.0.0.1:" + port);
			foreach (var port in fixedPorts)
				Check("port-free", PortFree(port,cfg.NativeListenAddress), cfg.NativeListenAddress+":"+port);
		}
		catch (IOException e) { Check("port-free", false, e.Message); }
		finally { foreach (var listener in listeners) listener.Stop(); }
		Check("local-file", !store.PostgresUp, store.StateDir);
		return (fails != 0) ? 1 : 0;
		void Check(string name, bool ok, string detail)
		{
			log.Write($"preflight {name} {(ok ? "PASS" : "FAIL")} {detail}");
			if (!ok)
			{
				fails++;
			}
		}
	}

	private static bool PortFree(int port,IPAddress address)
	{
		try
		{
			TcpListener tcpListener = new TcpListener(address, port);
			tcpListener.Start();
			tcpListener.Stop();
			return true;
		}
		catch
		{
			return false;
		}
	}
}
