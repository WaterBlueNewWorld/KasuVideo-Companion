// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>The requests' store: memory never holds what the disk doesn't, and an unreadable file is never an empty one.</summary>
public class RequestStoreTests
{
    private static readonly RequestState[] Every = Enum.GetValues<RequestState>();

    public static TheoryData<string> NotRequests => new()
    {
        string.Empty,
        "{",
        "null",
        "[]",
        "7",
        "{}",
        "{\"Version\":1}",
        "{\"Version\":1,\"Content\":null}",
        "{\"Version\":1,\"Content\":[null]}",
        "{\"Version\":1,\"Content\":[{}]}",
        "{\"Version\":0,\"Content\":[]}",
        "{\"Version\":-1,\"Content\":[]}",
        "{\"Version\":\"1\",\"Content\":[]}",
        "{\"Version\":1.5,\"Content\":[]}",
        "{\"Version\":2,\"Content\":[]}",
        "{\"Version\":2}",
        "{\"Content\":[]}",
    };

    [Fact]
    public void NothingSavedIsEmpty()
    {
        var world = new RequestWorld();
        Assert.Empty(world.Store.All());
        Assert.Equal(0, world.File.Writes);
    }

    [Theory]
    [MemberData(nameof(NotRequests))]
    public void WhatIsntTheRequestsMakesThemUnavailableAndIsNeverWrittenOver(string content)
    {
        // Without the cause, which might quote what the file holds.
        var world = new RequestWorld { File = { Text = content } };
        Assert.Null(Assert.Throws<RequestStoreException>(() => world.Store.All()).InnerException);
        Assert.Equal(RequestError.StoreUnavailable, world.Service.Create(RequestWorld.Mika, RequestWorld.Series(), [1]).Error);
        Assert.Throws<RequestStoreException>(() => world.Service.ClaimNext());
        Assert.Equal(0, world.File.Writes);
        Assert.Equal(content, world.File.Text);
    }

    [Fact]
    public void ANewerCompanionsRequestsAreLeftAloneWhateverTheirShape()
    {
        var world = new RequestWorld { File = { Text = "{\"Version\":2,\"Content\":{\"other\":\"shape\"}}" } };
        var refused = Assert.Throws<RequestStoreException>(() => world.Store.All());
        Assert.Contains("newer", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"State\": \"Pending\"", "\"State\": \"Bought\"")]
    [InlineData("\"State\": \"Pending\"", "\"State\": 0")]
    [InlineData("\"Title\": \"Series 100\"", "\"Title\": null")]
    [InlineData("\"Seasons\": [", "\"Seasons\": null, \"Other\": [")]
    [InlineData("\"TvdbId\": 100", "\"Tvdb\": 100")]
    public void ASpoiltRequestMakesThemUnavailable(string from, string to)
    {
        var world = new RequestWorld();
        world.Make(RequestWorld.Mika);
        Assert.Contains(from, world.File.Text, StringComparison.Ordinal);
        world.File.Text = world.File.Text.Replace(from, to, StringComparison.Ordinal);
        world.Open();
        Assert.Throws<RequestStoreException>(() => world.Store.All());
    }

    [Fact]
    public void TwoRequestsWithOneIdMakeThemUnavailable()
    {
        var world = new RequestWorld();
        var first = world.Make(RequestWorld.Mika);
        var second = world.Make(RequestWorld.Rin);
        world.File.Text = world.File.Text.Replace(second.Id.ToString(), first.Id.ToString(), StringComparison.Ordinal);
        world.Open();
        Assert.Throws<RequestStoreException>(() => world.Store.All());
    }

    [Fact]
    public void AnUnreadableFileIsTriedAgainLaterNotEveryTime()
    {
        var world = new RequestWorld();
        var id = world.Make(RequestWorld.Mika).Id;
        world.File.ReadFails = new IOException("busy");
        world.Open();
        var before = world.File.Reads;
        Assert.Throws<RequestStoreException>(() => world.Store.All());
        Assert.Throws<RequestStoreException>(() => world.Store.All());
        world.Clock.Advance(SavedState<SeriesRequest[]>.RetryEvery - TimeSpan.FromMilliseconds(1));
        world.File.ReadFails = null;
        Assert.Throws<RequestStoreException>(() => world.Store.All());
        Assert.Equal(before + 1, world.File.Reads);
        world.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(id, Assert.Single(world.Store.All()).Id);
    }

    [Fact]
    public void AFileThatMayNotBeReadIsNotAnEmptyOne()
    {
        var world = new RequestWorld { File = { ReadFails = new UnauthorizedAccessException() } };
        Assert.Equal(RequestError.StoreUnavailable, world.Service.Create(RequestWorld.Mika, RequestWorld.Series(), [1]).Error);
        Assert.Equal(0, world.File.Writes);
    }

    [Fact]
    public void EveryStateComesBackAsItWas()
    {
        foreach (var state in Every)
        {
            var world = new RequestWorld();
            var before = world.Reach(state);
            world.Open();
            var after = world.Get(before.Id);
            Assert.Equal(before with { Seasons = after.Seasons }, after);
            Assert.Equal(before.Seasons, after.Seasons);
            Assert.Contains($"\"State\": \"{state}\"", world.File.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void WhatIsntChangedIsntSaved()
    {
        var world = new RequestWorld();
        world.Make(RequestWorld.Mika);
        var writes = world.File.Writes;
        world.Service.Cancel(RequestWorld.Rin, world.Store.All()[0].Id);
        world.Service.ClaimNext();
        world.Service.Prune();
        world.Service.TargetChanged();
        world.Service.Forget(RequestWorld.Rin);
        world.Service.Complete(Guid.NewGuid());
        Assert.Equal(writes, world.File.Writes);
    }

    [Fact]
    public void AListThatWasReadNeverChanges()
    {
        var world = new RequestWorld();
        var read = world.Store.All();
        world.Make(RequestWorld.Mika);
        Assert.Empty(read);
        Assert.False(world.Store.All() is SeriesRequest[], "what is stored could be changed through it");
        List<SeriesRequest>? kept = null;
        world.Store.Update(all =>
        {
            kept = all;
            all[0] = all[0] with { Revision = 9 };
            return (0, true);
        });
        kept!.Clear();
        Assert.Equal(9, Assert.Single(world.Store.All()).Revision);
    }

    [Fact]
    public void AChangeThatThrowsChangesNothing()
    {
        var world = new RequestWorld();
        world.Make(RequestWorld.Mika);
        var saved = world.File.Text;
        Assert.Throws<InvalidOperationException>(() => world.Store.Update<int>(all =>
        {
            all.Clear();
            throw new InvalidOperationException();
        }));
        Assert.Single(world.Store.All());
        Assert.Equal(saved, world.File.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryChangeThatCantBeSavedDidntHappen(bool denied)
    {
        // Each action, from a state it changes; the disk fails at exactly that write.
        var actions = new (RequestState From, Action<RequestWorld, SeriesRequest> Act)[]
        {
            (RequestState.Pending, (w, _) => w.Service.Create(RequestWorld.Rin, RequestWorld.Series(), [1])),
            (RequestState.Pending, (w, r) => w.Service.Cancel(RequestWorld.Mika, r.Id)),
            (RequestState.Pending, (w, r) => w.Service.Approve(RequestWorld.Admin, r.Id, r.Revision, RequestWorld.Options)),
            (RequestState.Pending, (w, r) => w.Service.Decline(RequestWorld.Admin, r.Id, r.Revision, "no")),
            (RequestState.Failed, (w, r) => w.Service.Retry(RequestWorld.Admin, r.Id, r.Revision, null)),
            (RequestState.NeedsAdmin, (w, r) => w.Service.Link(RequestWorld.Admin, r.Id, r.Revision)),
            (RequestState.Approved, (w, _) => w.Service.ClaimNext()),
            (RequestState.Sending, (w, r) => w.Service.FinishSend(r.Id, r.AttemptId!.Value, SendOutcome.Sent, 7)),
            (RequestState.Sending, (w, r) => w.Service.ReleaseSend(r.Id, r.AttemptId!.Value)),
            (RequestState.Sending, (w, r) => w.Service.MarkAsked(r.Id, r.AttemptId!.Value)),
            (RequestState.Sent, (w, r) => w.Service.Complete(r.Id)),
            (RequestState.Sent, (w, r) => w.Service.MarkGone(r.Id)),
            (RequestState.Sending, (w, _) => w.Service.TargetChanged()),
            (RequestState.Pending, (w, _) => w.Service.Forget(RequestWorld.Mika)),
        };
        foreach (var (from, act) in actions)
        {
            var world = new RequestWorld();
            var request = world.Reach(from);
            var saved = world.File.Text;
            var writes = world.File.Writes;
            world.File.WriteFails = denied ? new UnauthorizedAccessException() : new IOException("full");
            try
            {
                act(world, request);
            }
            catch (RequestStoreException)
            {
                // The worker's calls say it this way, the routes' with an error.
            }

            Assert.Equal(writes + 1, world.File.Writes);
            Assert.Equal(request, Assert.Single(world.Store.All()));
            Assert.Equal(saved, world.File.Text);

            // And it works once the disk does.
            world.File.WriteFails = null;
            act(world, request);
            Assert.NotEqual(saved, world.File.Text);
        }
    }

    [Fact]
    public void TheRealFileIsReplacedWhole()
    {
        var folder = Path.Combine(Path.GetTempPath(), "kasu-requests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(folder, "deeper", RequestStore.FileName);
            var file = new RequestFile(path);
            Assert.Null(file.Read());
            file.Replace(Encoding.UTF8.GetBytes("one, and quite long"));
            File.WriteAllText(path + ".tmp", "left over from a crash, and longer than anything");
            file.Replace(Encoding.UTF8.GetBytes("two"));
            Assert.Equal("two", Encoding.UTF8.GetString(file.Read()!));
            Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            }
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void TheRealFileKeepsTheOldContentWhenItCantBeReplaced()
    {
        var folder = Directory.CreateTempSubdirectory("kasu-requests-").FullName;
        try
        {
            var path = Path.Combine(folder, RequestStore.FileName);
            var file = new RequestFile(path);
            file.Replace(Encoding.UTF8.GetBytes("one"));

            // Nothing can be written beside it: a folder has the temporary file's name.
            Directory.CreateDirectory(path + ".tmp");
            var failure = Record.Exception(() => file.Replace(Encoding.UTF8.GetBytes("two")));
            Assert.True(failure is IOException or UnauthorizedAccessException, failure?.GetType().Name ?? "it didn't fail");
            Assert.Equal("one", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void TheRealFileThatCantBeReadIsNotMissing()
    {
        // A folder in its place: there, and not readable as a file, on every system.
        var folder = Directory.CreateTempSubdirectory("kasu-requests-").FullName;
        try
        {
            var failure = Record.Exception(() => new RequestFile(folder).Read());
            Assert.True(failure is IOException or UnauthorizedAccessException, failure?.GetType().Name ?? "it didn't fail");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void AStoreOverTheRealFileComesBackAfterARestart()
    {
        var folder = Directory.CreateTempSubdirectory("kasu-requests-").FullName;
        try
        {
            var path = Path.Combine(folder, RequestStore.FileName);
            var request = new RequestWorld().Make(RequestWorld.Mika);
            new RequestStore(new RequestFile(path), TimeProvider.System).Update(all =>
            {
                all.Add(request);
                return (0, true);
            });
            Assert.Equal(request.Id, Assert.Single(new RequestStore(new RequestFile(path), TimeProvider.System).All()).Id);
            using var saved = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(RequestStore.Version, saved.RootElement.GetProperty("Version").GetInt32());
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
