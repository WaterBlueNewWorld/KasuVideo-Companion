// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>A server on this machine that answers exactly what a test writes, however wrong.</summary>
public sealed class FakeServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<string, Stream, CancellationToken, Task> _answer;
    private int _running;

    /// <summary>Starts it.</summary>
    /// <param name="answer">Answers a request (its head) on the stream; the connection closes after it.</param>
    public FakeServer(Func<string, Stream, CancellationToken, Task> answer)
    {
        _answer = answer;
        _listener.Start();
        _ = AcceptAsync();
    }

    public FakeServer(Func<string, string> answer)
        : this((head, stream, stop) => stream.WriteAsync(Encoding.UTF8.GetBytes(answer(head)), stop).AsTask())
    {
    }

    public Uri Address => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/3/");

    /// <summary>The heads of the requests it got.</summary>
    public ConcurrentQueue<string> Heads { get; } = new();

    /// <summary>The most requests it was answering at once.</summary>
    public int MostAtOnce { get; private set; }

    public IEnumerable<string> Paths => Heads.Select(h => h.Split(' ')[1]);

    public static string Json(string body, int status = 200, string headers = "") => Raw("application/json;charset=utf-8", body, status, headers);

    public static string Raw(string type, string body, int status = 200, string headers = "") =>
        string.Create(CultureInfo.InvariantCulture, $"HTTP/1.1 {status} X\r\nContent-Type: {type}\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n{headers}\r\n{body}");

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            _ = ServeAsync(client);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var head = new StringBuilder();
                var buffer = new byte[4096];
                while (!head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    var read = await stream.ReadAsync(buffer, _stop.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        return;
                    }

                    head.Append(Encoding.ASCII.GetString(buffer, 0, read));
                }

                // The body, if it says it has one.
                var length = System.Text.RegularExpressions.Regex.Match(head.ToString(), "Content-Length: (\\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var end = head.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
                while (length.Success && head.Length - end < int.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture))
                {
                    var read = await stream.ReadAsync(buffer, _stop.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        return;
                    }

                    head.Append(Encoding.ASCII.GetString(buffer, 0, read));
                }

                var now = Interlocked.Increment(ref _running);
                lock (Heads)
                {
                    MostAtOnce = Math.Max(MostAtOnce, now);
                }

                Heads.Enqueue(head.ToString());
                try
                {
                    await _answer(head.ToString(), stream, _stop.Token).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Decrement(ref _running);
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or SocketException)
            {
                // The companion hung up, as some tests want.
            }
        }
    }
}
