// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>
/// Who may use series requests, asked of Jellyfin each time. The guard
/// (<see cref="Guests.GuestGuard"/>) keeps guests off the routes already; this keeps them out
/// whatever the route, with everyone who isn't a user.
/// </summary>
public sealed class RequestGate
{
    private readonly IRequestPeople _people;

    /// <summary>Creates the gate.</summary>
    /// <param name="people">Who's who.</param>
    public RequestGate(IRequestPeople people) => _people = people;

    /// <summary>Lets members in.</summary>
    /// <param name="userId">Who asks.</param>
    /// <returns>Who they are, or why not.</returns>
    public RequestResult<RequestPerson> Member(Guid userId) =>
        userId == Guid.Empty || _people.Find(userId) is not { IsDisabled: false } person ? RequestError.NoUser
        : person.IsGuest ? RequestError.Guest
        : person;

    /// <summary>Lets administrators in.</summary>
    /// <param name="userId">Who asks.</param>
    /// <returns>Who they are, or why not.</returns>
    public RequestResult<RequestPerson> Admin(Guid userId)
    {
        var member = Member(userId);
        return member is { Ok: true, Value.IsAdmin: false } ? RequestError.NotAdmin : member;
    }

    /// <summary>Whether user <paramref name="userId"/> still has an account.</summary>
    /// <param name="userId">The user.</param>
    /// <returns>True when they do.</returns>
    public bool Exists(Guid userId) => _people.Find(userId) is not null;
}
