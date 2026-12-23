using System.IO;
using System.Text.Json;

namespace FreshRoot;

public sealed class AppConfig
{
    public RemoteServerConfig Remote { get; set; } = new();
    public MarketConfig Market {get;set;}=new();
    public NativeNetworkConfig Network {get;set;}=new();
    internal System.Net.IPAddress NativeListenAddress=>Remote.Enabled?Remote.NativeListenAddress:System.Net.IPAddress.Loopback;
	public sealed class MySqlConfig
	{
		public string ConnectionStringEnvironment { get; set; } = "CN100_MYSQL_CONNECTION";
	}

	public MySqlConfig MySql { get; set; } = new();

	public sealed class DbConfig
	{
		public string Host { get; set; } = "127.0.0.1";

		public int Port { get; set; } = 5432;

		public string Database { get; set; } = "serve100";

		public string Username { get; set; } = "serve100";

		public string Password { get; set; } = "arad100test";
	}

	public string PublicAddress { get; set; } = "127.0.0.1";

	public int ChannelPort { get; set; } = 7001;

	public int GamePort { get; set; } = 10019;

	public int RelayPort { get; set; } = 20181;

	public int GmPort { get; set; } = 18081;

	public string ChannelScriptPath { get; set; } = "channel_info.etc";

	public DbConfig Database { get; set; } = new DbConfig();

	// The CN collection challenge 8 counts 50 simultaneous level-100 characters.
    internal const int RosterCapacity = 50;
    public int MaxCharacters { get; set; } = RosterCapacity;
    // Local configs generated before FIX-0004 used a fixed default of 32.
    [System.Text.Json.Serialization.JsonIgnore]
    internal int RosterSlots => MaxCharacters == 32 ? RosterCapacity : System.Math.Clamp(MaxCharacters, 0, RosterCapacity);

	public string ConnectionString => $"Host={Database.Host};Port={Database.Port};Database={Database.Database};Username={Database.Username};Password={Database.Password};Timeout=3";

	public static AppConfig Load(string root, FileLog log)
	{
		string text = Path.Combine(root, "config.json");
		if (!File.Exists(text))
		{
			AppConfig appConfig = new AppConfig();
			Directory.CreateDirectory(root);
			File.WriteAllText(text, JsonSerializer.Serialize(appConfig, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
			log.Write("config created default " + text);
			return appConfig;
		}
		return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(text), new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true
		}) ?? new AppConfig();
	}
}
