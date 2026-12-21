namespace Strom;

/// <summary>A tag of a node, keyed by its name: the tag <c>Entrance</c> has the value <c>Main door</c>.</summary>
public sealed record Tag(string? Value, string? Description = null);

/// <summary>The declarations of Strom itself. They are like those of any module, except for what <see cref="Access"/> computes from roles and accounts.</summary>
public static class Core
{
    /// <summary>The same on every server.</summary>
    public static readonly Uuid RootId = Uuid.Parse("Kc4bQK5MSCtgUjvi7aqpak");

    // ---- permissions ----

    /// <summary>Creates, changes and deletes ambits, and changes the root.</summary>
    public static readonly Permission ManageAmbits = new("Strom.ManageAmbits");

    /// <summary>Reads roles and accounts, but does not change them.</summary>
    public static readonly Permission SeeAccess = new("Strom.SeeAccess");

    /// <summary>Creates, changes and deletes roles. Whoever holds it also holds <see cref="SeeAccess"/>.</summary>
    public static readonly Permission ManageRoles = new("Strom.ManageRoles", SeeAccess);
    /// <summary>Creates, changes and deletes accounts, and sets their passwords. Whoever holds it also holds <see cref="SeeAccess"/>.</summary>
    public static readonly Permission ManageAccounts = new("Strom.ManageAccounts", SeeAccess);
    /// <summary><see cref="ManageRoles"/> and <see cref="ManageAccounts"/> together.</summary>
    public static readonly Permission ManageAccess = new("Strom.ManageAccess", ManageRoles, ManageAccounts);

    /// <summary>Reads everything on its nodes (V3), and the audit log about them (Audit's E6). It does nothing else.</summary>
    public static readonly Permission Audit = new("Strom.Audit");

    // ---- properties ----

    /// <summary>The name of a node, which everyone who sees the node reads.</summary>
    public static readonly Property<string> Name = new("Strom.Name") { Required = true, MaxLength = 255, Read = Permission.Anyone };
    /// <summary>The tags of a node, by their names, which everyone who sees the node reads.</summary>
    public static readonly Map<Tag> Tags = new("Strom.Tags") { Read = Permission.Anyone };

    /// <summary>The nodes on which a role grants its permissions.</summary>
    public static readonly Refs Nodes = new("Strom.Nodes");

    /// <summary>The permissions that a role grants, by name. Each is <c>true</c>.</summary>
    public static readonly Map<bool> Permissions = new("Strom.Permissions") { Choices = [true] };

    /// <summary>What the account signs in with: in lower case, and no other account has it.</summary>
    public static readonly Property<string> Login = new("Strom.Login") { Required = true };
    /// <summary>A hash of the account's password (Sign-in's L1). Only the server writes it, through actions that run as the server.</summary>
    public static readonly Property<Secret> Password = new("Strom.Password") { Write = Permission.Nobody };
    /// <summary>A disabled account cannot sign in, and holds no permissions.</summary>
    public static readonly Property<bool> Enabled = new("Strom.Enabled") { Initial = true };
    /// <summary>The roles whose permissions the account holds (A1).</summary>
    public static readonly Refs Roles = new("Strom.Roles") { To = () => [Role!] };

    // ---- actions ----

    /// <summary>The argument of <see cref="ChangePassword"/> that shows who invokes it.</summary>
    public static readonly Property<Secret> CurrentPassword = new("Strom.CurrentPassword") { Required = true };
    /// <summary>The argument of <see cref="SetPassword"/> and <see cref="ChangePassword"/>: 15 to 1024 characters (Sign-in's L1).</summary>
    public static readonly Property<Secret> NewPassword = new("Strom.NewPassword") { Required = true };

    /// <summary>Runs as the server, because no account writes <see cref="Password"/>. A3 still applies to it.</summary>
    public static readonly NodeAction SetPassword = new("Strom.SetPassword", ManageAccounts) { Arguments = [NewPassword], AsServer = true };

    /// <summary>Each account invokes it on itself, with its current password.</summary>
    public static readonly NodeAction ChangePassword = new("Strom.ChangePassword", Permission.Self) { Arguments = [CurrentPassword, NewPassword], AsServer = true };

    // ---- rules ----

    /// <summary>Sign-in converts the login to lower case, so <c>Admin</c> and <c>admin</c> cannot be different accounts.</summary>
    public static readonly Rule LoginWithoutCapitals = new("Strom.LoginWithoutCapitals", "has a login in lower case",
        n => n.Get(Login) is { } login && login != login.ToLowerInvariant() ? 1 : 0);

    /// <summary>No two accounts have the same login.</summary>
    public static readonly Rule OwnLogin = new("Strom.OwnLogin", "has a login that no other account has",
        n => n.Where(Login, n.Get(Login)).Count(a => a != n && a.Type == Account));

    /// <summary>V4: no role grants <see cref="Permission.Self"/>, <see cref="Permission.Anyone"/> or <see cref="Permission.Nobody"/>.</summary>
    public static readonly Rule Grantable = new("Strom.Grantable", "lists only permissions that a role can grant",
        n => n.Get(Permissions).Keys.Count(Permission.IsReserved));

    /// <summary>A4.</summary>
    public static readonly Rule HasAdministrator = new("Strom.HasAdministrator", "has an administrator who can sign in",
        n => n.Children.Any(IsAdministrator) ? 0 : 1);

    // ---- types ----

    /// <summary>The root of the tree, whose id is <see cref="RootId"/>. It always has an administrator who can sign in (A4).</summary>
    public static readonly NodeType Root = new("Strom.Root")
    {
        Under = () => [], Manage = ManageAmbits, Properties = [Name with { Initial = "Root" }, Tags], Rules = [HasAdministrator],
    };

    /// <summary>The extent of an authority, such as a region, a site, a customer or a department. It contains roles, accounts, other ambits, and the nodes of modules.</summary>
    public static readonly NodeType Ambit = new("Strom.Ambit") { Under = () => [Root, Ambit!], Manage = ManageAmbits, Properties = [Name, Tags] };

    /// <summary>Grants its permissions on its nodes and on everything under them, to the accounts that list it (A1), but never beyond the node that it is under (A2).</summary>
    public static readonly NodeType Role = new("Strom.Role")
    {
        Under = () => [Root, Ambit], Read = SeeAccess, Manage = ManageRoles, Properties = [Name, Tags, Nodes, Permissions], Rules = [Grantable],
    };

    /// <summary>Someone or something that signs in. It holds the permissions of its roles, and <see cref="Permission.Self"/> on itself and on everything under it.</summary>
    public static readonly NodeType Account = new("Strom.Account")
    {
        Under = () => [Root, Ambit], Read = SeeAccess, Manage = ManageAccounts, Properties = [Name, Tags, Login, Password, Enabled, Roles],
        Rules = [LoginWithoutCapitals, OwnLogin], Actions = [SetPassword, ChangePassword],
    };

    /// <summary>Strom's own module, which every server loads.</summary>
    public static readonly Module Module = new("Strom")
    {
        Permissions = [ManageAmbits, SeeAccess, ManageRoles, ManageAccounts, ManageAccess, Audit], Types = [Root, Ambit, Role, Account],
    };

    private static bool IsAdministrator(Node n) => n.Type == Account && n.Get(Enabled) && n.Has(Password)
        && Access.GrantsOf(n.Reader, n.Id).Any(g => g.Node == RootId && g.Permissions.Contains(Permission.All));
}
