namespace Nodi;

/// <summary>M3: finds what does not fit in a module.</summary>
internal static class ModuleCheck
{
    /// <summary>The first module that does not fit among the others, and why. Where two modules use the same name, it is the later one. Null: all fit.</summary>
    public static (int At, IReadOnlyList<string> Problems)? FirstThatDoesNotFit(IReadOnlyList<Module> modules, Func<NodeAction, bool> isHandled)
    {
        var names = EveryNode.Names.ToDictionary(n => n, object (n) => n);
        for (var at = 0; at < modules.Count; at++)
        {
            var check = new OfModule(modules[at], modules, names, isHandled);
            check.Run();
            if (check.Problems.Count > 0)
                return (at, [.. check.Problems.Distinct()]);
        }
        return null;
    }

    /// <remarks>Declarations are compared by reference here: another one with the name of a loaded one is not that one.</remarks>
    private sealed class OfModule(Module module, IReadOnlyList<Module> modules, Dictionary<string, object> names, Func<NodeAction, bool> isHandled)
    {
        private readonly HashSet<object> _types = new(modules.SelectMany(m => m.Types), ReferenceEqualityComparer.Instance);
        private readonly HashSet<object> _permissions = new([.. modules.SelectMany(m => m.Permissions), Permission.Anyone, Permission.Nobody, Permission.Self], ReferenceEqualityComparer.Instance);

        public List<string> Problems { get; } = [];

        public void Run()
        {
            if (!Names.IsValid(module.Name) || module.Name.Contains('.'))
                Problems.Add($"{module}: a module's name consists of letters and digits, and starts with a capital letter");
            Once(module.Name, module);
            foreach (var permission in module.Permissions)
            {
                Own(permission.Name);
                Once(permission.Name, permission);
                Problems.AddRange(permission.Implies.Where(i => !module.Permissions.Contains(i, ReferenceEqualityComparer.Instance)).Select(i => $"{permission}: implies {i}, which is not one of {module}"));
            }
            foreach (var type in module.Types)
            {
                Own(type.Name);
                Once(type.Name, type);
                Loaded(type.Name, type.Under());
                Loaded(type.Name, type.Read, type.Manage);
                Check(type, type.Properties, type.Rules, type.Actions, type.Signals);
                Twice(type, type.Properties, []);
                if (!type.Memory)
                {
                    var needed = type.Under().Concat(type.Properties.OfType<Ref>().Where(r => r.Essential).SelectMany(r => r.To?.Invoke() ?? []));
                    Problems.AddRange(needed.Where(t => t.Memory).Select(t => $"{type}: is stored, but {t}, which it cannot exist without, is not stored"));
                }
            }
            foreach (var extension in module.Extensions)
            {
                var what = $"The extension of {extension.Of}";
                Loaded(what, [extension.Of]);
                Loaded(what, extension.Read, extension.Manage);
                Check(extension.Of, extension.Properties, extension.Rules, extension.Actions, extension.Signals);
                Twice(extension.Of, extension.Properties, extension.Of.Properties.Concat(modules.SelectMany(m => m.Extensions).TakeWhile(e => e != extension).Where(e => e.Of == extension.Of).SelectMany(e => e.Properties)));
                Problems.AddRange(extension.Properties.Where(p => p.Required && !p.HasInitial)
                    .Select(p => $"{p}: is required, but has no initial value for whoever creates a {extension.Of} without knowing {module}"));
                if (!extension.Of.Memory)
                {
                    Problems.AddRange(extension.Properties.OfType<Ref>().Where(r => r.Essential).SelectMany(r => r.To?.Invoke() ?? []).Where(t => t.Memory)
                        .Select(t => $"{extension.Of}: is stored, but {t}, which it cannot exist without, is not stored"));
                }
            }
        }

        private IEnumerable<Property> PropertiesOf(NodeType type) => type.Properties.Concat(modules.SelectMany(m => m.Extensions).Where(e => e.Of == type).SelectMany(e => e.Properties));

        private void Check(NodeType type, IReadOnlyList<Property> properties, IReadOnlyList<Rule> rules, IReadOnlyList<NodeAction> actions, IReadOnlyList<Signal> signals)
        {
            Check(properties, type.Memory ? $"a {type}, which is Memory," : null);
            foreach (var rule in rules)
                Shared(rule.Name, rule);
            foreach (var action in actions)
            {
                Shared(action.Name, action);
                Loaded(action.Name, action.Permission);
                Check(action.Arguments);
                Check(action.Results, "what an action returns");
                Problems.AddRange(action.When.Where(c => PropertiesOf(type).All(p => p.Name != c.Property.Name)).Select(c => $"{action}: depends on {c.Property}, which {type} does not have"));
                Problems.AddRange(action.When.Where(c => c.Property.ValueType == typeof(Secret)).Select(c => $"{action}: depends on {c.Property}, which holds secrets, and clients receive the values that it requires"));
                Problems.AddRange(action.When.Where(c => c.Property.HoldsFiles).Select(c => $"{action}: depends on {c.Property}, which holds files, whose ids the server generates"));
                if (!isHandled(action))
                    Problems.Add($"{action}: has no handler");
            }
            foreach (var signal in signals)
            {
                Shared(signal.Name, signal);
                Loaded(signal.Name, signal.Permission);
                Check(signal.Payload, "a signal");
            }
        }

        /// <param name="noFilesIn">What the properties belong to, if that names no files (Files' B2).</param>
        private void Check(IReadOnlyList<Property> properties, string? noFilesIn = null)
        {
            foreach (var property in properties)
            {
                // types and modules share properties, each with its own settings, but a name has one shape and one type of value
                Shared(property.Name, property.GetType());
                Loaded(property.Name, property.Read, property.Write, (property as IReference)?.Needs);
                Loaded(property.Name, (property as IReference)?.Targets.Types ?? (IEnumerable<NodeType>)[]);
                Problems.AddRange(property.Problems().Select(p => $"{property}: {p}"));
                if (noFilesIn is not null && property.HoldsFiles)
                    Problems.Add($"{property}: holds files, and {noFilesIn} names none");
            }
        }

        private void Twice(NodeType type, IEnumerable<Property> properties, IEnumerable<Property> others)
        {
            var has = others.Select(p => p.Name).ToHashSet();
            Problems.AddRange(properties.Where(p => !has.Add(p.Name)).Select(p => $"{type}: has {p} twice"));
        }

        // ---- names ----

        private void Own(string name)
        {
            if (!name.StartsWith(module.Name + ".", StringComparison.Ordinal))
                Problems.Add($"{name}: a name that {module} declares starts with {module} and a dot");
        }

        private void Once(string name, object meaning)
        {
            Valid(name);
            if (!names.TryAdd(name, meaning))
                Problems.Add($"{name}: the name is used twice");
        }

        private void Shared(string name, object meaning)
        {
            Valid(name);
            if (!names.TryAdd(name, meaning) && !ReferenceEquals(names[name], meaning))
                Problems.Add($"{name}: the name is used twice, for different things");
            if (!modules.Any(m => m.Name != name && Names.IsOf(name, m.Name)))
                Problems.Add($"{name}: its module is not loaded");
        }

        private void Valid(string name)
        {
            if (!Names.IsValid(name))
                Problems.Add($"{name}: a name consists of parts of letters and digits, each starting with a capital letter, separated by dots");
        }

        private void Loaded(string by, IEnumerable<NodeType> types) => Problems.AddRange(types.Where(t => !_types.Contains(t)).Select(t => $"{by}: {t} is not loaded"));

        private void Loaded(string by, params IEnumerable<Permission?> permissions)
            => Problems.AddRange(permissions.OfType<Permission>().Where(p => !_permissions.Contains(p)).Select(p => $"{by}: {p} is not loaded"));
    }
}
