using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Options;

namespace SmartNutrition.Api.Features.LabReports;

public sealed class LabDocumentScannerOptions
{
    public bool Enabled { get; set; }
    public string Address { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 3310;
    public int TimeoutSeconds { get; set; } = 8;
}

// clamd INSTREAM: https://docs.clamav.net/manual/Usage/ClamdProtocol.html
// Only an explicitly configured local daemon receives bytes. No paths, filenames,
// public scanning API, provider response text or health content are logged.
public sealed class ClamAvLabDocumentScanner(IOptions<LabDocumentScannerOptions> options) : ILabDocumentScanner
{
    private static IPAddress? Address(LabDocumentScannerOptions settings) =>
        settings.Enabled && settings.Port is >= 1 and <= 65535 && settings.TimeoutSeconds is >= 1 and <= 8 &&
        IPAddress.TryParse(settings.Address, out var address) && IPAddress.IsLoopback(address) ? address : null;

    public async Task<bool> IsReadyAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var settings = options.Value;
        var address = Address(settings);
        if (address is null) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(settings.TimeoutSeconds, 2)));
        try
        {
            using var client = new TcpClient(address.AddressFamily);
            await client.ConnectAsync(address, settings.Port, timeout.Token);
            await using var socket = client.GetStream();
            await socket.WriteAsync("zPING\0"u8.ToArray(), timeout.Token);
            var reply = new byte[5];
            await socket.ReadExactlyAsync(reply, timeout.Token);
            return reply.AsSpan().SequenceEqual("PONG\0"u8);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is SocketException or IOException) { return false; }
    }

    public async Task<LabDocumentScanResult> ScanAsync(Stream content, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var settings = options.Value;
        var address = Address(settings);
        if (address is null || !content.CanRead) return LabDocumentScanResult.Unavailable;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            using var client = new TcpClient(address.AddressFamily);
            await client.ConnectAsync(address, settings.Port, timeout.Token);
            await using var socket = client.GetStream();
            await socket.WriteAsync("zINSTREAM\0"u8.ToArray(), timeout.Token);
            var buffer = new byte[65536]; var header = new byte[4]; var total = 0;
            while (true)
            {
                var count = await content.ReadAsync(buffer, timeout.Token);
                if (count == 0) break;
                total += count;
                if (total > LabHttp.MaxFile) return LabDocumentScanResult.Unavailable;
                BinaryPrimitives.WriteInt32BigEndian(header, count);
                await socket.WriteAsync(header, timeout.Token);
                await socket.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
            }
            if (total == 0) return LabDocumentScanResult.Unavailable;
            Array.Clear(header); await socket.WriteAsync(header, timeout.Token);
            var response = new byte[1024]; var length = 0;
            while (length < response.Length)
            {
                var count = await socket.ReadAsync(response.AsMemory(length, 1), timeout.Token);
                if (count == 0) return LabDocumentScanResult.Unavailable;
                if (response[length] == 0)
                {
                    var message = Encoding.ASCII.GetString(response, 0, length);
                    return message == "stream: OK" ? LabDocumentScanResult.Clean
                        : message.StartsWith("stream: ", StringComparison.Ordinal) && message.EndsWith(" FOUND", StringComparison.Ordinal)
                            ? LabDocumentScanResult.Rejected : LabDocumentScanResult.Unavailable;
                }
                length++;
            }
            return LabDocumentScanResult.Unavailable;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return LabDocumentScanResult.Unavailable; }
        catch (Exception ex) when (ex is SocketException or IOException) { return LabDocumentScanResult.Unavailable; }
    }
}
