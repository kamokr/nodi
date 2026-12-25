using Nodi.GuiConsole;
using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>What a role grants, as a tree: where each permission is, which are shown as granted, and what is written when the user ticks them.</summary>
[TestClass]
public sealed class PermissionTreeTests
{
    private static PermissionTree TreeOf(Schema schema, params string[] listed) => new(GuiConsole.Description.Of(schema).Permissions, listed);

    /// <summary>The names in the tree, each below and to the right of the one that implies it.</summary>
    private static string Outline(PermissionItem item, int level = 0) => string.Join("\n", item.Children.Select(c => Outline(c, level + 1)).Prepend(new string(' ', 2 * level) + item.Name));

    private static IEnumerable<PermissionItem> All(PermissionItem item) => item.Children.SelectMany(All).Prepend(item);

    private static MapField PermissionsOf(EditSession session) => (MapField)session.FieldOf("Nodi.Permissions")!;

    private static string Listed(Reader reader, Uuid role) => string.Join(" ", reader.Get(role).Get(Core.Permissions).Keys.Order(StringComparer.Ordinal));

    [TestMethod]
    public async Task Each_permission_is_below_every_one_that_implies_it()
    {
        var test = await TestServer.StartAsync();

        Assert.AreEqual("""
            *
              Nodi.ManageAmbits
              Nodi.ManageAccess
                Nodi.ManageRoles
                  Nodi.SeeAccess
                Nodi.ManageAccounts
                  Nodi.SeeAccess
              Nodi.Audit
              Cctv.Management
                Cctv.LiveView
                Cctv.Playback
                Cctv.Ptz
                Cctv.DeviceInfo
            """.ReplaceLineEndings("\n"), Outline(TreeOf(test.Engine.Schema).Root));
    }

    [TestMethod]
    public async Task A_listed_name_that_the_description_does_not_have_is_shown_after_the_others()
    {
        var test = await TestServer.StartAsync();

        var root = TreeOf(test.Engine.Schema, "Old.Two", "*", "Cctv.LiveView", "Old.One").Root;

        Assert.AreEqual("Cctv.Management Old.One Old.Two", string.Join(" ", root.Children.TakeLast(3).Select(c => c.Name)));
        Assert.AreEqual(1, All(root).Count(i => i.Name == "*"));
        Assert.AreEqual(1, All(root).Count(i => i.Name == "Cctv.LiveView"));
    }

    [TestMethod]
    public async Task What_is_shown_as_granted_is_what_the_kernel_grants()
    {
        var test = await TestServer.StartAsync();
        var random = new Random(11);
        string[] names = [.. test.Engine.Schema.Modules.SelectMany(m => m.Permissions).Select(p => p.Name), "Old.One"];
        var (granted, not) = (0, 0);
        for (var round = 0; round < 100; round++)
        {
            string[] listed = [.. names.Append("*").Where(_ => random.Next(6) == 0)];
            var role = Uuid.NewRandom();
            await test.Do(null, s => s.Create(Core.Role, Core.RootId, v =>
            {
                v.Set(Core.Name, $"Role {round}").Put(Core.Nodes, Core.RootId);
                foreach (var name in listed)
                    v.Put(Core.Permissions, name, true);
            }, role));
            var held = new HeldPermissions(Access.GrantsOf(test.Read(), role).SelectMany(g => g.Permissions).ToHashSet());
            var tree = TreeOf(test.Engine.Schema, listed);
            var set = listed.ToHashSet();

            foreach (var item in All(tree.Root).Where(i => i.Name != "*" && names.Contains(i.Name)))
            {
                var shown = set.Contains(item.Name) || tree.GrantedWith(item.Name, set).Count > 0;
                Assert.AreEqual(held.Holds(item.Name), shown, $"{item.Name} of a role that lists {string.Join(" ", listed)}");
                _ = shown ? granted++ : not++;
            }
        }
        Assert.IsGreaterThan(200, granted);
        Assert.IsGreaterThan(200, not);
    }

    [TestMethod]
    public async Task A_granted_permission_names_the_listed_ones_that_it_is_granted_with()
    {
        var test = await TestServer.StartAsync();
        var tree = TreeOf(test.Engine.Schema);
        string With(string name, params string[] listed) => string.Join(", ", tree.GrantedWith(name, listed.ToHashSet()));

        Assert.AreEqual("Manage roles, Manage accounts", With("Nodi.SeeAccess", "Nodi.ManageAccounts", "Nodi.ManageRoles", "Cctv.Management"));
        Assert.AreEqual("Manage access", With("Nodi.SeeAccess", "Nodi.ManageAccess"), "also those that it implies through another");
        Assert.AreEqual("", With("Nodi.SeeAccess", "Nodi.SeeAccess"), "listed itself, so the user can clear it");
        Assert.AreEqual(Strings.AllPermissions, With("Cctv.LiveView", "*", "Cctv.Management"));
        Assert.AreEqual("", With("*", "*"));
        Assert.AreEqual("", With("Cctv.Management", "Cctv.LiveView", "Cctv.Playback", "Cctv.Ptz", "Cctv.DeviceInfo"), "everything below it does not grant it");
        Assert.AreEqual("", With("*", [.. All(tree.Root).Select(i => i.Name).Where(n => n != "*")]));
    }

    [TestMethod]
    public async Task Ticking_a_permission_writes_it_alone()
    {
        await using var c = await Connected.StartAsync(await TestServer.StartAsync(), "boss");
        var session = new EditSession(c.Copy, Id("operator"));
        var permissions = PermissionsOf(session);

        permissions.Hold("Cctv.Management", true);
        permissions.Hold("Cctv.Management", true);
        Assert.IsNull(session.Error);
        await c.Connection.WriteAsync(session.WriteTo);
        Assert.AreEqual("Cctv.LiveView Cctv.Management", Listed(c.Test.Read(), Id("operator")), "not what it implies, and what the role listed before stays");

        session = new EditSession(c.Copy, Id("operator"));
        permissions = PermissionsOf(session);
        permissions.Hold("Cctv.Management", false);
        permissions.Hold("Cctv.Ptz", false);
        await c.Connection.WriteAsync(session.WriteTo);
        Assert.AreEqual("Cctv.LiveView", Listed(c.Test.Read(), Id("operator")));

        permissions = PermissionsOf(new EditSession(c.Copy, Id("operator")));
        permissions.Hold("Cctv.LiveView", false);
        Assert.IsTrue(permissions.IsDirty);
        permissions.Hold("Cctv.LiveView", true);
        Assert.IsFalse(permissions.IsDirty, "back to what the user saw");
    }

    [TestMethod]
    public async Task A_row_has_the_keys_of_a_map_in_the_order_of_its_text()
    {
        await using var c = await Connected.StartAsync(await TestServer.StartAsync(), "boss");

        var row = NodeDetails.Of(c.Copy, Id("manager"))!.Properties.Single(r => r.Property.Name == "Nodi.Permissions");

        Assert.AreEqual("Cctv.LiveView Nodi.ManageAccess", string.Join(" ", row.Keys));
        Assert.AreEqual("Cctv.LiveView: Yes\nNodi.ManageAccess: Yes", row.Text);
    }
}
