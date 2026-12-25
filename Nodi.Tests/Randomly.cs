using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>What the random tests share: writes of every kind to any node, and what an account sees, as text.</summary>
/// <remarks>Ids are sorted wherever they are picked from, so that a seed gives the same run each time.</remarks>
internal static class Randomly
{
    private static readonly string[] Permissions =
    [
        "*", LiveView.Name, Playback.Name, Ptz.Name, DeviceInfo.Name, Management.Name, Core.ManageAccess.Name, Core.ManageAccounts.Name, Core.ManageRoles.Name,
        Core.SeeAccess.Name, Core.ManageAmbits.Name, "NotLoaded.Permission",
    ];

    /// <returns>Default if there is none.</returns>
    public static T Pick<T>(Random random, IEnumerable<T> items)
    {
        var all = items as IReadOnlyList<T> ?? [.. items];
        return all.Count == 0 ? default! : all[random.Next(all.Count)];
    }

    // ---- writing ----

    /// <summary>One to three writes of any kind, to nodes of the world that <paramref name="from"/> reads: hidden ones, and of other types too.</summary>
    public static void Writes(Random random, Reader from, Scope s)
    {
        for (var n = random.Next(1, 4); n > 0; n--)
            Write(random, from, s);
    }

    private static void Write(Random random, Reader from, Scope s)
    {
        Uuid Any(params NodeType[] types) => Pick(random, types.SelectMany(t => from.World.Having(EveryNode.Type, from.Schema.Find(t)!.TypeJson)));
        var (id, name, host) = (Id($"n{random.Next()}"), $"n{random.Next(1000)}", $"h{random.Next(9)}");
        switch (random.Next(30))
        {
            case 0: s.Create(Recorder, Any(Core.Ambit), v => v.Set(Host, host), id); break;
            case 1 or 2: s.Create(Channel, Any(Recorder), v => v.Set(Core.Name, name), id); break;
            case 3: s.Create(Group, Any(Core.Ambit, Group), v => v.Set(Core.Name, name), id); break;
            case 4:
            {
                var shown = Any(Channel);
                s.Create(Tile, Any(Group), v => v.Set(Core.Name, name).Set(Shown, shown), id);
                break;
            }
            case 5:
            {
                var of = Any(Channel, Bookmark);
                s.Create(Bookmark, Any(Core.Ambit), v => v.Set(Core.Name, name).Set(Of, of), id);
                break;
            }
            case 6: s.Create(Core.Ambit, Any(Core.Ambit, Core.Root), v => v.Set(Core.Name, name), id); break;
            case 7: s.Create(Core.Role, Any(Core.Ambit, Core.Root), v => v.Set(Core.Name, name), id); break;
            case 8: s.Create(Core.Account, Any(Core.Ambit, Core.Root), v => v.Set(Core.Name, name).Set(Core.Login, name), id); break;
            case 9 or 10:
            {
                var (group, channel, other, before) = (Any(Group), Any(Channel), random.Next(3) == 0 ? Any(Channel) : (Uuid?)null, random.Next(2) == 0);
                if (random.Next(4) == 0)
                    s.Remove(group, Channels, channel);
                else
                    s.Put(group, Channels, channel, before ? other : null, before ? null : other);
                break;
            }
            case 11 or 12:
            {
                var (role, node) = (Any(Core.Role), Pick(random, Nodes(from)));
                if (random.Next(3) == 0)
                    s.Remove(role, Core.Nodes, node);
                else
                    s.Put(role, Core.Nodes, node);
                break;
            }
            case 13 or 14:
            {
                var (role, permission) = (Any(Core.Role), Pick(random, Permissions));
                if (random.Next(3) == 0)
                    s.Remove(role, Core.Permissions, permission);
                else
                    s.Put(role, Core.Permissions, permission, true);
                break;
            }
            case 15 or 16:
            {
                var (account, role) = (Any(Core.Account), Any(Core.Role));
                if (random.Next(3) == 0)
                    s.Remove(account, Core.Roles, role);
                else
                    s.Put(account, Core.Roles, role);
                break;
            }
            case 17: s.Set(Any(Core.Account), Core.Enabled, random.Next(3) > 0); break;
            case 18: s.Set(Any(Recorder), Host, host); break;
            case 19: s.Set(Any(Recorder), Port, random.Next(3) == 0 ? random.Next(-1, 3) : 8000); break;
            case 20: s.Set(Any(Recorder, Channel), State, random.Next(2) == 0 ? RecorderState.Online : RecorderState.Offline); break;
            case 21: s.Set(Pick(random, Nodes(from)), Core.Name, name); break;
            case 22: s.Set(Any(Bookmark), Of, Any(Channel, Bookmark)); break;
            case 23: s.Set(Any(Core.Account), Core.Login, random.Next(4) == 0 ? name.ToUpperInvariant() : name); break;
            case 24:
            {
                var recorded = Any(Recorder);
                s.Create(Session, Any(Core.Ambit), v => v.Set(Recorded, recorded), id);
                break;
            }
            case 25:
            {
                var favourite = Any(Channel);
                s.Create(FavouriteList, Any(Core.Account), v => v.Set(Core.Name, name).Put(Favourites, favourite), id);
                break;
            }
            case 26 or 27: s.Delete(Pick(random, Nodes(from))); break;
            case 28: s.Create(Recorder, Any(Core.Ambit), v => v.Set(Host, host), id); break;
            default: s.Create(Core.Ambit, Any(Core.Ambit, Core.Root), v => v.Set(Core.Name, name), id); break;
        }
    }

    /// <summary>All nodes, including hidden ones.</summary>
    public static List<Uuid> Nodes(Reader server) => [.. server.Schema.Types.SelectMany(m => server.World.Having(EveryNode.Type, m.TypeJson)).Order()];

    /// <summary>The nodes that a role can list: all but roles, accounts and the nodes under them (A1).</summary>
    public static List<Uuid> Listable(Reader server) => [.. Nodes(server).Where(id => IsListable(server.Find(id)))];

    public static bool IsListable(Node? node)
    {
        for (var at = node; at is not null; at = at.Parent)
            if (at.Type.Name is "Nodi.Role" or "Nodi.Account")
                return false;
        return node is not null;
    }

    /// <summary>Including disabled ones.</summary>
    public static List<Uuid> Accounts(Reader server) => [.. server.World.Having(EveryNode.Type, server.Schema.Find(Core.Account)!.TypeJson)];

    /// <returns>Null: it is committed.</returns>
    public static async Task<Refused?> Commit(Engine engine, Uuid? account, Action<Scope> work)
    {
        try
        {
            var scope = engine.Begin(account);
            work(scope);
            await scope.CommitAsync();
            return null;
        }
        catch (Refused refused)
        {
            return refused;
        }
    }

    public static async Task<bool> Try(Engine engine, Uuid? account, Action<Scope> work) => await Commit(engine, account, work) is null;

    // ---- what is seen ----

    /// <summary>Everything that a new follower's first message holds: the account's whole view.</summary>
    public static HashSet<string> Fresh(Engine engine, Uuid? account) => [.. engine.Follow(account).Next()!.Facts.Where(f => f.Json is not null).Select(Text)];

    /// <summary>Everything that a copy holds.</summary>
    public static HashSet<string> Facts(Copy copy) => Facts(copy.Read());

    /// <summary>Everything that a copy holds, as read from it.</summary>
    public static HashSet<string> Facts(Reader copy)
        => [.. copy.World.Nodes.SelectMany(n => n.Value.All.Select(f => Text(new Fact(n.Key, f.Property, f.Key.IsNone ? null : f.Key.ToString(), f.Held.ToJson()))))];

    public static string Text(Fact fact) => $"{NameOf(fact.Node)} {fact.Property} {fact.Key} {fact.Json}";

    public static string Difference(IReadOnlySet<string> one, IReadOnlySet<string> other)
        => $"only in the one: {string.Join("; ", one.Except(other).Order().Take(5))}. Only in the other: {string.Join("; ", other.Except(one).Order().Take(5))}";

    public static string Who(Uuid? account) => account is { } id ? NameOf(id) : "the server";

    /// <summary>Everything that is broken now, and how badly, by node, rule or limit, and property.</summary>
    public static Dictionary<string, int> Broken(Engine engine)
        => engine.Broken().ToDictionary(b => $"{(b.Problem.Node is { } node ? NameOf(node) : "")} {b.Problem.Name} {b.Problem.Property}".TrimEnd(), b => b.Broken);

    /// <summary>Every value that a world can be searched by, as its index has it.</summary>
    public static IEnumerable<(string Property, Key Key)> Searches(World world)
        => world.Nodes.SelectMany(n => n.Value.All).Select(f => (f.Property, Key: LookedUpBy(f.Key, f.Held))).Where(s => !s.Key.IsNone).Distinct();

    private static Key LookedUpBy(Key key, Held held) => held switch
    {
        { IsNothing: true } => default,
        _ when !key.IsNone => key,
        { Json: null } => held.Target,
        { IsSecret: true } or { Json: ['{' or '[', ..] } => default,
        _ => held.Json,
    };
}
