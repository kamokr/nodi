namespace Strom;

/// <summary>A tag of a node, by its name: <c>Entrance</c> is <c>Main door</c>.</summary>
public sealed record Tag(string? Value, string? Description = null);

/// <summary>What Strom itself declares. It is like what any module declares, but for what <see cref="Access"/> computes from roles and accounts.</summary>
public static class Core
{
    /// <summary>The same on every server.</summary>
    public static readonly Uuid RootId = Uuid.Parse("Kc4bQK5MSCtgUjvi7aqpak");

    // ---- permissions ----

    public static readonly Permission ManageAmbits = new("Strom.ManageAmbits");

    /// <summary>Roles and accounts, without changing them.</summary>
    public static readonly Permission SeeAccess = new("Strom.SeeAccess");

    public static readonly Permission ManageRoles = new("Strom.ManageRoles", SeeAccess);
    public static readonly Permission ManageAccounts = new("Strom.ManageAccounts", SeeAccess);
    public static readonly Permission ManageAccess = new("Strom.ManageAccess", ManageRoles, ManageAccounts);

    // ---- properties ----

    public static readonly Property<string> Name = new("Strom.Name") { Required = true, MaxLength = 255, Read = Permission.Anyone };
    public static readonly Map<Tag> Tags = new("Strom.Tags") { Read = Permission.Anyone };

    /// <summary>The nodes on which a role grants its permissions.</summary>
    public static readonly Refs Nodes = new("Strom.Nodes");

    /// <summary>The permissions that a role grants, by name. Each is <c>true</c>.</summary>
    public static readonly Map<bool> Permissions = new("Strom.Permissions") { Choices = [true] };

    public static readonly Property<string> Login = new("Strom.Login") { Required = true };
    /// <summary>A hash of the account's password (sign-in's L1), which the server writes, and actions as the server.</summary>
    public static readonly Property<Secret> Password = new("Strom.Password") { Write = Permission.Nobody };
    public static readonly Property<bool> Enabled = new("Strom.Enabled") { Initial = true };
    public static readonly Refs Roles = new("Strom.Roles") { To = () => [Role!] };

    // ---- actions ----

    public static readonly Property<Secret> CurrentPassword = new("Strom.CurrentPassword") { Required = true };
    public static readonly Property<Secret> NewPassword = new("Strom.NewPassword") { Required = true };

    /// <summary>As the server, since no account writes <see cref="Password"/>. A3 binds it.</summary>
    public static readonly NodeAction SetPassword = new("Strom.SetPassword", ManageAccounts) { Arguments = [NewPassword], AsServer = true };

    /// <summary>Everyone's own, given the current password.</summary>
    public static readonly NodeAction ChangePassword = new("Strom.ChangePassword", Permission.Self) { Arguments = [CurrentPassword, NewPassword], AsServer = true };

    // ---- rules ----

    /// <summary>Sign-in ignores capitals, so <c>Admin</c> must not be another account than <c>admin</c>.</summary>
    public static readonly Rule LoginWithoutCapitals = new("Strom.LoginWithoutCapitals", "has a login without capitals",
        n => n.Get(Login) is { } login && login != login.ToLowerInvariant() ? 1 : 0);

    public static readonly Rule OwnLogin = new("Strom.OwnLogin", "has a login that no other account has",
        n => n.Where(Login, n.Get(Login)).Count(a => a != n && a.Type == Account));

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
        Under = () => [Root, Ambit], Read = SeeAccess, Manage = ManageRoles, Properties = [Name, Tags, Nodes, Permissions],
    };

    public static readonly NodeType Account = new("Strom.Account")
    {
        Under = () => [Root, Ambit], Read = SeeAccess, Manage = ManageAccounts, Properties = [Name, Tags, Login, Password, Enabled, Roles],
        Rules = [LoginWithoutCapitals, OwnLogin], Actions = [SetPassword, ChangePassword],
    };

    public static readonly Module Module = new("Strom")
    {
        Permissions = [ManageAmbits, SeeAccess, ManageRoles, ManageAccounts, ManageAccess], Types = [Root, Ambit, Role, Account],
    };

    private static bool IsAdministrator(Node n) => n.Type == Account && n.Get(Enabled) && n.Has(Password)
        && Access.GrantsOf(n.Reader, n.Id).Any(g => g.Node == RootId && g.Permissions.Contains(Permission.All));
}
