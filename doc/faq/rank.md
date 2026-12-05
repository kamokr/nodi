A **rank** is how Strom keeps the order of an ordered list of references, the `Refs` shape. A channel group's list of channels is one example.

**The problem it solves.** Each element of a `Refs` is its own cell (F1). If order were stored as positions 0, 1, 2…, inserting at the front would renumber every element. That means many writes, conflicts with anyone editing the list at the same time, and big messages to followers.

**How it works** ([values and names, W13](../strom_values_and_names.md#ranks)):
- Each element's cell holds a short string, its rank, such as `"V00000Ab3x"`.
- Elements are sorted by comparing ranks character by character. Ties are broken by node id.
- There is **always another rank between two**, because no rank ends in the lowest digit `0`. Between `"A"` and `"B"` there's `"AV"`, between `"A"` and `"AV"` there's `"AF"`, and so on.
- So inserting or moving an element writes **one cell**, that element's own. Nothing else changes.

The general technique is called *fractional indexing*.

**Who makes them.** Only the server. A client says "at the end", "before X" or "after X", and the server computes the rank in [Rank.cs](../../Strom/Facts/Rank.cs). A rank has:
- **6 characters for the position**, spaced out so that about 100,000 elements can be added at either end before ranks get longer;
- **4 characters taken from the node's id**, so two people who insert different nodes at the same spot at the same moment don't get identical ranks.

**For clients:** sort by rank as plain strings and never compute one ([values and names, Ranks](../strom_values_and_names.md#ranks)).

`Refs<T>` is the variant where each element holds a value of its own, such as a position on a video wall, instead of a rank ([core reference, Properties](../strom_core_reference.md#properties)).