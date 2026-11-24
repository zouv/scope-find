using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ScopeFind.Core.Search;

namespace ScopeFind.App;

internal static class InstanceChannel
{
    private const int MaxMessage = 256 * 1024;
    private const int TimeoutMs = 3500;
    private const PipeOptions Flags = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    internal static Task ListenAsync(string name, Action<LaunchSearch> receive, CancellationToken token) =>
        ListenAsync(name, async (server, limit) =>
        {
            var length = new byte[4];
            await server.ReadExactlyAsync(length, limit).ConfigureAwait(false);
            var size = BinaryPrimitives.ReadInt32LittleEndian(length);
            if (size is <= 0 or > MaxMessage) return;
            var bytes = new byte[size];
            await server.ReadExactlyAsync(bytes, limit).ConfigureAwait(false);
            var request = JsonSerializer.Deserialize<LaunchSearch>(bytes);
            if (request is null || request.Help) return;
            request.CheckLengths();
            receive(request);
            await server.WriteAsync(new byte[] { 1 }, limit).ConfigureAwait(false);
        }, token);

    // Separate from profile activation: stop targets exactly the script-managed PID/start time.
    internal static Task ListenForExitAsync(string name, Func<CancellationToken, Task<bool>> requestExit, CancellationToken token) =>
        ListenAsync(name, async (server, limit) =>
        {
            var command = new byte[1];
            await server.ReadExactlyAsync(command, limit).ConfigureAwait(false);
            if (command[0] != 1) return;
            command[0] = await requestExit(limit).ConfigureAwait(false) ? (byte)1 : (byte)0;
            await server.WriteAsync(command, limit).ConfigureAwait(false);
        }, token);

    private static async Task ListenAsync(string name, Func<NamedPipeServerStream, CancellationToken, Task> process, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Flags);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeoutMs);
                await process(server, limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException or OperationCanceledException)
            {
                try { await Task.Delay(100, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    internal static async Task SendAsync(string name, LaunchSearch request)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(request);
        if (bytes.Length > MaxMessage) throw new ArgumentException("传递给搜索窗口的命令过长。");
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, Flags);
        using var token = new CancellationTokenSource(TimeoutMs);
        await client.ConnectAsync(TimeoutMs, token.Token).ConfigureAwait(false);
        var length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        await client.WriteAsync(length, token.Token).ConfigureAwait(false);
        await client.WriteAsync(bytes, token.Token).ConfigureAwait(false);
        await client.ReadExactlyAsync(length.AsMemory(0, 1), token.Token).ConfigureAwait(false);
        if (length[0] != 1) throw new IOException("已有窗口未确认搜索请求。");
    }
}
