
namespace ScimBridge.Connectors.Ocis;

internal static class OcisMapper
{
    public static ScimUser ToScim(OcisUser u)
    {
        var user = new ScimUser
        {
            Id = u.Id,
            UserName = u.OnPremisesSamAccountName ?? "",
            ExternalId = NullIfEmpty(u.ExternalId),
            DisplayName = u.DisplayName,
            Active = u.AccountEnabled ?? true,
            Groups = u.MemberOf?.Select(g => new ScimReference { Value = g.Id, Display = g.DisplayName, Type = "direct" }).ToList(),
        };
        if (!string.IsNullOrEmpty(u.GivenName) || !string.IsNullOrEmpty(u.Surname))
        {
            user.Name = new ScimName { GivenName = NullIfEmpty(u.GivenName), FamilyName = NullIfEmpty(u.Surname) };
        }
        if (!string.IsNullOrEmpty(u.Mail))
        {
            user.Emails = [new ScimMultiValued { Value = u.Mail, Type = "work", Primary = true }];
        }
        return user;
    }

    public static ScimGroup ToScim(OcisGroup g, bool includeMembers) => new()
    {
        Id = g.Id,
        DisplayName = g.DisplayName ?? "",
        Members = includeMembers
            ? (g.Members ?? []).Select(m => new ScimReference { Value = m.Id, Display = m.DisplayName, Type = "User" }).ToList()
            : null,
    };

    public static OcisUser ToOcisCreate(ScimUser user, OcisOptions options) => new()
    {
        OnPremisesSamAccountName = user.UserName,
        DisplayName = DisplayNameFor(user),
        Mail = NullIfEmpty(user.PrimaryEmail),
        GivenName = NullIfEmpty(user.Name?.GivenName),
        Surname = NullIfEmpty(user.Name?.FamilyName),
        ExternalId = options.WriteExternalId ? NullIfEmpty(user.ExternalId) : null,
    };

    /// <summary>Only the attributes that changed, or null when nothing oCIS stores changed.</summary>
    public static OcisUser? ToOcisChanges(ScimUser current, ScimUser desired)
    {
        var changes = new OcisUser();
        var any = false;

        if (!string.IsNullOrEmpty(desired.UserName) && desired.UserName != current.UserName)
        {
            changes.OnPremisesSamAccountName = desired.UserName;
            any = true;
        }

        var displayName = DisplayNameFor(desired);
        if (displayName != current.DisplayName)
        {
            changes.DisplayName = displayName;
            any = true;
        }

        // oCIS ignores empty strings on update, so cleared values stay as they were.
        if (Changed(current.PrimaryEmail, desired.PrimaryEmail, out var mail)) { changes.Mail = mail; any = true; }
        if (Changed(current.Name?.GivenName, desired.Name?.GivenName, out var given)) { changes.GivenName = given; any = true; }
        if (Changed(current.Name?.FamilyName, desired.Name?.FamilyName, out var family)) { changes.Surname = family; any = true; }

        if (desired.Active is { } active && active != (current.Active ?? true))
        {
            changes.AccountEnabled = active;
            any = true;
        }

        // externalId is not sent: oCIS only sets it on create and ignores it on update.
        return any ? changes : null;
    }

    private static string DisplayNameFor(ScimUser user)
    {
        if (!string.IsNullOrWhiteSpace(user.DisplayName)) return user.DisplayName;
        var composed = string.Join(' ', new[] { user.Name?.GivenName, user.Name?.FamilyName }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (composed.Length > 0) return composed;
        return user.Name?.Formatted is { Length: > 0 } f ? f : user.UserName;
    }

    private static bool Changed(string? current, string? desired, out string? value)
    {
        value = NullIfEmpty(desired);
        return value is not null && value != current;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
