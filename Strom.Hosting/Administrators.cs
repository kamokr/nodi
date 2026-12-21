using System.Security.Cryptography;

namespace Strom;

/// <summary>What setting up a server or recovering its administrator returns. The password cannot be read anywhere else (H2).</summary>
public sealed record Administrator(Uuid Account, string Login, string Password)
{
    /// <summary>Without the password, so that logging the record does not log it.</summary>
    public override string ToString() => $"{Login} ({Account})";
}

/// <summary>H2.</summary>
internal static class Administrators
{
    /// <summary>There are 32, so 25 of them have 125 random bits.</summary>
    private const string Characters = "0123456789abcdefghjkmnpqrstvwxyz";

    public static async Task<Administrator> SetUpAsync(RunningServer server, string login, string? password)
    {
        var (name, chosen, hash) = Prepare(login, password);
        var (store, engine) = await server.OpenAsync(create: true).ConfigureAwait(false);
        await using var closing = store.ConfigureAwait(false);
        if (engine.Read().OfType(Core.Account).Any())
            throw new InvalidOperationException("The server has already been set up. If its administrator cannot sign in, recover the administrator instead.");
        var (account, role) = (Uuid.NewRandom(), Uuid.NewRandom());
        await engine.DoAsync(s =>
        {
            s.Create(Core.Role, Core.RootId, v => v.Set(Core.Name, "Administrators").Put(Core.Nodes, Core.RootId).Put(Core.Permissions, Permission.All, true), role);
            s.Create(Core.Account, Core.RootId, v => v.Set(Core.Name, name).Set(Core.Login, name).Set(Core.Password, hash).Put(Core.Roles, role), account);
        }).ConfigureAwait(false);
        return new(account, name, chosen);
    }

    public static async Task<Administrator> RecoverAsync(RunningServer server, string login, string? password)
    {
        var (name, chosen, hash) = Prepare(login, password);
        var (store, engine) = await server.OpenAsync(create: false).ConfigureAwait(false);
        await using var closing = store.ConfigureAwait(false);
        var all = engine.Read().Get(Core.RootId).Children.Where(IsAdministrator).ToList();
        if (all.Find(a => a.Get(Core.Login) == name) is not { } account)
            throw new InvalidOperationException($"No administrator of the server has the login {name}. Its administrators have these logins: {string.Join(", ", all.Select(a => a.Get(Core.Login)))}.");
        await engine.DoAsync(s =>
        {
            s.Set(account.Id, Core.Password, hash);
            s.Set(account.Id, Core.Enabled, true);
        }).ConfigureAwait(false);
        return new(account.Id, name, chosen);
    }

    /// <summary>Before anything is created or changed.</summary>
    /// <exception cref="ArgumentException">There is no login, or the password has fewer than 15 or more than 1024 characters.</exception>
    private static (string Login, string Password, Secret Hash) Prepare(string login, string? password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(login);
        password ??= string.Join('-', RandomNumberGenerator.GetString(Characters, 25).Chunk(5).Select(c => new string(c)));
        return (login.ToLowerInvariant(), password, Passwords.Hash(password));
    }

    /// <summary>As A4 defines it, except that the account may be disabled or have no password.</summary>
    private static bool IsAdministrator(Node node) => node.Type == Core.Account
        && node.Targets(Core.Roles).Any(r => r.Get(Core.Permissions).ContainsKey(Permission.All) && r.Get(Core.Nodes).Contains(Core.RootId));
}
