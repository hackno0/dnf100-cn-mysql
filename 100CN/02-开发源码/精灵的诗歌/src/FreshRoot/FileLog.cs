using System;
using System.IO;

namespace FreshRoot;

public sealed class FileLog
{
	private readonly string _path;

	private readonly object _gate = new object();

	public string Path => _path;

	public FileLog(string root)
	{
		string text = System.IO.Path.Combine(root, "log");
		Directory.CreateDirectory(text);
		_path = System.IO.Path.Combine(text, "server.log");
	}

	public void Write(string message)
	{
		string text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
		lock (_gate)
		{
			try
			{
				File.AppendAllText(_path, text + "\n");
			}
			catch
			{
			}
		}
		Console.WriteLine(text);
	}

    // 进入单机房间时一次追加整批通知。保留原来的逐包记录格式。
    internal void LogDungeonProfile(System.Collections.Generic.List<(ushort Op, int Size, string Tag, ushort Seq)> entries)
    {
        var lines = new System.Text.StringBuilder();
        string time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        foreach (var row in entries)
        {
            if (lines.Length != 0) lines.Append('\n').Append(time).Append(' ');
            lines.Append($"op S2C game opcode={row.Op} body={row.Size} {row.Tag} seq={row.Seq}");
        }
        if (lines.Length != 0) Write(lines.ToString());
    }

	public void LogOp(string direction, string where, ushort opcode, int bodyLen, string detail = "")
	{
		Write($"op {direction} {where} opcode={opcode} body={bodyLen} {detail}".TrimEnd());
	}
}
