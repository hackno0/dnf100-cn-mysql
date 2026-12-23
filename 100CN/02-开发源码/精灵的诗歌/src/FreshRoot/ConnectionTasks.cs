using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

// One instance per listener. Only its accept loop touches the list.
internal sealed class ConnectionTasks(FileLog log, string service, CancellationToken shutdown)
{
	private readonly List<Task> _active = [];

	public void Track(Task connection)
	{
		_active.RemoveAll(static task => task.IsCompletedSuccessfully);
		_active.Add(ObserveAsync(connection));
	}

	public Task DrainAsync() => Task.WhenAll(_active);

	private async Task ObserveAsync(Task connection)
	{
		try
		{
			await connection.ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
		{
			// Normal shutdown cancels pending client I/O.
		}
		catch (Exception ex)
		{
			// Includes failures while opening the stream or cleaning up a session.
			log.Write($"DIAG {service} connection error: {ex}");
		}
	}
}
