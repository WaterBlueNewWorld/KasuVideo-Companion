// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Net;
using System.Text.Json;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>What another server answered: its status, and its JSON if it was JSON.</summary>
/// <param name="Status">The status; 0 when there was no usable answer.</param>
/// <param name="Json">The JSON, or null: it wasn't JSON, or there was nothing in it.</param>
/// <param name="RetryAfter">How long it asks to be left alone, if it does.</param>
public sealed record OutsideAnswer(int Status, JsonElement? Json, TimeSpan? RetryAfter)
{
    /// <summary>No usable answer: none at all, not in time, too long, cut short, or JSON that can't be read.</summary>
    public static readonly OutsideAnswer None = new(0, null, null);
}

/// <summary>
/// Asks other servers for JSON, with keys that may go to them and nowhere else: no redirect is
/// followed (the key would go along), no cookie kept, no more read than <see cref="MaxBytes"/>,
/// and none of it waited for longer than <see cref="Timeout"/>. Nothing of an answer's text or an
/// address is ever logged or passed on.
/// </summary>
public sealed class OutsideJson : IDisposable
{
    /// <summary>The most of an answer that is read, unpacked.</summary>
    public const int MaxBytes = 2 * 1024 * 1024;

    private readonly HttpMessageInvoker _http;

    /// <summary>Creates it, with its own connections.</summary>
    /// <param name="timeout">How long an answer may take, its body included.</param>
    /// <param name="freshConnections">Whether each request gets a connection of its own: one that is used again may be closed at the other end, and the request then be sent twice.</param>
    /// <param name="connect">Makes its connections; the tests have their own.</param>
    public OutsideJson(
        TimeSpan timeout,
        bool freshConnections = false,
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect = null)
    {
        Timeout = timeout;
        _http = new HttpMessageInvoker(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = freshConnections ? TimeSpan.Zero : TimeSpan.FromMinutes(5),
            ActivityHeadersPropagator = null,
            ConnectCallback = connect,
        });
    }

    /// <summary>Gets how long an answer may take, its body included.</summary>
    public TimeSpan Timeout { get; }

    /// <summary>Sends <paramref name="request"/>.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>The answer, or <see cref="OutsideAnswer.None"/>.</returns>
    public async Task<OutsideAnswer> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        try
        {
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            var retry = response.Headers.RetryAfter?.Delta;
            if (response.Content.Headers.ContentType?.MediaType is not ("application/json" or "application/problem+json"))
            {
                return new OutsideAnswer((int)response.StatusCode, null, retry);
            }

            var body = await ReadAsync(response.Content, limit.Token).ConfigureAwait(false);
            if (body is null)
            {
                return OutsideAnswer.None;
            }

            // Said to be JSON, and nothing in it (Bazarr 1.6's 204s are): an answer all the same, its
            // status without JSON. JSON that is there and can't be read is no answer.
            if (body.Length == 0)
            {
                return new OutsideAnswer((int)response.StatusCode, null, retry);
            }

            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 32 });
            return new OutsideAnswer((int)response.StatusCode, document.RootElement.Clone(), retry);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or InvalidDataException
            || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return OutsideAnswer.None;
        }
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();

    private static async Task<byte[]?> ReadAsync(HttpContent content, CancellationToken cancellationToken)
    {
        // Counted as it is unpacked: what the answer says of its length isn't trusted.
        using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var kept = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (kept.Length + read > MaxBytes)
            {
                return null;
            }

            kept.Write(buffer, 0, read);
        }

        return kept.ToArray();
    }
}
