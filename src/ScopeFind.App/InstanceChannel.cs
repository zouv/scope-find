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

    internal static async Task ListenAsync(string name, Action<LaunchSearch> receive, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Flags);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeoutMs);
                var length = new byte[4];
                await server.ReadExactlyAsync(length, limit.Token).ConfigureAwait(false);
                var size = BinaryPrimitives.ReadInt32LittleEndian(length);
                if (size is <= 0 or > MaxMessage) continue;
                var bytes = new byte[size];
                await server.ReadExactlyAsync(bytes, limit.Token).ConfigureAwait(false);
                var request = JsonSerializer.Deserialize<LaunchSearch>(bytes);
                if (request is null || request.Help) continue;
                request.CheckLengths();
                receive(request);
                await server.WriteAsync(new byte[] { 1 }, limit.Token).ConfigureAwait(false);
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
