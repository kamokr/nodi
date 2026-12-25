using System.Globalization;
using Nodi.GuiConsole;
using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>The tree of the nodes in a copy: what it shows, how it follows the copy, and how it finds nodes.</summary>
[TestClass]
public sealed class NodeTreeTests
{
    private static readonly StringComparer Labels = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
    private static readonly string[] Accounts = ["boss", "olga", "max", "ada", "gus", "tom"];

    /// <summary>A copy that follows an account, as a connection keeps it.</summary>
    private sealed class Followed
    {
        private readonly TestServer _test;
        private Follower _follower;
        private Copy _copy;

        public Followed(TestServer test, string account)
        {
            (_test, Account) = (test, account);
            (_follower, _copy) = (test.Follow(account), test.NewCopy());
            _copy.Apply(_follower.Next()!);
            Tree = new NodeTree(_copy.Read());
        }

        public string Account { get; }
        public NodeTree Tree { get; }
        public Reader Copy => _copy.Read();

        /// <returns>The nodes whose facts the messages changed, or that are gone.</returns>
        public IReadOnlySet<Uuid> Update()
        {
            List<Change> changes = [];
            while (_follower.Next() is { } change)
            {
                _copy.Apply(change);
                changes.Add(change);
            }
            return Tree.Update(_copy.Read(), changes, newCopy: false);
        }

        /// <summary>As after a lost connection: a new copy from a new first message.</summary>
        public IReadOnlySet<Uuid> Reconnect()
        {
            (_follower, _copy) = (_test.Follow(Account), _test.NewCopy());
            var first = _follower.Next()!;
            _copy.Apply(first);
            return Tree.Update(_copy.Read(), [first], newCopy: true);
        }
    }

    [TestMethod]
    public async Task A_tree_that_follows_the_copy_is_the_tree_made_anew_from_it()
    {
        var random = new Random(5);
        var compared = 0;
        for (var world = 0; world < 3; world++)
        {
            var test = await TestServer.StartAsync();
            List<Followed> followed = [.. Accounts.Select(a => new Followed(test, a))];
            for (var step = 0; step < 40; step++)
            {
                await Randomly.Try(test.Engine, null, s => Randomly.Writes(random, test.Read(), s));
                foreach (var f in followed)
                {
                    var before = f.Copy;
                    var reconnected = random.Next(15) == 0;
                    var touched = reconnected ? f.Reconnect() : f.Update();
                    var details = $"world {world}, step {step}, {f.Account}{(reconnected ? " after reconnecting" : "")}";

                    foreach (var id in Randomly.Nodes(before).Union(Randomly.Nodes(f.Copy)))
                        if (FactsOf(before, id) is var was && FactsOf(f.Copy, id) is var now && !was.SetEquals(now))
                            Assert.Contains(id, touched, $"{details}: {NameOf(id)} changed: {Randomly.Difference(was, now)}");
                    AssertMatches(f.Tree, f.Copy, details);
                    compared++;

                    for (var n = random.Next(4); n > 0; n--)
                    {
                        var nodes = Randomly.Nodes(f.Copy);
                        if (random.Next(8) == 0)
                            f.Tree.Filter = Randomly.Pick(random, Enum.GetValues<TreeFilter>());
                        else if (random.Next(3) == 0)
                            f.Tree.Reveal(Randomly.Pick(random, nodes));
                        else if (Randomly.Pick(random, Shown(f.Tree).Where(i => i.HasUnrealizedChildren)) is { } item)
                        {
                            f.Tree.Expand(item);
                            item.IsExpanded = true;
                        }
                    }
                }
            }
        }
        Assert.IsGreaterThan(lowerBound: 600, value: compared);
    }

    /// <summary>The tree shows what the copy holds and the filter lets it show, in its order, and a tree made anew with the same filter and expanded in the same places is the same.</summary>
    private static void AssertMatches(NodeTree tree, Reader copy, string details)
    {
        details = $"{details}, filter {tree.Filter}";
        var fresh = new NodeTree(copy) { Filter = tree.Filter };
        Compare(tree.Roots, fresh.Roots);
        var shown = Shown(tree).Select(i => i.Id).ToHashSet();
        foreach (var id in Randomly.Nodes(copy))
        {
            Assert.AreEqual(shown.Contains(id), tree.Find(id) is not null, $"{details}: {NameOf(id)}");
            Assert.AreEqual(Passes(copy, id, tree.Filter), fresh.Reveal(id) is not null,
                $"{details}: every node of a copy is below the root (V2), so the tree can show it if the filter lets it show the node and those above it: {NameOf(id)}");
        }
        foreach (var id in shown)
            Assert.IsNotNull(copy.Find(id), $"{details}: shows {NameOf(id)}, which is gone");

        void Compare(IList<TreeItem> items, IList<TreeItem> expected)
        {
            Assert.AreEqual(Describe(expected), Describe(items), details);
            var description = GuiConsole.Description.Of(copy.Schema);
            for (var i = 1; i < items.Count; i++)
            {
                var (a, b) = (items[i - 1], items[i]);
                var order = description.OrderOf(a.Type).CompareTo(description.OrderOf(b.Type));
                Assert.IsTrue(order < 0 || (order == 0 && Labels.Compare(a.Label, b.Label) <= 0), $"{details}: {a.Label} before {b.Label}");
            }
            for (var i = 0; i < items.Count; i++)
            {
                Assert.AreEqual(NodeTree.LabelOf(copy.Get(items[i].Id)), items[i].Label);
                if (items[i].Realized)
                {
                    fresh.Expand(expected[i]);
                    Compare(items[i].Children, expected[i].Children);
                }
                Assert.AreEqual(expected[i].HasUnrealizedChildren, items[i].HasUnrealizedChildren, $"{details}: {NameOf(items[i].Id)} has children to make");
            }
        }

        static string Describe(IEnumerable<TreeItem> items) => string.Join(", ", items.Select(i => $"{NameOf(i.Id)} {i.Label} {i.Type}"));
    }

    /// <summary>Whether the filter lets the tree show the node and each node above it. The first node on the path to it that is neither the root nor an ambit decides, if there is one.</summary>
    private static bool Passes(Reader copy, Uuid id, TreeFilter filter)
    {
        string? first = null;
        for (var node = copy.Get(id); node is not null; node = node.Parent)
            if (node.Type.Name != Core.Root.Name && node.Type.Name != Core.Ambit.Name)
                first = node.Type.Name;
        return first is null || filter switch
        {
            TreeFilter.Roles => first == Core.Role.Name,
            TreeFilter.Accounts => first == Core.Account.Name,
            TreeFilter.Nodes => first != Core.Role.Name && first != Core.Account.Name,
            _ => true,
        };
    }

    private static IEnumerable<TreeItem> Shown(NodeTree tree)
    {
        Stack<TreeItem> next = new(tree.Roots);
        while (next.TryPop(out var item))
        {
            yield return item;
            foreach (var child in item.Children)
                next.Push(child);
        }
    }

    private static HashSet<string> FactsOf(Reader copy, Uuid id)
        => copy.Find(id) is { } node ? [.. node.Facts().Select(Randomly.Text), .. node.May.Select(p => $"may {p.Name}")] : [];

    [TestMethod]
    public async Task The_tree_starts_with_the_root_and_makes_children_when_a_node_is_expanded()
    {
        var test = await TestServer.StartAsync();
        var tree = new Followed(test, "boss").Tree;

        var root = tree.Roots.Single();
        Assert.AreEqual(Core.RootId, root.Id);
        Assert.IsTrue(root.HasUnrealizedChildren);
        Assert.IsEmpty(root.Children);

        tree.Expand(root);

        Assert.IsFalse(root.HasUnrealizedChildren);
        Assert.AreEqual("north super boss", Names(root.Children.Select(c => c.Id)), "an ambit, a role and an account, in the order of the description");
        Assert.AreSame(root.Children[0], tree.Find(Id("north")));
        Assert.IsNull(tree.Find(Id("A")), "not yet made");
    }

    [TestMethod]
    public async Task Children_of_a_type_are_ordered_by_label_with_numbers_in_their_order()
    {
        var test = await TestServer.StartAsync();
        await test.Do(null, s =>
        {
            foreach (var name in new[] { "Channel 10", "channel 9", "Channel 1b" })
                s.Create(Channel, Id("ra"), v => v.Set(Core.Name, name));
        });
        var tree = new Followed(test, "boss").Tree;

        var recorder = tree.Reveal(Id("ra"))!;
        tree.Expand(recorder);

        Assert.AreEqual("Channel 1, Channel 1b, Channel 2, channel 9, Channel 10", string.Join(", ", recorder.Children.Select(c => c.Label)));
    }

    [TestMethod]
    public async Task A_change_of_name_moves_the_node_among_its_siblings()
    {
        var test = await TestServer.StartAsync();
        var boss = new Followed(test, "boss");
        var recorder = boss.Tree.Reveal(Id("ra"))!;
        boss.Tree.Expand(recorder);
        var channel = recorder.Children[0];

        await test.Do(null, s => s.Set(Id("a1"), Core.Name, "Channel 3"));
        var touched = boss.Update();

        Assert.AreEqual("a2 a1", Names(recorder.Children.Select(c => c.Id)));
        Assert.AreSame(channel, recorder.Children[1], "the same item, moved");
        Assert.AreEqual("Channel 3", channel.Label);
        Assert.AreEqual("a1", Names(touched));
    }

    [TestMethod]
    public async Task Revealing_a_node_expands_the_nodes_above_it()
    {
        var test = await TestServer.StartAsync();
        var tree = new Followed(test, "boss").Tree;

        var channel = tree.Reveal(Id("b2"));

        Assert.AreEqual(Id("b2"), channel?.Id);
        Assert.AreSame(channel, tree.Find(Id("b2")));
        foreach (var above in new[] { Core.RootId, Id("north"), Id("B"), Id("rb") })
            Assert.IsTrue(tree.Find(above) is { Realized: true, IsExpanded: true }, NameOf(above));
        Assert.IsFalse(channel!.IsExpanded);
        Assert.IsNull(tree.Reveal(Id("nowhere")));
    }

    [TestMethod]
    public async Task A_filter_shows_only_the_ambits_and_the_roles_or_the_accounts()
    {
        var test = await TestServer.StartAsync();
        var tree = new Followed(test, "boss").Tree;
        tree.Filter = TreeFilter.Roles;

        var root = tree.Roots.Single();
        tree.Expand(root);
        Assert.AreEqual("north super", Names(root.Children.Select(c => c.Id)));
        Assert.IsNotNull(tree.Reveal(Id("admin")));
        Assert.AreEqual("A B guard technician", Names(tree.Find(Id("north"))!.Children.Select(c => c.Id)));
        Assert.AreEqual("admin manager operator", Names(tree.Find(Id("A"))!.Children.Select(c => c.Id)));
        Assert.IsFalse(tree.Find(Id("B"))!.HasUnrealizedChildren, "it has only a recorder");

        Assert.IsNull(tree.Reveal(Id("olga")));
        Assert.IsNull(tree.Reveal(Id("b1")));
        Assert.IsFalse(tree.Find(Id("B"))!.Realized, "a node that the filter hides expands nothing");

        Assert.AreEqual("north technician admin manager", Names(tree.Search("n", 10).Select(f => f.Id)));
        Assert.IsEmpty(tree.Search("Channel", 10));
        Assert.AreEqual("a1 a2 b1 b2", Names(tree.Search("Channel", 10, all: true).Select(f => f.Id)), "as a reference may name any node");
    }

    [TestMethod]
    public async Task A_filter_shows_every_node_but_the_roles_and_the_accounts()
    {
        var test = await TestServer.StartAsync();
        var tree = new Followed(test, "boss").Tree;
        tree.Filter = TreeFilter.Nodes;

        Assert.IsNotNull(tree.Reveal(Id("a1")));
        Assert.AreEqual("north", Names(tree.Roots.Single().Children.Select(c => c.Id)));
        Assert.AreEqual("A B", Names(tree.Find(Id("north"))!.Children.Select(c => c.Id)));
        Assert.AreEqual("ra ga", Names(tree.Find(Id("A"))!.Children.Select(c => c.Id)));

        Assert.IsNull(tree.Reveal(Id("admin")));
        Assert.IsNull(tree.Reveal(Id("olga")));
        Assert.IsEmpty(tree.Search("olga", 10));
        Assert.AreEqual("olga", Names(tree.Search("olga", 10, all: true).Select(f => f.Id)), "as a reference may name any node");
    }

    [TestMethod]
    public async Task What_is_under_an_account_is_shown_with_the_accounts()
    {
        var test = await TestServer.StartAsync();
        await test.Do(null, s => s.Create(FavouriteList, Id("olga"), v => v.Set(Core.Name, "Mine"), Id("mine")));
        var tree = new Followed(test, "olga").Tree;

        tree.Filter = TreeFilter.Nodes;
        Assert.IsNull(tree.Reveal(Id("mine")));

        tree.Filter = TreeFilter.Accounts;
        Assert.AreEqual(Id("mine"), tree.Reveal(Id("mine"))?.Id);
        Assert.IsNull(tree.Reveal(Id("a1")));
    }

    [TestMethod]
    public async Task Each_node_has_the_one_filter_besides_all_that_shows_it()
    {
        var test = await TestServer.StartAsync();
        await test.Do(null, s => s.Create(FavouriteList, Id("olga"), v => v.Set(Core.Name, "Mine"), Id("mine")));
        var copy = new Followed(test, "boss").Copy;

        foreach (var id in Randomly.Nodes(copy))
        {
            var node = copy.Get(id);
            TreeFilter[] showing = [.. new[] { TreeFilter.Roles, TreeFilter.Accounts, TreeFilter.Nodes }.Where(f => new NodeTree(copy) { Filter = f }.Reveal(id) is not null)];
            if (id == Core.RootId || node.Type.Name == Core.Ambit.Name)
                Assert.HasCount(3, showing, NameOf(id));
            else
                Assert.AreEqual(NodeTree.FilterOf(node), showing.Single(), NameOf(id));
        }
        Assert.AreEqual(TreeFilter.Accounts, NodeTree.FilterOf(copy.Get(Id("mine"))), "boss holds *, and so sees it");
    }

    [TestMethod]
    public async Task The_items_that_remain_when_the_filter_changes_stay_expanded()
    {
        var test = await TestServer.StartAsync();
        var tree = new Followed(test, "boss").Tree;
        tree.Reveal(Id("a1"));
        var (north, site) = (tree.Find(Id("north"))!, tree.Find(Id("A"))!);

        tree.Filter = TreeFilter.Accounts;

        Assert.AreEqual("north boss", Names(tree.Roots[0].Children.Select(c => c.Id)));
        Assert.AreSame(north, tree.Find(Id("north")));
        Assert.AreSame(site, tree.Find(Id("A")));
        Assert.IsTrue(north.IsExpanded && site.IsExpanded);
        Assert.AreEqual("A B gus tom", Names(north.Children.Select(c => c.Id)));
        Assert.AreEqual("ada max olga", Names(site.Children.Select(c => c.Id)));
        Assert.IsNull(tree.Find(Id("ra")));
        Assert.IsNull(tree.Find(Id("a1")));

        tree.Filter = TreeFilter.All;

        Assert.AreSame(site, tree.Find(Id("A")));
        Assert.IsTrue(site.IsExpanded);
        Assert.IsTrue(tree.Find(Id("ra")) is { Realized: false, IsExpanded: false, HasUnrealizedChildren: true }, "made anew");
        Assert.IsNull(tree.Find(Id("a1")));
    }

    [TestMethod]
    public async Task An_account_s_tree_has_only_what_it_sees()
    {
        var test = await TestServer.StartAsync();
        var tree = new Followed(test, "olga").Tree;

        Assert.IsNull(tree.Reveal(Id("b1")));
        Assert.IsNotNull(tree.Reveal(Id("a1")));
        Assert.AreEqual("north", Names(tree.Roots[0].Children.Select(c => c.Id)), "the path to what she sees (V2)");
    }

    [TestMethod]
    public async Task A_search_finds_labels_that_contain_the_text_in_the_order_of_the_tree()
    {
        var test = await TestServer.StartAsync();
        var tree = new Followed(test, "boss").Tree;
        var root = NodeTree.LabelOf(tree.Copy.Get(Core.RootId));

        var found = tree.Search("  CHANNEL ", 3);

        Assert.AreEqual("a1 a2 b1", Names(found.Select(f => f.Id)), "breadth first, and the first three");
        Assert.AreEqual("Channel 1", found[0].Label);
        Assert.AreEqual($"{root} › Region North › Site A › Recorder 1", found[0].Path);
        Assert.AreEqual($"Channel 1  ·  {found[0].Path}", found[0].ToString());
        Assert.AreEqual(Core.RootId, tree.Search(root, 1).Single().Id);
        Assert.AreEqual("", tree.Search(root, 1).Single().ToString()[root.Length..], "the root has no path");
        Assert.IsEmpty(tree.Search(" ", 10));
        Assert.IsEmpty(tree.Search("nothing like it", 10));
        Assert.IsNull(tree.Find(Id("a1")), "searching expands nothing");
    }

    [TestMethod]
    public async Task A_node_without_a_name_is_labelled_with_its_type()
    {
        var test = await TestServer.StartAsync();
        await test.Do(null, s => s.Create(Session, Id("A"), v => v.Set(Recorded, Id("ra")), Id("session")));
        var copy = new Followed(test, "tom").Copy;

        Assert.AreEqual("Session", NodeTree.LabelOf(copy.Get(Id("session"))));
        Assert.AreEqual("Site A", NodeTree.LabelOf(copy.Get(Id("A"))));
    }
}
