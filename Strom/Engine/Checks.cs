namespace Strom;

/// <summary>Whether what someone gives fits what is declared.</summary>
internal static class Checks
{
    /// <summary>Of arguments, results and what signals tell.</summary>
    /// <param name="of">Whose they are.</param>
    /// <param name="reader">For whom the nodes they name must be there. Null: for no one; what is not there for whoever gets them is left out.</param>
    /// <param name="needed">What is needed on these nodes, unless the property says it.</param>
    public static IEnumerable<Problem> OfValues(string of, IReadOnlyList<Property> declared, Values values, Reader? reader, Permission? needed)
    {
        foreach (var unknown in values.Facts.All.Select(f => f.Property).Distinct().Where(name => declared.All(p => p.Name != name)))
            yield return Refusals.NoProperty(null, of, unknown);
        foreach (var property in declared)
        {
            foreach (var limit in property.Limits.Where(l => l.Broken(values) > 0))
                yield return Refusals.Broken(null, property, limit);
            if (reader is null || property is not IReference reference)
                continue;
            foreach (var target in property.HasElements ? values.Facts.Elements(property.Name).Keys.Select(k => k.Node) : values.HeldIn(property) is { } held ? [held.Target] : [])
            {
                foreach (var problem in OfTarget(null, property, target, reader, reference.Needs ?? needed))
                    yield return problem;
            }
        }
    }

    /// <summary>N5.</summary>
    /// <param name="id">The node that names it, if one does.</param>
    public static IEnumerable<Problem> OfTarget(Uuid? id, Property property, Uuid target, Reader reader, Permission? needed)
        => !reader.Contains(target) ? [Refusals.NotFound(target, property)]
            : reader.MembersOf(target) is { } type && !((IReference)property).Allows(type.Type) ? [Refusals.WrongTarget(id, property, target, type.Type)]
            : needed is not null && !reader.Holds(target, needed) ? [Refusals.MayNot(target, $"Naming it in {property}", needed, property)]
            : [];
}
