// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>Thrown when what is saved can't be read, or a change can't be saved. Whatever was asked didn't happen.</summary>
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
/// A value kept in one versioned JSON file. Changes happen under one lock, and a new value takes
/// the old one's place only once it is saved: memory never holds what the disk doesn't. A file
/// that can't be read, or that a newer companion wrote, makes it unavailable. It is never taken
/// for an empty one and never written over; it is looked at again every <see cref="RetryEvery"/>.
/// </summary>
/// <typeparam name="T">The value. It is never changed in place.</typeparam>
public sealed class SavedState<T>
    where T : class
{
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
    private readonly int _version;
    private readonly T _initial;
    private readonly Func<T, bool> _sound;
    private readonly object _lock = new();
    private T? _value;
    private RequestStoreException? _failure;
    private DateTimeOffset _triedAt;

    /// <summary>Creates it; the file is read when it is first needed.</summary>
    /// <param name="file">Where it is kept.</param>
    /// <param name="clock">The time.</param>
    /// <param name="version">The version this companion reads and writes.</param>
    /// <param name="initial">What applies while nothing was ever saved.</param>
    /// <param name="sound">Whether a value that was read makes sense.</param>
    public SavedState(IRequestFile file, TimeProvider clock, int version, T initial, Func<T, bool> sound)
    {
        _file = file;
        _clock = clock;
        _version = version;
        _initial = initial;
        _sound = sound;
    }

    /// <summary>The value as it stands.</summary>
    /// <returns>The value.</returns>
    /// <exception cref="RequestStoreException">It can't be read.</exception>
    public T Read()
    {
        lock (_lock)
        {
            return Loaded();
        }
    }

    /// <summary>Changes the value: what <paramref name="change"/> gives takes its place once it is saved.</summary>
    /// <typeparam name="TAnswer">What the change answers.</typeparam>
    /// <param name="change">The change: what to answer, and the new value (null for no change).</param>
    /// <returns>What <paramref name="change"/> answered.</returns>
    /// <exception cref="RequestStoreException">It can't be read or saved; nothing changed.</exception>
    public TAnswer Update<TAnswer>(Func<T, (TAnswer Answer, T? Next)> change)
    {
        lock (_lock)
        {
            var (answer, next) = change(Loaded());
            if (next is null)
            {
                return answer;
            }

            var content = JsonSerializer.SerializeToUtf8Bytes(new Saved(_version, next), Json);
            try
            {
                _file.Replace(content);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new RequestStoreException("The change couldn't be saved.", e);
            }

            _value = next;
            return answer;
        }
    }

    private T Loaded()
    {
        if (_value is not null)
        {
            return _value;
        }

        var now = _clock.GetUtcNow();
        if (_failure is not null && now - _triedAt < RetryEvery)
        {
            throw new RequestStoreException(_failure.Message, _failure);
        }

        _triedAt = now;
        try
        {
            _value = Parse(_file.Read());
            _failure = null;
            return _value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            // Without the cause when it's the content's: its message may quote what the file holds.
            _failure = new RequestStoreException("The file couldn't be read.", e is JsonException ? null : e);
            throw _failure;
        }
        catch (RequestStoreException e)
        {
            _failure = e;
            throw;
        }
    }

    private T Parse(byte[]? content)
    {
        if (content is null)
        {
            return _initial;
        }

        // The version first, by itself: a newer companion's content may not fit this one's shape.
        using (var document = JsonDocument.Parse(content))
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty(nameof(Saved.Version), out var element)
                || element.ValueKind != JsonValueKind.Number
                || !element.TryGetInt32(out var version)
                || version < 1)
            {
                throw new RequestStoreException("The file isn't what it should be.");
            }

            if (version > _version)
            {
                throw new RequestStoreException("A newer companion wrote the file.");
            }
        }

        var value = JsonSerializer.Deserialize<Saved>(content, Json)?.Content;
        return value is not null && _sound(value) ? value : throw new RequestStoreException("The file isn't what it should be.");
    }

    /// <summary>What the file holds.</summary>
    /// <param name="Version">The version it was written in.</param>
    /// <param name="Content">The value.</param>
    private sealed record Saved(int Version, T Content);
}
