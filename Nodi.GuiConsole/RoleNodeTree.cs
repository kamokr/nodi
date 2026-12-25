using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Nodi.GuiConsole;

/// <summary>What a row of a <see cref="RoleNodeTree"/> shows.</summary>
/// <param name="Note">Why the node is not in the tree, but after it. Null: it is in the tree.</param>
/// <param name="Level">How far below the top of the tree it is.</param>
/// <param name="Granted">Whether the role grants its permissions on the node. Null: not on the node itself, but on one below it.</param>
/// <param name="GrantedWith">The labels of the listed nodes above it, with which it is granted whether or not it is listed itself, the highest first.</param>
internal sealed record RoleNodeState(string Label, string? Note, int Level, bool HasChildren, bool IsExpanded, bool? Granted, string GrantedWith);

/// <summary>A node as a row of a <see cref="RoleNodeTree"/>.</summary>
internal sealed class RoleNodeRow(Uuid id, string glyph, RoleNodeState state) : ObservableObject
{
    private RoleNodeState _state = state;

    public Uuid Id { get; } = id;

    /// <summary>The glyph of the node's type.</summary>
    public string Glyph { get; } = glyph;

    public RoleNodeState State
    {
        get => _state;
        set => SetProperty(ref _state, value);
    }
}

/// <summary>
/// The nodes on which a role can grant its permissions, as a tree whose rows follow the copy and what the user edits. At the top is the node that
/// the role is under, because the role does not reach beyond it (A2). What is granted on a node is granted on everything under it (A1). Roles,
/// accounts and the nodes under them are not in the tree, because a role cannot list them (A1). The listed nodes that are not in the tree are after
/// it, so that the user can clear them.
/// </summary>
internal sealed class RoleNodeTree
{
    private readonly Uuid _place;
    private readonly RefsField _field;
    private readonly HashSet<Uuid> _expanded = [];
    private readonly List<NodeLink> _outside = [];   // the nodes after the tree, which stay when the user clears them, so that the user can tick them again
    private Reader _copy;

    /// <param name="place">The node that the role is under, which never changes (N1).</param>
    /// <param name="field">What the role lists, as the user edits it.</param>
    public RoleNodeTree(Reader copy, Uuid place, RefsField field)
    {
        (_copy, _place, _field) = (copy, place, field);
        _field.Reset += (_, _) => Start();
        _field.Edited += (_, _) => Sync();
        Start();
        Sync();
    }

    /// <summary>The nodes whose parents are expanded, each before those under it, and then the listed nodes that are not in the tree.</summary>
    public ObservableCollection<RoleNodeRow> Rows { get; } = [];

    /// <summary>Lists a node, or no longer lists it.</summary>
    public void Tick(Uuid id, bool listed)
        => _field.Hold(new NodeLink(id, _copy.Find(id) is { } node ? NodeTree.LabelOf(node) : Rows.FirstOrDefault(r => r.Id == id)?.State.Label ?? id.ToString()), listed);

    /// <summary>Expands a node, or collapses it.</summary>
    public void Toggle(Uuid id)
    {
        if (!_expanded.Remove(id))
            _expanded.Add(id);
        Sync();
    }

    /// <summary>Lists a node, unless it is granted already, and expands the nodes above it.</summary>
    /// <returns>The index of its row. Null: it is not in the tree.</returns>
    public int? Add(Uuid id)
    {
        if (!CanList(_place, _copy.Find(id)))
            return null;
        ExpandAbove(id);
        Sync();
        var at = Rows.TakeWhile(r => r.Id != id).Count();
        if (Rows[at].State.Granted != true)
            Tick(id, true);
        return at;
    }

    /// <summary>Follows the copy to a later one.</summary>
    /// <param name="touched">The nodes whose facts changed, or that are gone.</param>
    public void Update(Reader copy, IReadOnlySet<Uuid> touched)
    {
        var old = _copy;
        _copy = copy;
        if (touched.Any(id => !SameIn(old.Find(id), copy.Find(id))))
            Sync();

        static bool SameIn(Node? before, Node? after)
            => before is null || after is null ? before == after : before.Parent == after.Parent && NodeTree.LabelOf(before) == NodeTree.LabelOf(after);
    }

    /// <summary>Whether a node is the one that a role is under, or is under that one.</summary>
    public static bool Contains(Uuid place, Node? node)
    {
        for (; node is not null; node = node.Parent)
            if (node.Id == place)
                return true;
        return false;
    }

    /// <summary>Whether a role under this node can list the other node and reaches it, so that the tree has it: the kernel refuses a role that lists roles, accounts or nodes under them (A1).</summary>
    public static bool CanList(Uuid place, Node? node) => node is not null && NodeTree.FilterOf(node) == TreeFilter.Nodes && Contains(place, node);

    /// <summary>Expands the top and the nodes above each listed node, so that the user sees what the role lists.</summary>
    private void Start()
    {
        _outside.Clear();
        _expanded.Add(_place);
        foreach (var item in _field.Items)
            if (CanList(_place, _copy.Find(item.Id)))
                ExpandAbove(item.Id);
    }

    private void ExpandAbove(Uuid id)
    {
        for (var node = _copy.Find(id); node is not null && node.Id != _place; node = node.Parent)
            if (node.Parent is { } parent)
                _expanded.Add(parent.Id);
    }

    /// <summary>Makes the rows those of the copy, of what is expanded, and of what the role lists.</summary>
    private void Sync()
    {
        if (_copy.Find(_place) is not { } place)
            return;   // the role is gone with it
        var listed = _field.Items.Select(i => i.Id).ToHashSet();
        HashSet<Uuid> above = [];   // of the listed nodes
        foreach (var id in listed)
            for (var node = _copy.Find(id)?.Parent; node is not null && above.Add(node.Id); node = node.Parent) { }

        List<string> with = [];
        for (var node = place.Parent; node is not null; node = node.Parent)
            if (listed.Contains(node.Id))
                with.Insert(0, NodeTree.LabelOf(node));

        List<RoleNodeRow> rows = [];
        AddRows(place, NodeTree.LabelOf(place), 0, string.Join(", ", with));

        _outside.AddRange(_field.Items.Where(i => _outside.All(o => o.Id != i.Id) && !CanList(_place, _copy.Find(i.Id))));
        _outside.RemoveAll(o => CanList(_place, _copy.Find(o.Id)) || (_copy.Find(o.Id) is null && !listed.Contains(o.Id)));
        var under = NodeTree.LabelOf(place);
        foreach (var link in _outside)
        {
            var node = _copy.Find(link.Id);
            var note = node is null ? Strings.NodeGone
                : Contains(_place, node) ? Strings.RoleNodeNotListed
                : string.Format(System.Globalization.CultureInfo.CurrentCulture, Contains(node.Id, place) ? Strings.RoleNodeAbove : Strings.RoleNodeOutside, under);
            rows.Add(new RoleNodeRow(link.Id, TreeItem.GlyphOf(node?.Type.Name), new RoleNodeState(node is null ? link.Label : NodeTree.LabelOf(node), note, 0, false, false, listed.Contains(link.Id), "")));
        }
        Show(rows);

        void AddRows(Node node, string label, int level, string grantedWith)
        {
            var isListed = listed.Contains(node.Id);
            var expanded = _expanded.Contains(node.Id);
            var below = node.Children.Where(c => CanList(_place, c));
            var children = expanded ? NodeTree.InOrder(_copy, below) : [];
            bool? granted = isListed || grantedWith.Length > 0 ? true : above.Contains(node.Id) ? null : false;
            rows.Add(new RoleNodeRow(node.Id, TreeItem.GlyphOf(node.Type.Name), new RoleNodeState(label, null, level, expanded ? children.Count > 0 : below.Any(), expanded, granted, grantedWith)));
            var withBelow = !isListed ? grantedWith : grantedWith.Length > 0 ? $"{grantedWith}, {label}" : label;
            foreach (var (child, childLabel) in children)
                AddRows(child, childLabel, level + 1, withBelow);
        }
    }

    /// <summary>Makes the rows the desired ones, in their order, keeping those of the nodes that remain.</summary>
    private void Show(List<RoleNodeRow> desired)
    {
        var keep = desired.Select(d => d.Id).ToHashSet();
        for (var i = Rows.Count - 1; i >= 0; i--)
            if (!keep.Contains(Rows[i].Id))
                Rows.RemoveAt(i);
        var have = Rows.ToDictionary(r => r.Id);
        for (var i = 0; i < desired.Count; i++)
        {
            if (!have.TryGetValue(desired[i].Id, out var row))
            {
                Rows.Insert(i, desired[i]);
                continue;
            }
            if (Rows[i] != row)
                Rows.Move(Rows.IndexOf(row), i);
            row.State = desired[i].State;
        }
    }
}
