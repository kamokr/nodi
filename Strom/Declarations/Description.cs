using System.Buffers;
using System.Collections.Immutable;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Strom;

/// <summary>Writes the JSON from which clients learn what the loaded modules declare (T1 to T4), with every list in the order of the declarations.</summary>
internal sealed class Description(Utf8JsonWriter json)
{
    public static string Of(Schema schema)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            new Description(json).Write(schema);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private void Write(Schema schema)
    {
        json.WriteStartObject();
        WriteAll("permissions", schema.Modules.SelectMany(m => m.Permissions), Write);
        WriteAll("types", schema.Modules.SelectMany(m => m.Types).Select(t => schema.Find(t)!), Write);
        json.WriteEndObject();
    }

    private void Write(Permission permission)
    {
        WriteNames(permission.Name, permission.DisplayName);
        WriteNamesOf("implies", permission.Implies.Select(p => p.Name));
    }

    private void Write(Members members)
    {
        var type = members.Type;
        WriteNames(type.Name, type.DisplayName);
        WriteNamesOf("under", type.Under().Select(t => t.Name));
        json.WriteString("manage", type.Manage.Name);
        WriteIf(type.Memory, "memory");
        WriteAll("properties", members.Properties, p => Write(p, needs: Permission.Anyone, ofType: true));
        WriteAll("rules", members.Rules, r =>
        {
            json.WriteString("name", r.Name);
            json.WriteString("text", r.Text);
        });
        WriteAll("actions", members.Actions, Write);
        WriteAll("signals", members.Signals, Write);
    }

    private void Write(NodeAction action)
    {
        WriteNames(action.Name, action.DisplayName);
        json.WriteString("permission", action.Permission.Name);
        WriteAll("when", action.When, c =>
        {
            json.WriteString("property", c.Property.Name);
            json.WriteStartArray("values");
            foreach (var value in c.Values)
                json.WriteRawValue(value, skipInputValidation: true);
            json.WriteEndArray();
        });
        WriteAll("arguments", action.Arguments, p => Write(p, needs: action.Permission));
        WriteAll("results", action.Results, p => Write(p));
    }

    private void Write(Signal signal)
    {
        WriteNames(signal.Name, signal.DisplayName);
        json.WriteString("permission", signal.Permission.Name);
        WriteAll("payload", signal.Payload, p => Write(p));
    }

    /// <param name="needs">The permission that a writer needs on a node to refer to it, if the property names none. Null: no account writes the property.</param>
    /// <param name="ofType">Whether it is a property of a type, which nodes hold.</param>
    private void Write(Property property, Permission? needs = null, bool ofType = false)
    {
        WriteNames(property.Name, property.DisplayName);
        json.WriteString("shape", property switch { Ref => "ref", IReference => "refs", { HasElements: true } => "map", _ => "property" });
        if (property.ValueType is { } type)
        {
            json.WritePropertyName("value_type");
            WriteValueType(type, []);
        }
        if (ofType)
        {
            json.WriteString("read", property.Read!.Name);
            json.WriteString("write", property.Write!.Name);
        }
        if (property is IReference reference)
        {
            if (needs is not null)
                json.WriteString("needs", (reference.Needs ?? needs).Name);
            if (reference.Targets.Types is { } to)
                WriteNamesOf("to", to.Select(t => t.Name));
        }
        if (ofType)
        {
            WriteIf(property is Ref { Essential: true }, "essential");
            WriteIf(property.Memory, "memory");
        }
        foreach (var limit in property.Limits)   // Strom.MaxLength is described as max_length, and so on
        {
            json.WritePropertyName(JsonNamingPolicy.SnakeCaseLower.ConvertName(limit.Name["Strom.".Length..]));
            JsonSerializer.Serialize(json, limit.Setting, StromJson.Options);
        }
    }

    /// <summary>T4.</summary>
    /// <param name="around">The records around the value, the innermost first.</param>
    private void WriteValueType(Type type, ImmutableStack<Type> around)
    {
        if (ValueTypes.NameOf(type) is { } single)
        {
            json.WriteStringValue(single);
            return;
        }
        json.WriteStartObject();
        if (type.IsEnum)
        {
            var members = type.GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (Field: f, Json: JsonSerializer.Serialize(f.GetValue(null), type, StromJson.Options)));
            WriteAll("enum", members.DistinctBy(m => m.Json), m =>   // members with the same value have one name in JSON, that of the first
            {
                json.WritePropertyName("name");
                json.WriteRawValue(m.Json, skipInputValidation: true);
                json.WriteString("display_name", DisplayNameOf(m.Field));
            });
        }
        else if (ValueTypes.IsArray(type))
        {
            json.WritePropertyName("array");
            WriteValueType(type.GetGenericArguments()[0], around);
        }
        else if (around.Contains(type))
        {
            json.WriteNumber("enclosing", around.TakeWhile(t => t != type).Count() + 1);
        }
        else
        {
            WriteAll("record", ValueTypes.MembersOf(StromJson.Options.GetTypeInfo(type)), m =>
            {
                WriteNames(m.Name, DisplayNameOf((MemberInfo)m.AttributeProvider!, m.AssociatedParameter?.AttributeProvider));
                json.WritePropertyName("value_type");
                WriteValueType(Nullable.GetUnderlyingType(m.PropertyType) ?? m.PropertyType, around.Push(type));
                WriteIf(m.IsGetNullable && m.IsSetNullable, "nullable");   // .NET refuses null where either is false
            });
        }
        json.WriteEndObject();
    }

    /// <summary>The one that a module gives a member of a record or an enum with <c>[Display(Name = …)]</c>, or else one derived from the member's name.</summary>
    /// <param name="parameter">The parameter that declares the member of a positional record. The attribute can be on it instead.</param>
    private static string DisplayNameOf(MemberInfo member, ICustomAttributeProvider? parameter = null)
        => new[] { member, parameter }.SelectMany(d => d?.GetCustomAttributes(typeof(DisplayAttribute), inherit: false) ?? []).Select(a => ((DisplayAttribute)a).Name).FirstOrDefault(n => n is not null)
            ?? Names.Display(member.Name);

    // ---- what several of them have ----

    private void WriteNames(string name, string displayName)
    {
        json.WriteString("name", name);
        json.WriteString("display_name", displayName);
    }

    private void WriteIf(bool holds, string name)
    {
        if (holds)
            json.WriteBoolean(name, true);
    }

    private void WriteNamesOf(string name, IEnumerable<string> names)
    {
        json.WriteStartArray(name);
        foreach (var one in names)
            json.WriteStringValue(one);
        json.WriteEndArray();
    }

    /// <summary>A list of objects, each with the members that <paramref name="write"/> writes.</summary>
    private void WriteAll<T>(string name, IEnumerable<T> all, Action<T> write)
    {
        json.WriteStartArray(name);
        foreach (var one in all)
        {
            json.WriteStartObject();
            write(one);
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }
}
