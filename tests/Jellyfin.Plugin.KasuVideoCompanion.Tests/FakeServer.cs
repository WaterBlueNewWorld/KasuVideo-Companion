// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>
/// A server that answers exactly what a test writes, however wrong. The companion's own HTTP code
/// talks to it, over connections in memory: thousands of real ones would use up the machine's ports.
/// </summary>
public sealed class FakeServer : IDisposable
{
    private static readonly ConcurrentDictionary<int, FakeServer> Servers = new();
    private static int _lastPort;

    private readonly CancellationTokenSource _stop = new();
    private readonly Func<string, Stream, CancellationToken, Task> _answer;
    private readonly int _port = Interlocked.Increment(ref _lastPort) % 60_000 + 1;
    private int _running;

    /// <summary>Starts it.</summary>
    /// <param name="answer">Answers a request (its head, and its body after it) on the stream; the connection closes after it.</param>
    public FakeServer(Func<string, Stream, CancellationToken, Task> answer)
    {
        _answer = answer;
        Servers[_port] = this;
    }

    public FakeServer(Func<string, string> answer)
        : this((head, stream, stop) => stream.WriteAsync(Encoding.UTF8.GetBytes(answer(head)), stop).AsTask())
    {
    }

    public Uri Address => new($"http://fake.test:{_port}/3/");

    /// <summary>The heads of the requests it got, with their bodies.</summary>
    public ConcurrentQueue<string> Heads { get; } = new();

    /// <summary>The most requests it was answering at once.</summary>
    public int MostAtOnce { get; private set; }

    public IEnumerable<string> Paths => Heads.Select(h => h.Split(' ')[1]);

    /// <summary>The companion's client, whose connections go to the fake servers.</summary>
    public static OutsideJson Outside(double seconds = 5, bool freshConnections = false) => new(TimeSpan.FromSeconds(seconds), freshConnections, ConnectAsync);

    public static string Json(string body, int status = 200, string headers = "") => Raw("application/json;charset=utf-8", body, status, headers);

    public static string Raw(string type, string body, int status = 200, string headers = "") =>
        string.Create(CultureInfo.InvariantCulture, $"HTTP/1.1 {status} X\r\nContent-Type: {type}\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n{headers}\r\n{body}");

    public void Dispose()
    {
        Servers.TryRemove(_port, out _);
        _stop.Cancel();
    }

    private static ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        if (!Servers.TryGetValue(context.DnsEndPoint.Port, out var server))
        {
            throw new SocketException((int)SocketError.ConnectionRefused);
        }

        // Small buffers, as a network has: what isn't read holds up what is written.
        var options = new PipeOptions(pauseWriterThreshold: 64 * 1024, resumeWriterThreshold: 32 * 1024, useSynchronizationContext: false);
        var there = new Pipe(options);
        var back = new Pipe(options);
        _ = server.ServeAsync(new Duplex(there.Reader, back.Writer));
        return ValueTask.FromResult<Stream>(new Duplex(back.Reader, there.Writer));
    }

    private async Task ServeAsync(Stream stream)
    {
        // As a server does: what it answers runs on its own.
        await Task.Yield();
        await using (stream)
        {
            try
            {
                var text = new StringBuilder();
                var buffer = new byte[4096];
                while (!IsWhole(text.ToString()))
                {
                    var read = await stream.ReadAsync(buffer, _stop.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        return;
                    }

                    text.Append(Encoding.UTF8.GetString(buffer, 0, read));
                }

                var now = Interlocked.Increment(ref _running);
                lock (Heads)
                {
                    MostAtOnce = Math.Max(MostAtOnce, now);
                }

                Heads.Enqueue(text.ToString());
                try
                {
                    await _answer(text.ToString(), stream, _stop.Token).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Decrement(ref _running);
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or InvalidOperationException)
            {
                // The companion hung up, as some tests want.
            }
        }
    }

    private static bool IsWhole(string request)
    {
        var end = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (end < 0)
        {
            return false;
        }

        var length = Regex.Match(request[..end], "Content-Length: (\\d+)", RegexOptions.IgnoreCase);
        return !length.Success || Encoding.UTF8.GetByteCount(request.AsSpan(end + 4)) >= int.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>One end of a connection.</summary>
    private sealed class Duplex(PipeReader reader, PipeWriter writer) : Stream
    {
        private readonly Stream _in = reader.AsStream();
        private readonly Stream _out = writer.AsStream();

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                return await _in.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested && e is OperationCanceledException or InvalidOperationException)
            {
                // This end hung up while it was waiting.
                throw new IOException("The connection is closed.", e);
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => _out.WriteAsync(buffer, cancellationToken);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _out.WriteAsync(buffer, offset, count, cancellationToken);

        public override Task FlushAsync(CancellationToken cancellationToken) => _out.FlushAsync(cancellationToken);

        public override void Flush() => _out.Flush();

        public override int Read(byte[] buffer, int offset, int count) => _in.Read(buffer, offset, count);

        public override void Write(byte[] buffer, int offset, int count) => _out.Write(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // Wakes whoever is waiting at this end, as a socket does.
                reader.CancelPendingRead();
                writer.CancelPendingFlush();
                reader.Complete();
                writer.Complete();
            }

            base.Dispose(disposing);
        }
    }
}
