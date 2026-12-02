// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Text;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>A disk in memory, which fails when told to.</summary>
public sealed class FakeRequestFile : IRequestFile
{
    public byte[]? Content { get; set; }

    public int Reads { get; private set; }

    public int Writes { get; private set; }

    public Exception? ReadFails { get; set; }

    public Exception? WriteFails { get; set; }

    public string Text
    {
        get => Encoding.UTF8.GetString(Content ?? []);
        set => Content = Encoding.UTF8.GetBytes(value);
    }

    public byte[]? Read()
    {
        Reads++;
        return ReadFails is { } e ? throw e : Content;
    }

    /// <summary>Runs before a write has its effect; what it throws, the write throws.</summary>
    public Action Before { get; set; } = () => { };

    /// <summary>Runs after it has had it.</summary>
    public Action After { get; set; } = () => { };

    public void Replace(byte[] content)
    {
        Writes++;
        Before();
        Content = WriteFails is { } e ? throw e : content;
        After();
    }
}

/// <summary>Who's who, in memory.</summary>
public sealed class FakeRequestPeople : IRequestPeople
{
    public Dictionary<Guid, RequestPerson> People { get; } = [];

    public RequestPerson? Find(Guid userId) => People.GetValueOrDefault(userId);
}

/// <summary>The rules over a fake disk, with two members, an administrator and a guest.</summary>
public sealed class RequestWorld
{
    public static readonly Guid Mika = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid Rin = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid Admin = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid Guest = Guid.Parse("44444444-4444-4444-4444-444444444444");
    public static readonly Guid Disabled = Guid.Parse("55555555-5555-5555-5555-555555555555");
    public static readonly Guid Nobody = Guid.Parse("66666666-6666-6666-6666-666666666666");
    public static readonly SendOptions Options = new(4, "/tv", SeriesType.Standard);

    public RequestWorld()
    {
        People.People[Mika] = new RequestPerson(false, false, false);
        People.People[Rin] = new RequestPerson(false, false, false);
        People.People[Admin] = new RequestPerson(true, false, false);
        People.People[Guest] = new RequestPerson(false, true, false);
        People.People[Disabled] = new RequestPerson(true, false, true);
        Service = Open();
    }

    public FakeClock Clock { get; } = new();

    public FakeRequestFile File { get; } = new();

    public FakeRequestPeople People { get; } = new();

    public RequestSettings Settings { get; set; } = new(true, 5, null);

    public RequestStore Store { get; private set; } = null!;

    public RequestService Service { get; private set; }

    public static ResolvedSeries Series(int tvdb = 100, int tmdb = 0) =>
        new(tmdb == 0 ? tvdb + 1000 : tmdb, tvdb, $"Series {tvdb}", 2023, [0, 1, 2, 3]);

    /// <summary>The service over what the disk holds, as after a restart.</summary>
    public RequestService Open()
    {
        Store = new RequestStore(File, Clock);
        return Service = new RequestService(Store, new RequestGate(People), () => Settings, Clock, NullLogger<RequestService>.Instance);
    }

    public SeriesRequest Make(Guid who, int tvdb = 100, params int[] seasons)
    {
        var made = Service.Create(who, Series(tvdb), seasons.Length == 0 ? [1] : seasons);
        Assert.Null(made.Error);
        return made.Value!;
    }

    /// <summary>A pending request put in the store as it is, as one made before seasons on their way were refused.</summary>
    public SeriesRequest MakeBefore(Guid who, int tvdb = 100, params int[] seasons)
    {
        var series = Series(tvdb);
        var now = Clock.GetUtcNow().UtcDateTime;
        var made = new SeriesRequest
        {
            Id = Guid.NewGuid(),
            Revision = 1,
            RequesterId = who,
            TmdbId = series.TmdbId,
            TvdbId = tvdb,
            Title = series.Title,
            Year = series.Year,
            Seasons = seasons.Length == 0 ? [1] : seasons,
            State = RequestState.Pending,
            CreatedAt = now,
            ChangedAt = now,
        };
        Store.Update(all =>
        {
            all.Add(made);
            return (0, true);
        });
        return made;
    }

    public SeriesRequest Get(Guid id) => Store.All().Single(r => r.Id == id);

    public SeriesRequest Approve(SeriesRequest request) => Ok(Service.Approve(Admin, request.Id, Get(request.Id).Revision, Options));

    public SeriesRequest Claim(Guid id)
    {
        var claimed = Service.ClaimNext();
        Assert.Equal(id, claimed?.Id);
        return claimed!;
    }

    public SeriesRequest Ok(RequestResult<SeriesRequest> result)
    {
        Assert.Null(result.Error);
        return result.Value!;
    }

    /// <summary>A request of Mika's brought to <paramref name="state"/> by the rules themselves.</summary>
    public SeriesRequest Reach(RequestState state)
    {
        var id = Make(Mika).Id;
        switch (state)
        {
            case RequestState.Pending:
                break;
            case RequestState.Declined:
                Ok(Service.Decline(Admin, id, 1, "no"));
                break;
            case RequestState.Cancelled:
                Ok(Service.Cancel(Mika, id));
                break;
            default:
                Approve(Get(id));
                if (state == RequestState.Approved)
                {
                    break;
                }

                var attempt = Claim(id).AttemptId!.Value;
                if (state == RequestState.Sending)
                {
                    break;
                }

                Service.FinishSend(id, attempt, state switch
                {
                    RequestState.Failed => SendOutcome.Refused,
                    RequestState.NeedsAdmin or RequestState.Linked => SendOutcome.AlreadyThere,
                    _ => SendOutcome.Sent,
                }, 7);
                if (state == RequestState.Linked)
                {
                    Ok(Service.Link(Admin, id, Get(id).Revision));
                }
                else if (state == RequestState.Completed)
                {
                    Service.Complete(id);
                }
                else if (state == RequestState.Gone)
                {
                    Service.MarkGone(id);
                }

                break;
        }

        Assert.Equal(state, Get(id).State);
        return Get(id);
    }
}
