using static Nodi.Tests.Cctv;
using static Nodi.Tests.TestServer;

namespace Nodi.Tests;

/// <summary>No account reaches beyond its place in the tree, or changes what can do more than it can (A1 to A4).</summary>
[TestClass]
public sealed class RoleTests
{
    [TestMethod]
    public async Task A_role_grants_nothing_outside_the_node_it_is_under_whatever_it_lists()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Put(Id("operator"), Core.Nodes, Id("B")));
        Assert.IsFalse(t.Sees("olga", "b1"));
        Assert.IsTrue(t.Sees("olga", "a1"));
    }

    [TestMethod]
    public async Task No_role_lists_Self_Anyone_or_Nobody_and_a_star_does_not_stand_for_Self()
    {
        var t = await StartAsync();
        await t.Do("olga", s => s.Create(FavouriteList, Id("olga"), v => v.Set(Core.Name, "Mine"), Id("mine")));
        foreach (var reserved in new[] { Permission.Self, Permission.Anyone, Permission.Nobody })
        {
            Assert.AreEqual("Nodi.Grantable", (await t.Fails(Why.Invalid, null, s => AddRole(s, "A", "reserved", ["A"], reserved.Name))).Name);
            Assert.AreEqual("Nodi.Grantable", (await t.Fails(Why.Invalid, null, s => s.Put(Id("operator"), Core.Permissions, reserved.Name, true))).Name);
        }

        // ada holds * on A: she reads what is under olga, as an auditor does, and changes nothing there
        Assert.AreEqual("Mine", t.Read("ada").Get(Id("mine")).Get(Core.Name));
        CollectionAssert.DoesNotContain(t.Read("ada").Get(Id("mine")).May.ToList(), Permission.Self);
        await t.Fails(Why.Forbidden, "ada", s => s.Set(Id("mine"), Core.Name, "Hers"));
        await Fails(Why.Forbidden, () => t.Invoke("ada", "olga", Core.ChangePassword, v => v.Set(Core.CurrentPassword, new Secret(Passphrase)).Set(Core.NewPassword, new Secret("a new horse battery staple"))));
        await t.Do("olga", s => s.Set(Id("mine"), Core.Name, "Still mine"));
    }

    [TestMethod]
    public async Task A_role_that_was_stored_with_Self_Anyone_or_Nobody_grants_none_of_them()
    {
        var t = await StartAsync();
        await t.Do("olga", s => s.Create(FavouriteList, Id("olga"), v => v.Set(Core.Name, "Mine"), Id("mine")));
        foreach (var reserved in new[] { Permission.Self, Permission.Anyone, Permission.Nobody })
            t.Store.Keep(new Fact(Id("operator"), Core.Permissions.Name, reserved.Name, "true"));   // as a version without the rule stored it
        var again = await t.RestartAsync();
        Assert.HasCount(4, again.Read().Get(Id("operator")).Get(Core.Permissions));
        await again.Do("max", s => s.Set(Id("olga"), Core.Name, "Olga"));   // A3 does not ask her manager for what her role cannot grant

        await again.Do(null, s => s.Put(Id("max"), Core.Roles, Id("operator")));
        Assert.IsFalse(again.Read("max").Find(Id("mine"))?.May.Contains(Permission.Self) ?? false);
        await again.Fails(again.Sees("max", "mine") ? Why.Forbidden : Why.NotFound, "max", s => s.Set(Id("mine"), Core.Name, "Hers"));
    }

    [TestMethod]
    public async Task No_role_lists_roles_accounts_or_nodes_under_them_but_an_ambit_above_them()
    {
        var t = await StartAsync();
        await t.Do("olga", s => s.Create(FavouriteList, Id("olga"), v => v.Set(Core.Name, "Mine"), Id("mine")));
        foreach (var node in new[] { "operator", "olga", "mine" })
        {
            Assert.AreEqual("Nodi.GrantableNodes", (await t.Fails(Why.Invalid, null, s => AddRole(s, "A", "new", ["A", node], LiveView.Name))).Name, node);
            Assert.AreEqual("Nodi.GrantableNodes", (await t.Fails(Why.Invalid, "boss", s => s.Put(Id("operator"), Core.Nodes, Id(node)))).Name, node);
        }

        await t.Do("boss", s => AddRole(s, "A", "new", ["A", "ra", "a1", "ga"], Core.ManageAccounts.Name));
        await t.Do(null, s => { s.Remove(Id("olga"), Core.Roles, Id("operator")); s.Put(Id("olga"), Core.Roles, Id("new")); });
        foreach (var account in new[] { "olga", "max", "ada" })
            CollectionAssert.Contains(t.Read("olga").Get(Id(account)).May.ToList(), Core.ManageAccounts, $"{account} is under an ambit that the role lists");
    }

    [TestMethod]
    public async Task A_role_that_was_stored_with_an_account_grants_its_permissions_there_until_the_account_is_removed_from_it()
    {
        var t = await StartAsync();
        await t.Do(null, s => AddAccount(s, "A", "desk", "dan", ["a2"], Core.ManageAccounts.Name));
        Assert.IsFalse(t.Sees("dan", "olga"));
        t.Store.Keep(new Fact(Id("desk"), Core.Nodes.Name, Id("olga").ToString(), "\"z\""));   // as a version without the rule stored it

        var again = await t.RestartAsync();
        var broken = again.Engine.Broken().Single();
        Assert.AreEqual(("Nodi.GrantableNodes", (Uuid?)Id("desk"), 1), (broken.Problem.Name, broken.Problem.Node, broken.Broken));
        CollectionAssert.Contains(again.Read("dan").Get(Id("olga")).May.ToList(), Core.ManageAccounts);
        await again.Do(null, s => { s.Set(Id("desk"), Core.Name, "Help desk"); s.Put(Id("desk"), Core.Nodes, Id("a1")); });
        Assert.AreEqual("Nodi.GrantableNodes", (await again.Fails(Why.Invalid, null, s => s.Put(Id("desk"), Core.Nodes, Id("max")))).Name);

        await again.Do(null, s => s.Remove(Id("desk"), Core.Nodes, Id("olga")));
        Assert.IsFalse(again.Sees("dan", "olga"));
        Assert.AreEqual("Nodi.GrantableNodes", (await again.Fails(Why.Invalid, null, s => s.Put(Id("desk"), Core.Nodes, Id("olga")))).Name);
    }

    [TestMethod]
    public async Task A_role_of_a_region_given_to_an_account_of_an_ambit_grants_it_there_only()
    {
        var t = await StartAsync();
        await t.Do(null, s => s.Create(Core.Account, Id("B"), v => v.Set(Core.Name, "bob").Set(Core.Login, "bob").Put(Core.Roles, Id("technician")), Id("bob")));
        CollectionAssert.Contains(t.Read("bob").Get(Id("rb")).May.ToList(), Management);
        Assert.IsFalse(t.Sees("bob", "ra"));
    }

    [TestMethod]
    public async Task Permissions_of_one_role_do_not_count_on_the_nodes_of_another()
    {
        var t = await StartAsync();
        await t.Do(null, s => { AddRole(s, "north", "mover", ["a2"], Ptz.Name); s.Put(Id("gus"), Core.Roles, Id("mover")); });
        Assert.AreEqual("moved", (await t.Invoke("gus", "a2", Move)).Results.Get(Moved));
        await Fails(Why.Forbidden, () => t.Invoke("gus", "a1", Move));
        await t.Fails(Why.Forbidden, "gus", s => s.Put(Id("a2"), Core.Tags, "x", new Tag("y")));
    }

    [TestMethod]
    public async Task A_manager_grants_what_they_hold_and_nothing_else()
    {
        var t = await StartAsync();
        await t.Do("max", s => AddRole(s, "A", "new", ["ga"], LiveView.Name));
        Assert.AreEqual("Nodi.DoesMore", (await t.Fails(Why.Forbidden, "max", s => s.Put(Id("new"), Core.Permissions, Ptz.Name, true))).Name);
        await t.Fails(Why.Forbidden, "max", s => s.Put(Id("manager"), Core.Permissions, Ptz.Name, true));                 // their own role
        await t.Fails(Why.Forbidden, "max", s => s.Put(Id("max"), Core.Roles, Id("admin")));                              // a role that grants more
        await t.Fails(Why.Forbidden, "max", s => s.Put(Id("new"), Core.Permissions, "NotLoaded.Permission", true));       // would take effect later
        await t.Do("ada", s => s.Put(Id("new"), Core.Permissions, "NotLoaded.Permission", true));
        await t.Do("ada", s => s.Put(Id("new"), Core.Permissions, Ptz.Name, true));
        await t.Fails(Why.Forbidden, "max", s => s.Remove(Id("new"), Core.Permissions, LiveView.Name));                  // can do more than max now
    }

    [TestMethod]
    public async Task Whoever_sets_a_password_or_a_login_or_enables_an_account_can_do_all_it_can_do()
    {
        var t = await StartAsync();
        await t.SetPassword("max", "olga");
        Assert.AreEqual("Nodi.DoesMore", (await Fails(Why.Forbidden, () => t.SetPassword("max", "ada"))).Name);
        await t.Fails(Why.Forbidden, "max", s => s.Set(Id("ada"), Core.Login, "gone"));
        await t.Do("ada", s => s.Set(Id("max"), Core.Enabled, false));
        await t.Fails(Why.Forbidden, "max", s => s.Set(Id("olga"), Core.Name, "x"));                                      // disabled
        await t.Fails(Why.NotFound, "olga", s => s.Set(Id("max"), Core.Enabled, true));                                    // olga does not see max
    }

    [TestMethod]
    public async Task No_one_takes_away_what_they_could_not_grant()
    {
        var t = await StartAsync();
        await t.Fails(Why.Forbidden, "max", s => s.Remove(Id("ada"), Core.Roles, Id("admin")));
        await t.Fails(Why.Forbidden, "max", s => { s.Remove(Id("ada"), Core.Roles, Id("admin")); s.Set(Id("ada"), Core.Login, "mine"); });
        await t.Fails(Why.Forbidden, "max", s => s.Remove(Id("admin"), Core.Nodes, Id("A")));
        await t.Fails(Why.Forbidden, "max", s => s.Delete(Id("ada")));
        await t.Fails(Why.Forbidden, "max", s => s.Delete(Id("admin")));
        await t.Do("max", s => s.Delete(Id("olga")));
    }

    [TestMethod]
    public async Task A_deleted_role_is_gone_with_what_it_granted()
    {
        var t = await StartAsync();
        await Fails(Why.Forbidden, () => t.SetPassword("max", "ada"));
        await t.Do(null, s => s.Delete(Id("admin")));
        Assert.IsEmpty(t.Read().Get(Id("ada")).Get(Core.Roles));
        await t.SetPassword("max", "ada");
    }

    [TestMethod]
    public async Task A_role_of_a_module_that_is_not_loaded_still_counts_as_it_may_come_back()
    {
        var with = await StartAsync();
        await with.Do(null, s => { AddRole(s, "A", "ptz", ["ra"], Ptz.Name); s.Put(Id("olga"), Core.Roles, Id("ptz")); });
        var without = await with.RestartAsync(_ => { });
        Assert.AreEqual("Nodi.DoesMore", (await Fails(Why.Forbidden, () => without.SetPassword("max", "olga"))).Name);
    }

    [TestMethod]
    public async Task Everyone_changes_their_own_password_and_nothing_else_of_themselves()
    {
        var t = await StartAsync();
        const string mine = "my own horse battery staple";
        await t.ChangePassword("olga", "olga", Passphrase, mine);
        Assert.AreEqual("Nodi.WrongPassword", (await Fails(Why.Forbidden, () => t.ChangePassword("olga", "olga", Passphrase, "another horse battery staple"))).Name);
        Assert.AreEqual("Nodi.Forbidden", (await t.Fails(Why.Forbidden, "olga", s => s.Set(Id("olga"), Core.Password, Passwords.Hash(mine, 1)))).Name);
        await Fails(Why.Forbidden, () => t.ChangePassword("max", "olga", mine, "another horse battery staple"));
        await t.Fails(Why.Forbidden, "olga", s => s.Put(Id("olga"), Core.Roles, Id("operator")));
        await t.Fails(Why.Forbidden, "olga", s => s.Set(Id("olga"), Core.Name, "x"));
        Assert.IsTrue(t.HasPassword("olga", mine));

        // with a role whose permission has no effect now, because its module may be loaded later
        await t.Do(null, s => { AddRole(s, "A", "extra", ["ra"], "Other.Permission"); s.Put(Id("olga"), Core.Roles, Id("extra")); });
        await t.ChangePassword("olga", "olga", mine, "my second horse battery staple");
        Assert.AreEqual("Nodi.DoesMore", (await Fails(Why.Forbidden, () => t.SetPassword("max", "olga"))).Name);
    }

    [TestMethod]
    public async Task An_action_that_acts_as_the_server_still_makes_no_one_able_to_do_more_than_its_caller()
    {
        var open = new NodeAction("X.Open", LiveView) { AsServer = true };
        var t = await StartAsync(s => s
            .Load(new Module("X") { Extensions = [new Extension(Core.Ambit) { Read = LiveView, Manage = Management, Actions = [open] }] })
            .Handle(open, c =>
            {
                c.Scope.Put(Id("max"), Core.Roles, Id("admin"));
                return Task.CompletedTask;
            }));
        Assert.AreEqual("Nodi.DoesMore", (await Fails(Why.Forbidden, () => t.Invoke("max", "A", open))).Name);
        Assert.AreEqual("Nodi.InTheWay", (await Fails(Why.Conflict, () => t.Invoke("olga", "A", open))).Name);    // olga does not see max
        await t.Invoke("ada", "A", open);
        Assert.AreEqual("manager admin", Names(t.Read().Get(Id("max")).Get(Core.Roles)));
    }

    [TestMethod]
    public async Task There_is_always_an_administrator_who_can_sign_in_but_the_first_one_can_be_created()
    {
        var t = await StartEmptyAsync();
        await t.Do(null, s => s.Create(Core.Ambit, Core.RootId, v => v.Set(Core.Name, "before there is an administrator"), Id("north")));
        await t.Do(null, s => AddAccount(s, "root", "super", "boss", ["root"], "*"));
        Action<Scope>[] taking =
        [
            s => s.Delete(Id("boss")), s => s.Set(Id("boss"), Core.Enabled, false), s => s.Clear(Id("boss"), Core.Password), s => s.Delete(Id("super")),
            s => s.Remove(Id("super"), Core.Permissions, "*"), s => s.Remove(Id("super"), Core.Nodes, Core.RootId), s => s.Remove(Id("boss"), Core.Roles, Id("super")),
        ];
        foreach (var take in taking)
            Assert.AreEqual("Nodi.HasAdministrator", (await t.Fails(Why.Invalid, null, take)).Name);

        await t.Do("boss", s => s.Create(Core.Account, Core.RootId, v => v.Set(Core.Name, "second").Set(Core.Login, "second").Put(Core.Roles, Id("super")), Id("second")));
        await t.Fails(Why.Invalid, "boss", s => s.Delete(Id("boss")));   // the second has no password
        await t.SetPassword("boss", "second");
        await t.Do("boss", s => s.Delete(Id("boss")));
    }

    [TestMethod]
    public async Task A_login_is_one_of_its_kind_among_the_accounts_of_the_whole_server_without_capitals_and_the_refusal_does_not_say_whose_it_is()
    {
        var door = new NodeType("X.Door") { Under = () => [Core.Ambit], Manage = Core.ManageAmbits, Properties = [Core.Name, Core.Login] };
        var t = await StartAsync(s => s.Load(new Module("X") { Types = [door] }));
        await t.Do(null, s => s.Create(door, Id("A"), v => v.Set(Core.Name, "door").Set(Core.Login, "door")));
        await t.Do("ada", s => s.Create(Core.Account, Id("A"), v => v.Set(Core.Name, "keeper").Set(Core.Login, "door")));   // only accounts sign in
        var taken = await t.Fails(Why.Invalid, "ada", s => s.Create(Core.Account, Id("A"), v => v.Set(Core.Name, "new").Set(Core.Login, "boss"), Id("new")));
        Assert.IsTrue(taken is { Name: "Nodi.OwnLogin", Problems: [{ Node: var node }, { Name: "Nodi.InTheWay", Node: null }] } && node == Id("new"), taken.Message);     // boss is not named
        Assert.AreEqual("Nodi.LoginWithoutCapitals", (await t.Fails(Why.Invalid, "ada", s => s.Create(Core.Account, Id("A"), v => v.Set(Core.Name, "new").Set(Core.Login, "Boss")))).Name);
        Assert.AreEqual("Nodi.Required", (await t.Fails(Why.Invalid, "ada", s => s.Create(Core.Account, Id("A"), v => v.Set(Core.Name, "new")))).Name);
    }

    [TestMethod]
    public async Task An_auditor_sees_roles_and_accounts_and_roles_and_accounts_are_managed_apart()
    {
        var t = await StartAsync();
        await t.Do(null, s =>
        {
            AddAccount(s, "A", "audit", "ann", ["A"], Core.SeeAccess.Name, LiveView.Name);
            AddAccount(s, "A", "desk", "dan", ["A"], Core.ManageAccounts.Name, LiveView.Name);
        });
        Assert.AreEqual("olga", t.Read("ann").Get(Id("olga")).Get(Core.Login));
        Assert.AreEqual("A", Names(t.Read("ann").Get(Id("operator")).Get(Core.Nodes)));
        await t.Fails(Why.Forbidden, "ann", s => s.Set(Id("olga"), Core.Enabled, false));
        await t.Do("dan", s => s.Create(Core.Account, Id("A"), v => v.Set(Core.Name, "new").Set(Core.Login, "new").Put(Core.Roles, Id("operator"))));
        await t.Fails(Why.Forbidden, "dan", s => s.Set(Id("operator"), Core.Name, "x"));
    }

    [TestMethod]
    public async Task Who_deletes_an_ambit_needs_all_that_its_roles_and_accounts_can_do_and_is_told_only_of_those_they_see()
    {
        var t = await StartAsync();
        var hidden = await t.Fails(Why.Conflict, "tom", s => s.Delete(Id("A")));   // max and ada can do more than tom, who does not see accounts
        Assert.IsTrue(hidden is { Name: "Nodi.InTheWay", Problems: [{ Node: null }] }, hidden.Message);
        Assert.IsTrue(t.Exists("ada"));

        await t.Do(null, s => { AddRole(s, "north", "lead", ["north"], Core.SeeAccess.Name); s.Put(Id("tom"), Core.Roles, Id("lead")); });
        var seen = await t.Fails(Why.Forbidden, "tom", s => s.Delete(Id("A")));
        Assert.AreEqual("ada admin manager max", Sorted(seen.Problems.Select(p => p.Node!.Value)));

        await t.Do(null, s => AddAccount(s, "B", "viewer", "vic", ["B"], LiveView.Name));
        await t.Do("tom", s => s.Delete(Id("B")));   // tom can do everything that vic can
        Assert.IsFalse(t.Exists("vic") || t.Exists("viewer"));

        await t.Do("boss", s => s.Delete(Id("A")));
        Assert.IsFalse(t.Exists("ada"));
        Assert.AreEqual("Nodi.Disabled", Assert.ThrowsExactly<Refused>(() => t.Read("ada")).Name);
    }
}
