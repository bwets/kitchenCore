namespace KitchenCore.Shared;

/// <summary>A device that has asked for access, as the admin screen sees it.</summary>
public sealed record DeviceSummary
{
    /// <summary>Short public handle for the device. Never the token itself.</summary>
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required bool Approved { get; init; }

    public bool Admin { get; init; }

    public DateOnly? CreatedAt { get; init; }

    public Dictionary<string, SectionRole> Sections { get; init; } = [];

    /// <summary>Who uses the device (<see cref="DevicePersons"/>); null when nobody said yet.</summary>
    public string? Person { get; init; }
}

/// <summary>Who the caller is, from the client's point of view.</summary>
public sealed record Identity
{
    public static Identity Anonymous { get; } = new() { Name = string.Empty, Known = false, Approved = false };

    public required string Name { get; init; }

    /// <summary>The device has registered, whether or not it has been approved.</summary>
    public required bool Known { get; init; }

    /// <summary>Approved for at least one section.</summary>
    public required bool Approved { get; init; }

    public bool Admin { get; init; }

    public Dictionary<string, SectionRole> Sections { get; init; } = [];

    /// <summary>
    /// Who uses the device: a configured person's key ("G"),
    /// <see cref="DevicePersons.Anonymous"/> for a shared device, or null while
    /// nobody has said. The votes page votes as this person.
    /// </summary>
    public string? Person { get; init; }

    public SectionRole RoleFor(Section section) =>
        Sections.GetValueOrDefault(section.ToString().ToLowerInvariant(), SectionRole.None);

    public bool CanEdit(Section section) => RoleFor(section) >= SectionRole.Editor;

    public bool CanRequest(Section section) => RoleFor(section) >= SectionRole.Requestor;

    public bool CanView(Section section) => RoleFor(section) >= SectionRole.Viewer;
}

/// <summary>Body of the access request: a name to show the admin.</summary>
public sealed record AccessRequest
{
    public required string Name { get; init; }

    /// <summary>
    /// The one-time code from config. Presenting it makes this device an admin,
    /// which is the only way the first admin can come into existence.
    /// </summary>
    public string? BootstrapCode { get; init; }
}

/// <summary>Answer to an access request: the token to keep on the device.</summary>
public sealed record AccessGranted
{
    public required string Token { get; init; }

    public required Identity Identity { get; init; }
}

/// <summary>Admin change to one device's access.</summary>
public sealed record DeviceUpdate
{
    public bool? Approved { get; init; }

    public bool? Admin { get; init; }

    public Dictionary<string, SectionRole>? Sections { get; init; }

    /// <summary>
    /// Who uses the device: a configured person's key or
    /// <see cref="DevicePersons.Anonymous"/>; an empty string clears it; null
    /// leaves it as it is.
    /// </summary>
    public string? Person { get; init; }
}

/// <summary>Body of PUT /api/auth/me/person: a device saying, once, who uses it.</summary>
public sealed record DevicePersonClaim
{
    /// <summary>A configured person's key or <see cref="DevicePersons.Anonymous"/>.</summary>
    public required string Person { get; init; }
}

/// <summary>
/// The person a device is tied to. A configured person's key means the device
/// is that person's (their phone); <see cref="Anonymous"/> means a shared device
/// whose votes page lets whoever holds it say who is voting, Anonymous first.
/// Nothing set is a third state: the votes page asks, once.
///
/// A device may set its own person only while it has none
/// (PUT /api/auth/me/person); after that only an admin changes it (the Admin
/// page), so a child cannot switch their phone to a sibling and remove the
/// sibling's votes.
/// </summary>
public static class DevicePersons
{
    public const string Anonymous = "anonymous";

    public static bool IsAnonymous(string? person) =>
        string.Equals(person?.Trim(), Anonymous, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The canonical form of a device person: a configured key as config spells it,
    /// <see cref="Anonymous"/>, or null for nothing set (null, blank). False for
    /// anything else.
    /// </summary>
    public static bool TryNormalize(IEnumerable<PersonDefinition> people, string? person, out string? normalized)
    {
        normalized = null;

        if (string.IsNullOrWhiteSpace(person))
        {
            return true;
        }

        if (IsAnonymous(person))
        {
            normalized = Anonymous;
            return true;
        }

        normalized = people.FirstOrDefault(p => string.Equals(p.Key, person.Trim(), StringComparison.OrdinalIgnoreCase))?.Key;
        return normalized is not null;
    }
}
