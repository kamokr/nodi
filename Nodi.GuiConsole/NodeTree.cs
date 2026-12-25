using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Nodi.GuiConsole;

/// <summary>A node as the tree shows it. Its children are made when it is first expanded.</summary>
public sealed class TreeItem : ObservableObject
{
    private string _label;
    private bool _hasUnrealizedChildren, _isExpanded;

    internal TreeItem(Uuid id, string type, string label) => (Id, Type, _label) = (id, type, label);

    /// <summary>The node's id.</summary>
    public Uuid Id { get; }

    /// <summary>The name of the node's type.</summary>
    public string Type { get; }

    /// <summary>The glyph of the node's type: Nodi's own types have one each, and the types of modules share one.</summary>
    public string Glyph => GlyphOf(Type);

    /// <param name="type">The name of a type. Null: it is not known.</param>
    internal static string GlyphOf(string? type) => type switch
    {
        "Nodi.Root" => "\uE80F",
        "Nodi.Ambit" => "\uE8B7",
        "Nodi.Role" => "\uE8D7",
        "Nodi.Account" => "\uE77B",
        _ => "\uE7C3",
    };

    /// <summary>What the tree shows for the node.</summary>
    public string Label
    {
        get => _label;
        internal set => SetProperty(ref _label, value);
    }

    /// <summary>Whether the node has children that the tree has not made yet.</summary>
    public bool HasUnrealizedChildren
    {
        get => _hasUnrealizedChildren;
        internal set => SetProperty(ref _hasUnrealizedChildren, value);
    }

    /// <summary>Whether the tree shows its children.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    /// <summary>Its children, in their order, once they are made.</summary>
    public ObservableCollection<TreeItem> Children { get; } = [];

    /// <summary>Whether its children are made.</summary>
    internal bool Realized { get; set; }

    /// <inheritdoc/>
    public override string ToString() => Label;
}

/// <summary>
/// Which nodes the tree shows. The root and the ambits are always among them, because roles and accounts are placed under them. Each other node
/// is shown by <see cref="All"/> and by exactly one of the other filters.
/// </summary>
public enum TreeFilter
{
    /// <summary>Every node that the account sees.</summary>
    All,

    /// <summary>The root, the ambits and the roles, with what is under the roles.</summary>
    Roles,

    /// <summary>The root, the ambits and the accounts, with what is under the accounts, such as the personal nodes of a module.</summary>
    Accounts,

    /// <summary>Every node but the roles and the accounts, and what is under them.</summary>
    Nodes,
}

/// <summary>A node that a search found, with the labels of the nodes above it.</summary>
internal sealed record Found(Uuid Id, string Label, string Path)
{
    public override string ToString() => Path.Length == 0 ? Label : $"{Label}  ·  {Path}";
}

/// <summary>
/// The tree of the nodes in a copy, which follows the copy: the root, and below each node that has been expanded the children that the filter shows,
/// ordered by their type's place in the description and then by label.
/// </summary>
internal sealed class NodeTree
{
    private static readonly StringComparer Labels = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    private readonly Dictionary<Uuid, TreeItem> _shown = [];
    private TreeFilter _filter;

    public NodeTree(Reader copy)
    {
        Copy = copy;
        SyncRoot();   // every account that is enabled sees the root (V2)
    }

    /// <summary>The copy that the tree shows.</summary>
    public Reader Copy { get; private set; }

    /// <summary>Which nodes the tree shows. When it changes, the items that remain keep their children and stay expanded.</summary>
    public TreeFilter Filter
    {
        get => _filter;
        set
        {
            if (_filter == value)
                return;
            _filter = value;
            foreach (var root in Roots)
                Refilter(root);
        }
    }

    /// <summary>The root, while the copy has one.</summary>
    public ObservableCollection<TreeItem> Roots { get; } = [];

    /// <summary>The item of a node, if the tree shows it.</summary>
    public TreeItem? Find(Uuid id) => _shown.GetValueOrDefault(id);

    /// <summary>The label of a node (Type descriptions, "What a client does with it"): its <c>Nodi.Name</c>, or if it has none or an empty one, its type's display name.</summary>
    public static string LabelOf(Node node) => node.Get(Core.Name) is { Length: > 0 } name ? name : node.Type.DisplayName;

    /// <summary>Makes the children of an item.</summary>
    public void Expand(TreeItem item)
    {
        if (item.Realized || Copy.Find(item.Id) is not { } node)
            return;
        item.Realized = true;
        Resync(item, node);
    }

    /// <summary>Follows the copy to a later one.</summary>
    /// <param name="changes">The change messages between the two.</param>
    /// <param name="newCopy">Whether the later copy replaced the earlier one after a lost connection, so that the changes say nothing about what is gone.</param>
    /// <returns>The nodes whose facts changed, or that are gone, with what was below them.</returns>
    public IReadOnlySet<Uuid> Update(Reader copy, IEnumerable<Change> changes, bool newCopy)
    {
        var old = Copy;
        Copy = copy;
        HashSet<Uuid> touched = [];
        if (newCopy)
            AddWithBelow(old, Core.RootId, touched);   // everything in a copy is below the root (V2)
        foreach (var change in changes)
        {
            foreach (var fact in change.Facts)
                touched.Add(fact.Node);
            foreach (var gone in change.Gone)
                AddWithBelow(old, gone, touched);   // what is below it goes with it
        }
        HashSet<Uuid> parents = [];   // whose children may have changed, in number, order or label
        foreach (var id in touched)
        {
            if (old.Find(id)?.Parent is { } before)
                parents.Add(before.Id);
            if (copy.Find(id)?.Parent is { } after)
                parents.Add(after.Id);
        }
        SyncRoot();
        foreach (var id in touched.Concat(parents).Distinct().ToList())
        {
            if (!_shown.TryGetValue(id, out var item) || copy.Find(id) is not { } node)
                continue;   // not shown, or gone: its parent removes it
            item.Label = LabelOf(node);
            if (!parents.Contains(id) && !newCopy)
                continue;
            if (item.Realized)
                Resync(item, node);
            else
                item.HasUnrealizedChildren = node.Children.Any(Shows);
        }
        return touched;
    }

    /// <summary>The filter other than <see cref="TreeFilter.All"/> that shows a node: that of the role or the account that it is or is under, and otherwise <see cref="TreeFilter.Nodes"/>.</summary>
    public static TreeFilter FilterOf(Node node)
    {
        for (var at = node; at is not null; at = at.Parent)
        {
            if (at.Type.Name == Core.Role.Name)
                return TreeFilter.Roles;
            if (at.Type.Name == Core.Account.Name)
                return TreeFilter.Accounts;
        }
        return TreeFilter.Nodes;
    }

    /// <summary>Whether the filter lets the tree show a node among its parent's children.</summary>
    private bool Shows(Node node) => _filter == TreeFilter.All || node.Type.Name == Core.Ambit.Name || FilterOf(node) == _filter;

    /// <summary>Makes the children of an item, and those of the items below it that were made, the ones that the filter shows.</summary>
    private void Refilter(TreeItem item)
    {
        if (Copy.Find(item.Id) is not { } node)
            return;   // gone: the next update removes it
        if (!item.Realized)
        {
            item.HasUnrealizedChildren = node.Children.Any(Shows);
            return;
        }
        Resync(item, node);
        foreach (var child in item.Children)
            Refilter(child);
    }

    /// <summary>The root, if the copy has one: the copy of an account that is disabled is empty.</summary>
    private void SyncRoot()
    {
        var root = Copy.Find(Core.RootId);
        if (root is null && Roots.Count > 0)
        {
            Forget(Roots[0]);
            Roots.Clear();
        }
        else if (root is not null && Roots.Count == 0)
            Roots.Add(ItemOf(root, LabelOf(root)));
    }

    private static void AddWithBelow(Reader copy, Uuid id, HashSet<Uuid> into)
    {
        into.Add(id);
        foreach (var child in copy.Find(id)?.Children ?? [])
            AddWithBelow(copy, child.Id, into);
    }

    /// <summary>Expands the nodes above a node, so that the tree shows it.</summary>
    /// <returns>Its item. Null: the copy does not have it, or the filter hides it or a node above it, and nothing is expanded.</returns>
    public TreeItem? Reveal(Uuid id)
    {
        List<Node> path = [];
        for (var node = Copy.Find(id); node is not null; node = node.Parent)
            path.Add(node);
        path.Reverse();
        if (path.Skip(1).Any(n => !Shows(n)))
            return null;
        TreeItem? item = null;
        foreach (var step in path)
        {
            item = (item?.Children ?? Roots).FirstOrDefault(i => i.Id == step.Id);
            if (item is null)
                return null;
            if (step.Id != id)
            {
                Expand(item);
                item.IsExpanded = true;
            }
        }
        return item;
    }

    /// <summary>The nodes whose labels contain the text, in the order of the tree, breadth first.</summary>
    /// <param name="only">Null: any node. Otherwise only the nodes that it accepts, and with no text, each of them.</param>
    /// <param name="all">Whether it finds the nodes that the filter hides too.</param>
    public IReadOnlyList<Found> Search(string text, int most, Func<Node, bool>? only = null, bool all = false)
    {
        List<Found> found = [];
        if ((string.IsNullOrWhiteSpace(text) && only is null) || Copy.Find(Core.RootId) is not { } root)
            return found;
        var (compare, wanted) = (CultureInfo.CurrentCulture.CompareInfo, text.Trim());
        Queue<(Node Node, string Path)> next = new([(root, "")]);
        while (next.TryDequeue(out var at) && found.Count < most)
        {
            var label = LabelOf(at.Node);
            if ((only?.Invoke(at.Node) ?? true) && compare.IndexOf(label, wanted, CompareOptions.IgnoreCase) >= 0)
                found.Add(new Found(at.Node.Id, label, at.Path));
            var path = at.Path.Length == 0 ? label : $"{at.Path} › {label}";
            foreach (var child in Ordered(at.Node, all))
                next.Enqueue((child.Node, path));
        }
        return found;
    }

    /// <summary>Makes the item's children those of the node, in their order, keeping the items that remain.</summary>
    private void Resync(TreeItem item, Node node)
    {
        var desired = Ordered(node);
        var keep = desired.Select(d => d.Node.Id).ToHashSet();
        var children = item.Children;
        for (var i = children.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(children[i].Id))
            {
                Forget(children[i]);
                children.RemoveAt(i);
            }
        }
        for (var i = 0; i < desired.Count; i++)
        {
            var (child, label) = desired[i];
            if (i < children.Count && children[i].Id == child.Id)
            {
                children[i].Label = label;
                continue;
            }
            var at = -1;
            for (var j = i + 1; j < children.Count && at < 0; j++)
                if (children[j].Id == child.Id)
                    at = j;
            if (at >= 0)
            {
                children.Move(at, i);
                children[i].Label = label;
            }
            else
                children.Insert(i, ItemOf(child, label));
        }
        item.HasUnrealizedChildren = false;
    }

    /// <summary>The children of a node that the filter shows, or with <paramref name="all"/> each of them, in the order of the tree.</summary>
    private List<(Node Node, string Label)> Ordered(Node node, bool all = false) => InOrder(Copy, node.Children.Where(c => all || Shows(c)));

    /// <summary>Nodes with the same parent and their labels, ordered by their type's place in the description and then by label.</summary>
    public static List<(Node Node, string Label)> InOrder(Reader copy, IEnumerable<Node> nodes)
    {
        var description = Description.Of(copy.Schema);
        return [.. nodes.Select(c => (Node: c, Label: LabelOf(c)))
            .OrderBy(c => description.OrderOf(c.Node.Type.Name))
            .ThenBy(c => c.Label, Labels)
            .ThenBy(c => c.Node.Id.ToString(), StringComparer.Ordinal)];
    }

    private TreeItem ItemOf(Node node, string label)
    {
        var item = new TreeItem(node.Id, node.Type.Name, label) { HasUnrealizedChildren = node.Children.Any(Shows) };
        _shown[node.Id] = item;
        return item;
    }

    private void Forget(TreeItem item)
    {
        _shown.Remove(item.Id);
        foreach (var child in item.Children)
            Forget(child);
    }
}
