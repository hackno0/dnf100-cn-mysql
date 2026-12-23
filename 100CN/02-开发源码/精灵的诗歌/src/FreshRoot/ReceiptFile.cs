namespace FreshRoot;

public sealed record ReceiptFile(int Schema, int Pid, string AccountId, string LogSession, long StartedUtcTicks, string ClientPath);
