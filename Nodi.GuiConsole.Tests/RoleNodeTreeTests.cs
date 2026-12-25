using System.Globalization;
using Nodi.GuiConsole;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>The nodes on which a role grants its permissions, as a tree: which nodes it has, which are shown as granted, how it follows the copy, and what is written when the user ticks them.</summary>
[TestClass]
public sealed class RoleNodeTreeTests
{
    private static RefsField NodesOf(Reader copy, string role)
        => (RefsField)Field.For(copy, copy.Get(Id(role)), GuiConsole.Description.Of(copy.Schema).FindType("Nodi.Role")!.FindProperty("Nodi.Nodes")!);

    private static (RoleNodeTree Tree, RefsField Field) TreeOf(Reader copy, string role)
    {
        var field = NodesOf(copy, role);
        return (new RoleNodeTree(copy, copy.Get(Id(role)).Parent!.Id, field), field);
    }

    /// <summary>A line for each row: [x] is granted, [-] is granted only below, and (x) is granted with a node above, so that the user cannot clear it.</summary>
    private static string Outline(RoleNodeTree tree) => string.Join("\n", tree.Rows.Select(r =>
    {
        var mark = r.State.Granted switch { true => "x", null => "-", false => " " };
        return $"{new string(' ', 2 * r.State.Level)}{(r.State.GrantedWith.Length > 0 ? $"({mark})" : $"[{mark}]")} {NameOf(r.Id)}{(r.State.HasChildren && !r.State.IsExpanded ? " +" : "")}{(r.State.Note is null ? "" : " !")}";
    }));

    private static RoleNodeState StateOf(RoleNodeTree tree, string node) => tree.Rows.Single(r => r.Id == Id(node)).State;

    private static string Listed(Reader reader, string role) => Names(reader.Get(Id(role)).Get(Core.Nodes));

    private static void AssertOutline(string expected, RoleNodeTree tree) => AssertOutline(expected, Outline(tree));
    private static void AssertOutline(string expected, string outline) => Assert.AreEqual(expected.ReplaceLineEndings("\n"), outline);

    [TestMethod]
    public async Task At_the_top_is_the_node_that_the_role_is_under_and_what_it_lists_is_in_view()
    {
        var test = await TestServer.StartAsync();

        AssertOutline("""
            [-] north
              [-] A
                [-] ra
                  [x] a1
                  [ ] a2
                [ ] ga
              [ ] B +
            """, TreeOf(test.Read(), "guard").Tree);
        Assert.AreEqual("[x] root", Outline(TreeOf(test.Read(), "super").Tree).Split('\n')[0]);
    }

    [TestMethod]
    public async Task What_is_under_a_listed_node_is_granted_with_it()
    {
        var test = await TestServer.StartAsync();
        var (tree, field) = TreeOf(test.Read(), "guard");
        tree.Toggle(Id("B"));

        tree.Tick(Id("north"), true);
        Assert.IsTrue(StateOf(tree, "north").Granted);
        Assert.AreEqual("", StateOf(tree, "north").GrantedWith);
        Assert.AreEqual((true, "Region North"), (StateOf(tree, "rb").Granted, StateOf(tree, "rb").GrantedWith));
        Assert.AreEqual("a1 north", Names(field.Items.Select(i => i.Id)), "what the role listed before stays");

        tree.Tick(Id("A"), true);
        Assert.AreEqual("Region North, Site A", StateOf(tree, "a1").GrantedWith);

        tree.Tick(Id("north"), false);
        Assert.IsNull(StateOf(tree, "north").Granted);
        Assert.IsFalse(StateOf(tree, "rb").Granted);
        tree.Tick(Id("A"), false);
        Assert.AreEqual((true, ""), (StateOf(tree, "a1").Granted, StateOf(tree, "a1").GrantedWith));
    }

    [TestMethod]
    public async Task Everything_under_a_node_does_not_grant_the_node()
    {
        var test = await TestServer.StartAsync();
        var (tree, _) = TreeOf(test.Read(), "guard");

        tree.Tick(Id("a2"), true);

        Assert.IsNull(StateOf(tree, "ra").Granted, "a channel that is added later would not be granted");
    }

    [TestMethod]
    public async Task Listed_nodes_that_the_role_is_not_above_are_after_the_tree()
    {
        var test = await TestServer.StartAsync();
        await test.Do(null, s =>
        {
            s.Put(Id("operator"), Core.Nodes, Id("rb"));
            s.Put(Id("operator"), Core.Nodes, Id("north"));
            s.Remove(Id("operator"), Core.Nodes, Id("A"));
        });
        var (tree, field) = TreeOf(test.Read(), "operator");

        Assert.AreEqual("(x) A", Outline(tree).Split('\n')[0], "a grant above the node that the role is under counts as one on it (A2)");
        Assert.AreEqual("Region North", StateOf(tree, "A").GrantedWith);
        Assert.AreEqual("[x] rb !|[x] north !", string.Join("|", Outline(tree).Split('\n').TakeLast(2)));
        Assert.AreEqual(string.Format(CultureInfo.CurrentCulture, Strings.RoleNodeOutside, "Site A"), StateOf(tree, "rb").Note);
        Assert.AreEqual(string.Format(CultureInfo.CurrentCulture, Strings.RoleNodeAbove, "Site A"), StateOf(tree, "north").Note);

        tree.Tick(Id("north"), false);
        Assert.AreEqual("[ ] A", Outline(tree).Split('\n')[0]);
        Assert.IsFalse(StateOf(tree, "north").Granted, "it stays, so that the user can tick it again");
        Assert.AreEqual("rb", Names(field.Items.Select(i => i.Id)));
        tree.Tick(Id("north"), true);
        Assert.IsFalse(field.IsDirty);
    }

    [TestMethod]
    public async Task Roles_accounts_and_nodes_under_them_are_not_in_the_tree_but_those_that_a_role_lists_already_are_after_it()
    {
        var old = await TestServer.StartAsync();
        await old.Do(null, s =>
        {
            s.Create(Cctv.FavouriteList, Id("olga"), v => v.Set(Core.Name, "Mine"), Id("mine"));
            s.Create(Core.Ambit, Id("north"), v => v.Set(Core.Name, "Office"), Id("office"));
            AddAccount(s, "office", "staff", "sue", ["office"], Cctv.LiveView.Name);
        });
        foreach (var node in new[] { "olga", "mine" })
            old.Store.Keep(new Fact(Id("guard"), Core.Nodes.Name, Id(node).ToString(), "\"z\""));   // as a version without the rule stored it
        var (tree, field) = TreeOf((await old.RestartAsync()).Read(), "guard");

        AssertOutline("""
            [-] north
              [ ] office
              [-] A
                [-] ra
                  [x] a1
                  [ ] a2
                [ ] ga
              [ ] B +
            """, string.Join("\n", Outline(tree).Split('\n').SkipLast(2)));
        foreach (var node in new[] { "olga", "mine" })
        {
            Assert.AreEqual((true, Strings.RoleNodeNotListed), (StateOf(tree, node).Granted, StateOf(tree, node).Note));
            tree.Tick(Id(node), false);
            Assert.IsFalse(StateOf(tree, node).Granted, "it stays, so that the user can tick it again");
        }
        Assert.AreEqual("a1", Names(field.Items.Select(i => i.Id)));
        foreach (var node in new[] { "olga", "mine" })
            tree.Tick(Id(node), true);
        Assert.IsFalse(field.IsDirty);
        foreach (var node in new[] { "tom", "guard", "sue" })
            Assert.IsNull(tree.Add(Id(node)), $"a role cannot list {node}");
    }

    [TestMethod]
    public async Task What_is_shown_as_granted_is_what_the_kernel_grants()
    {
        var test = await TestServer.StartAsync();
        var random = new Random(13);
        string[] places = ["root", "north", "A", "B"];
        var (granted, below, not) = (0, 0, 0);
        for (var round = 0; round < 60; round++)
        {
            var before = test.Read();
            var nodes = Randomly.Nodes(before);
            var (role, place) = ($"role {round}", places[round % places.Length]);
            var listed = Enumerable.Range(0, random.Next(4)).Select(_ => Randomly.Pick(random, Randomly.Listable(before))).Distinct().ToList();
            await test.Do(null, s => AddRole(s, place, role, [.. listed.Select(NameOf)], Cctv.LiveView.Name));
            var server = test.Read();
            var access = new Access(server, Id(role));
            var (tree, _) = TreeOf(server, role);
            while (tree.Rows.FirstOrDefault(r => r.State is { HasChildren: true, IsExpanded: false }) is { } collapsed)
                tree.Toggle(collapsed.Id);
            bool Holds(Uuid id) => access.On(server.World, id).Holds(Cctv.LiveView.Name);
            var held = nodes.Where(Holds).ToList();

            foreach (var row in tree.Rows.Where(r => r.State.Note is null))
            {
                bool? expected = Holds(row.Id) ? true : held.Any(h => RoleNodeTree.Contains(row.Id, server.Find(h))) ? null : false;
                Assert.AreEqual(expected, row.State.Granted, $"{NameOf(row.Id)} of a role under {place} that lists {Names(listed)}");
                _ = expected switch { true => granted++, null => below++, false => not++ };
            }
            Assert.IsEmpty(held.Where(id => Randomly.IsListable(server.Find(id))).Except(tree.Rows.Where(r => r.State.Note is null).Select(r => r.Id)), "the tree has every node that the role reaches and can list");
            Assert.IsTrue(tree.Rows.All(r => Randomly.IsListable(server.Find(r.Id))));
            await test.Do(null, s => s.Delete(Id(role)));
        }
        Assert.IsGreaterThan(100, granted);
        Assert.IsGreaterThan(20, below);
        Assert.IsGreaterThan(100, not);
    }

    [TestMethod]
    public async Task A_tree_follows_the_copy_and_what_the_user_edits()
    {
        var random = new Random(17);
        var (compared, edited) = (0, 0);
        for (var world = 0; world < 3; world++)
        {
            var test = await TestServer.StartAsync();
            var (follower, copy) = (test.Follow("boss"), test.NewCopy());
            copy.Apply(follower.Next()!);
            var nodes = new NodeTree(copy.Read());
            (Uuid Role, Uuid Place, EditSession Session, RoleNodeTree Tree)? open = null;
            for (var step = 0; step < 80; step++)
            {
                await Randomly.Try(test.Engine, null, s => Randomly.Writes(random, test.Read(), s));
                List<Change> changes = [];
                while (follower.Next() is { } change)
                {
                    copy.Apply(change);
                    changes.Add(change);
                }
                var now = copy.Read();
                var touched = nodes.Update(now, changes, newCopy: false);
                if (now.Find(Core.RootId) is null)
                    break;   // the account is disabled or has lost its role
                if (open is { } old)
                {
                    old.Tree.Update(now, touched);
                    old.Session.Refresh(now);
                    if (old.Session.IsGone || random.Next(12) == 0)
                        open = null;
                }
                if (open is null && Randomly.Pick(random, Randomly.Nodes(now).Where(id => now.Get(id).Type.Name == "Nodi.Role")) is { IsEmpty: false } role)
                {
                    var session = new EditSession(now, role);
                    if (session.FieldOf("Nodi.Nodes") is RefsField field)
                        open = (role, now.Get(role).Parent!.Id, session, new RoleNodeTree(now, now.Get(role).Parent!.Id, field));
                }
                if (open is not { } at)
                    continue;
                AssertMatches(at.Tree, now, at.Place, (RefsField)at.Session.FieldOf("Nodi.Nodes")!, $"world {world}, step {step}");
                compared++;
                for (var n = random.Next(3); n > 0; n--)
                {
                    var row = Randomly.Pick(random, at.Tree.Rows);
                    if (random.Next(3) > 0)
                        at.Tree.Toggle(row.Id);
                    else if (row.State.GrantedWith.Length == 0)
                    {
                        at.Tree.Tick(row.Id, row.State.Granted != true);
                        edited++;
                    }
                    AssertMatches(at.Tree, now, at.Place, (RefsField)at.Session.FieldOf("Nodi.Nodes")!, $"world {world}, step {step}, after the user's change to {NameOf(row.Id)}");
                }
            }
        }
        Assert.IsGreaterThan(100, compared);
        Assert.IsGreaterThan(20, edited);
    }

    private static void AssertMatches(RoleNodeTree tree, Reader copy, Uuid place, RefsField field, string details)
    {
        var listed = field.Items.Select(i => i.Id).ToHashSet();
        var next = 0;
        Walk(copy.Get(place), 0);
        var outside = tree.Rows.Skip(next).ToList();
        Assert.IsTrue(outside.All(r => r.State.Note is not null && !RoleNodeTree.Contains(place, copy.Find(r.Id)) && r.State.Granted == listed.Contains(r.Id)), details);
        Assert.IsTrue(listed.All(id => tree.Rows.Any(r => r.Id == id) || RoleNodeTree.Contains(place, copy.Find(id))), $"{details}: every listed node is in the tree or after it");
        Assert.HasCount(tree.Rows.Count, tree.Rows.Select(r => r.Id).Distinct(), details);

        void Walk(Node node, int level)
        {
            var row = tree.Rows[next++];
            var what = $"{details}: {NameOf(node.Id)}";
            Assert.AreEqual(node.Id, row.Id, what);
            Assert.AreEqual((NodeTree.LabelOf(node), level, node.Children.Any(Randomly.IsListable)), (row.State.Label, row.State.Level, row.State.HasChildren), what);
            var with = false;
            for (var above = node.Parent; above is not null; above = above.Parent)
                with |= listed.Contains(above.Id);
            Assert.AreEqual(with, row.State.GrantedWith.Length > 0, what);
            Assert.AreEqual(with || listed.Contains(node.Id) ? true : listed.Any(id => RoleNodeTree.Contains(node.Id, copy.Find(id))) ? null : (bool?)false, row.State.Granted, what);
            if (row.State.IsExpanded)
                foreach (var (child, _) in NodeTree.InOrder(copy, node.Children.Where(Randomly.IsListable)))
                    Walk(child, level + 1);
        }
    }

    [TestMethod]
    public async Task A_node_that_the_user_finds_is_listed_and_in_view()
    {
        var test = await TestServer.StartAsync();
        var (tree, field) = TreeOf(test.Read(), "technician");
        tree.Tick(Id("north"), false);

        Assert.AreEqual("b2", NameOf(tree.Rows[tree.Add(Id("b2"))!.Value].Id));
        Assert.AreEqual("b2", Names(field.Items.Select(i => i.Id)));
        tree.Tick(Id("A"), true);
        Assert.AreEqual("a1", NameOf(tree.Rows[tree.Add(Id("a1"))!.Value].Id));
        Assert.AreEqual("b2 A", Names(field.Items.Select(i => i.Id)), "a1 is granted already");
        Assert.IsNull(tree.Add(Core.RootId), "the role does not reach it");
    }

    [TestMethod]
    public async Task Ticking_a_node_writes_it_alone()
    {
        await using var c = await Connected.StartAsync(await TestServer.StartAsync(), "boss");
        var session = new EditSession(c.Copy, Id("guard"));
        var tree = new RoleNodeTree(c.Copy, Id("north"), (RefsField)session.FieldOf("Nodi.Nodes")!);

        tree.Tick(Id("B"), true);
        tree.Tick(Id("B"), true);
        await c.Connection.WriteAsync(session.WriteTo);
        Assert.AreEqual("a1 B", Listed(c.Test.Read(), "guard"));

        session = new EditSession(c.Copy, Id("guard"));
        tree = new RoleNodeTree(c.Copy, Id("north"), (RefsField)session.FieldOf("Nodi.Nodes")!);
        tree.Tick(Id("a1"), false);
        Assert.IsTrue(session.IsDirty);
        tree.Tick(Id("a1"), true);
        Assert.IsFalse(session.IsDirty, "back to what the user saw, in its order");
        tree.Tick(Id("a1"), false);
        await c.Connection.WriteAsync(session.WriteTo);
        Assert.AreEqual("B", Listed(c.Test.Read(), "guard"));
    }

    [TestMethod]
    public async Task A_node_returns_to_its_place_in_the_list()
    {
        var test = await TestServer.StartAsync();
        await test.Do(null, s =>
        {
            s.Put(Id("guard"), Core.Nodes, Id("a2"));
            s.Put(Id("guard"), Core.Nodes, Id("b1"));
        });
        var (tree, field) = TreeOf(test.Read(), "guard");
        void Tick(bool listed, params string[] nodes)
        {
            foreach (var node in nodes)
                tree.Tick(Id(node), listed);
        }

        Tick(false, "a1", "a2", "b1");
        Tick(true, "b2", "b1", "a1", "a2");
        Assert.AreEqual("a1 a2 b1 b2", Names(field.Items.Select(i => i.Id)));
        Tick(false, "b2");
        Assert.IsFalse(field.IsDirty);
    }

    [TestMethod]
    public async Task A_listed_node_that_is_deleted_meanwhile_can_be_cleared()
    {
        await using var c = await Connected.StartAsync(await TestServer.StartAsync(), "boss");
        var session = new EditSession(c.Copy, Id("guard"));
        var tree = new RoleNodeTree(c.Copy, Id("north"), (RefsField)session.FieldOf("Nodi.Nodes")!);
        tree.Tick(Id("rb"), true);

        await c.Test.Do(null, s => s.Delete(Id("rb")));
        await c.UntilAsync(copy => copy.Find(Id("rb")) is null, "rb is deleted");
        tree.Update(c.Copy, new HashSet<Uuid> { Id("rb"), Id("b1"), Id("b2") });
        session.Refresh(c.Copy);

        Assert.AreEqual((true, Strings.NodeGone), (StateOf(tree, "rb").Granted, StateOf(tree, "rb").Note));
        tree.Tick(Id("rb"), false);
        Assert.IsFalse(tree.Rows.Any(r => r.Id == Id("rb")));
        Assert.IsFalse(session.IsDirty);
    }
}
