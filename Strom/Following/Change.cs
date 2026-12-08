namespace Strom;

/// <summary>The difference between what a follower was sent last and what there is now.</summary>
/// <param name="Sequence">The commit that the copy has reached with this.</param>
/// <param name="Gone">Nodes that are gone, each with all that is under it in the copy. They go before the facts come.</param>
/// <param name="Facts">New and different ones. Without JSON: the fact is gone. Of a secret, an account gets <c>true</c>, and what it may do on a node (V5) are elements of <c>Strom.May</c>.</param>
/// <param name="Signals">Those of the commits in between, in their order.</param>
/// <param name="SignalsLost">It was too far behind, and may have missed signals.</param>
public sealed record Change(long Sequence, IReadOnlyList<Uuid> Gone, IReadOnlyList<Fact> Facts, IReadOnlyList<SentSignal> Signals, bool SignalsLost)
{
    internal bool IsEmpty => Gone.Count + Facts.Count + Signals.Count == 0 && !SignalsLost;
}
