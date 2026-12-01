// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>Thrown when the requests can't be read or saved. Whatever was asked didn't happen.</summary>
public sealed class RequestStoreException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What couldn't be done (never what the file holds).</param>
    /// <param name="inner">Why.</param>
    public RequestStoreException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Every series request, in one versioned JSON file (<c>series-requests.json</c>). Changes happen
/// under one lock, on a copy that takes the place of the old list only once it is saved: memory
/// never holds what the disk doesn't. A file that can't be read, or that a newer companion wrote,
/// makes the store unavailable. It is never taken for an empty one and never written over; it is
/// looked at again every <see cref="RetryEvery"/>.
/// </summary>
public sealed class RequestStore
{
    /// <summary>The file's name in the plugin's data folder.</summary>
    public const string FileName = "series-requests.json";

    /// <summary>The version this companion reads and writes.</summary>
    public const int Version = 1;

    /// <summary>How long an unreadable file is left alone before it is tried again.</summary>
    public static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    private readonly IRequestFile _file;
    private readonly TimeProvider _clock;
    private readonly object _lock = new();
    private IReadOnlyList<SeriesRequest>? _requests;
    private RequestStoreException? _failure;
    private DateTimeOffset _triedAt;

    /// <summary>Creates the store; the file is read when it is first needed.</summary>
    /// <param name="file">Where the requests are kept.</param>
    /// <param name="clock">The time.</param>
    public RequestStore(IRequestFile file, TimeProvider clock)
    {
        _file = file;
        _clock = clock;
    }

    /// <summary>Every request, as it stands. The list doesn't change afterwards.</summary>
    /// <returns>The requests, oldest first.</returns>
    /// <exception cref="RequestStoreException">They can't be read.</exception>
    public IReadOnlyList<SeriesRequest> All()
    {
        lock (_lock)
        {
            return Loaded();
        }
    }

    /// <summary>
    /// Changes the requests: <paramref name="change"/> gets a copy to work on, which is saved and
    /// takes the old list's place only if <paramref name="change"/> says it changed something and
    /// the save works.
    /// </summary>
    /// <typeparam name="T">What the change answers.</typeparam>
    /// <param name="change">The change: what to answer, and whether it changed anything.</param>
    /// <returns>What <paramref name="change"/> answered.</returns>
    /// <exception cref="RequestStoreException">They can't be read or saved; nothing changed.</exception>
    public T Update<T>(Func<List<SeriesRequest>, (T Answer, bool Changed)> change)
    {
        lock (_lock)
        {
            var copy = Loaded().ToList();
            var (answer, changed) = change(copy);
            if (!changed)
            {
                return answer;
            }

            // Its own array: a change that kept the list can't touch what is stored.
            var next = copy.ToArray();
            var content = JsonSerializer.SerializeToUtf8Bytes(new Saved(Version, next), Json);
            try
            {
                _file.Replace(content);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new RequestStoreException("The series requests couldn't be saved.", e);
            }

            _requests = next;
            return answer;
        }
    }

    private IReadOnlyList<SeriesRequest> Loaded()
    {
        if (_requests is not null)
        {
            return _requests;
        }

        var now = _clock.GetUtcNow();
        if (_failure is not null && now - _triedAt < RetryEvery)
        {
            throw new RequestStoreException(_failure.Message, _failure);
        }

        _triedAt = now;
        try
        {
            _requests = Parse(_file.Read());
            _failure = null;
            return _requests;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _failure = new RequestStoreException("The series requests couldn't be read.", e);
            throw _failure;
        }
        catch (RequestStoreException e)
        {
            _failure = e;
            throw;
        }
    }

    private static SeriesRequest[] Parse(byte[]? content)
    {
        if (content is null)
        {
            return [];
        }

        // The version first, by itself: a newer companion's requests may not fit this one's shape.
        using (var document = JsonDocument.Parse(content))
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty(nameof(Saved.Version), out var element)
                || element.ValueKind != JsonValueKind.Number
                || !element.TryGetInt32(out var version)
                || version < 1)
            {
                throw new RequestStoreException("The series requests' file isn't one.");
            }

            if (version > Version)
            {
                throw new RequestStoreException("A newer companion wrote the series requests.");
            }
        }

        var requests = JsonSerializer.Deserialize<Saved>(content, Json)?.Requests;
        if (requests is null
            || requests.Any(r => r is null)
            || requests.Select(r => r.Id).Distinct().Count() != requests.Length)
        {
            throw new RequestStoreException("The series requests' file isn't one.");
        }

        return requests;
    }

    /// <summary>What the file holds.</summary>
    /// <param name="Version">The version it was written in.</param>
    /// <param name="Requests">The requests, oldest first.</param>
    private sealed record Saved(int Version, SeriesRequest[] Requests);
}
