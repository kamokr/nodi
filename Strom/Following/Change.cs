namespace Strom;

/// <summary>The difference between what a follower's earlier messages have described and what there is now.</summary>
/// <param name="Sequence">The commit that the copy has reached with this.</param>
/// <param name="Gone">Nodes that are no longer there, each with everything under it in the copy. They are removed before the facts are applied.</param>
/// <param name="Facts">New and changed facts. Without JSON: the fact is no longer there. For a secret, an account receives <c>true</c>, and what it may do on a node (V5) are elements of <c>Strom.May</c>.</param>
/// <param name="Signals">Those of the commits in between, in their order.</param>
/// <param name="SignalsLost">The follower was too far behind, and signals may have been missed.</param>
public sealed record Change(long Sequence, IReadOnlyList<Uuid> Gone, IReadOnlyList<Fact> Facts, IReadOnlyList<SentSignal> Signals, bool SignalsLost)
{
    internal bool IsEmpty => Gone.Count + Facts.Count + Signals.Count == 0 && !SignalsLost;
}
