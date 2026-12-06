// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Text.Json;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>The careful client Sonarr, Bazarr and TMDB are asked through: what counts as an answer.</summary>
public sealed class OutsideJsonTests : IDisposable
{
    private readonly List<IDisposable> _used = [];

    public void Dispose() => _used.ForEach(u => u.Dispose());

    private async Task<OutsideAnswer> AskAsync(string raw)
    {
        var server = new FakeServer(_ => raw);
        var outside = FakeServer.Outside(5);
        _used.Add(server);
        _used.Add(outside);
        using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(server.Address, "x"));
        return await outside.SendAsync(message, CancellationToken.None);
    }

    [Theory]
    [InlineData("HTTP/1.1 204 NO CONTENT\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n", 204)] // Bazarr 1.6.2's, as captured
    [InlineData("HTTP/1.1 202 Accepted\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", 202)]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n", 200)]
    [InlineData("HTTP/1.1 401 Unauthorized\r\nContent-Type: application/problem+json\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", 401)]
    public async Task JsonWithNothingInItIsAnAnswerWithoutJson(string raw, int status) =>
        Assert.Equal(new OutsideAnswer(status, null, null), await AskAsync(raw));

    [Theory]
    [InlineData("{")]
    [InlineData(" ")]
    [InlineData("nul")]
    [InlineData("{\"a\":1}{")]
    public async Task JsonThatCantBeReadIsNoAnswer(string body) =>
        Assert.Same(OutsideAnswer.None, await AskAsync(FakeServer.Json(body)));

    [Fact]
    public async Task JsonIsRead()
    {
        var answer = await AskAsync(FakeServer.Json("{\"a\":1}", 201));
        Assert.Equal((201, JsonValueKind.Object, 1), (answer.Status, answer.Json!.Value.ValueKind, answer.Json.Value.GetProperty("a").GetInt32()));
    }
}
