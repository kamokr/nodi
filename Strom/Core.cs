namespace Strom;

/// <summary>A tag of a node, keyed by its name: the tag <c>Entrance</c> has the value <c>Main door</c>.</summary>
public sealed record Tag(string? Value, string? Description = null);

/// <summary>The declarations of Strom itself. They are like those of any module, except for what <see cref="Access"/> computes from roles and accounts.</summary>
public static class Core
{
    /// <summary>The same on every server.</summary>
    public static readonly Uuid RootId = Uuid.Parse("Kc4bQK5MSCtgUjvi7aqpak");

    // ---- permissions ----

    public static readonly Permission ManageAmbits = new("Strom.ManageAmbits");

    /// <summary>Reads roles and accounts, but does not change them.</summary>
    public static readonly Permission SeeAccess = new("Strom.SeeAccess");

    public static readonly Permission ManageRoles = new("Strom.ManageRoles", SeeAccess);
    public static readonly Permission ManageAccounts = new("Strom.ManageAccounts", SeeAccess);
    public static readonly Permission ManageAccess = new("Strom.ManageAccess", ManageRoles, ManageAccounts);

    /// <summary>Reads everything on its nodes (V3), and the audit log about them (Audit's E6). It does nothing else.</summary>
    public static readonly Permission Audit = new("Strom.Audit");

    // ---- properties ----

    public static readonly Property<string> Name = new("Strom.Name") { Required = true, MaxLength = 255, Read = Permission.Anyone };
    public static readonly Map<Tag> Tags = new("Strom.Tags") { Read = Permission.Anyone };

    /// <summary>The nodes on which a role grants its permissions.</summary>
    public static readonly Refs Nodes = new("Strom.Nodes");

    /// <summary>The permissions that a role grants, by name. Each is <c>true</c>.</summary>
    public static readonly Map<bool> Permissions = new("Strom.Permissions") { Choices = [true] };

    public static readonly Property<string> Login = new("Strom.Login") { Required = true };
    /// <summary>A hash of the account's password (Sign-in's L1). Only the server writes it, through actions that run as the server.</summary>
    public static readonly Property<Secret> Password = new("Strom.Password") { Write = Permission.Nobody };
    public static readonly Property<bool> Enabled = new("Strom.Enabled") { Initial = true };
    public static readonly Refs Roles = new("Strom.Roles") { To = () => [Role!] };

    // ---- actions ----

    public static readonly Property<Secret> CurrentPassword = new("Strom.CurrentPassword") { Required = true };
    public static readonly Property<Secret> NewPassword = new("Strom.NewPassword") { Required = true };

    /// <summary>Runs as the server, because no account writes <see cref="Password"/>. A3 still applies to it.</summary>
    public static readonly NodeAction SetPassword = new("Strom.SetPassword", ManageAccounts) { Arguments = [NewPassword], AsServer = true };

    /// <summary>Each account invokes it on itself, with its current password.</summary>
    public static readonly NodeAction ChangePassword = new("Strom.ChangePassword", Permission.Self) { Arguments = [CurrentPassword, NewPassword], AsServer = true };

    // ---- rules ----

    /// <summary>Sign-in converts the login to lower case, so <c>Admin</c> and <c>admin</c> cannot be different accounts.</summary>
    public static readonly Rule LoginWithoutCapitals = new("Strom.LoginWithoutCapitals", "has a login in lower case",
        n => n.Get(Login) is { } login && login != login.ToLowerInvariant() ? 1 : 0);

    public static readonly Rule OwnLogin = new("Strom.OwnLogin", "has a login that no other account has",
        n => n.Where(Login, n.Get(Login)).Count(a => a != n && a.Type == Account));

    /// <summary>V4: no role grants <see cref="Permission.Self"/>, <see cref="Permission.Anyone"/> or <see cref="Permission.Nobody"/>.</summary>
    public static readonly Rule Grantable = new("Strom.Grantable", "lists only permissions that a role can grant",
        n => n.Get(Permissions).Keys.Count(Permission.IsReserved));

    /// <summary>A4.</summary>
    public static readonly Rule HasAdministrator = new("Strom.HasAdministrator", "has an administrator who can sign in",
        n => n.Children.Any(IsAdministrator) ? 0 : 1);

    // ---- types ----

    public static readonly NodeType Root = new("Strom.Root")
    {
        Under = () => [], Manage = ManageAmbits, Properties = [Name with { Initial = "Root" }, Tags], Rules = [HasAdministrator],
    };

    public static readonly NodeType Ambit = new("Strom.Ambit") { Under = () => [Root, Ambit!], Manage = ManageAmbits, Properties = [Name, Tags] };

    public static readonly NodeType Role = new("Strom.Role")
    {
        Under = () => [Root, Ambit], Read = SeeAccess, Manage = ManageRoles, Properties = [Name, Tags, Nodes, Permissions], Rules = [Grantable],
    };

    public static readonly NodeType Account = new("Strom.Account")
    {
        Under = () => [Root, Ambit], Read = SeeAccess, Manage = ManageAccounts, Properties = [Name, Tags, Login, Password, Enabled, Roles],
        Rules = [LoginWithoutCapitals, OwnLogin], Actions = [SetPassword, ChangePassword],
    };

    public static readonly Module Module = new("Strom")
    {
        Permissions = [ManageAmbits, SeeAccess, ManageRoles, ManageAccounts, ManageAccess, Audit], Types = [Root, Ambit, Role, Account],
    };

    private static bool IsAdministrator(Node n) => n.Type == Account && n.Get(Enabled) && n.Has(Password)
        && Access.GrantsOf(n.Reader, n.Id).Any(g => g.Node == RootId && g.Permissions.Contains(Permission.All));
}
