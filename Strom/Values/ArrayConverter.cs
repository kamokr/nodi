using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Strom;

/// <summary>Serializes and deserializes arrays, and refuses <c>null</c> in them (W7): .NET does not check the elements of an array against its type.</summary>
internal sealed class ArrayConverter : JsonConverterFactory
{
    public override bool CanConvert(Type type) => ValueTypes.IsArray(type);

    public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options)
        => (JsonConverter)Activator.CreateInstance(typeof(Of<>).MakeGenericType(type.GetGenericArguments()))!;

    private sealed class Of<T> : JsonConverter<ImmutableArray<T>>
    {
        public override ImmutableArray<T> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray)
                throw new JsonException();
            var converter = (JsonConverter<T>)options.GetConverter(typeof(T));
            var elements = ImmutableArray.CreateBuilder<T>();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                elements.Add(reader.TokenType == JsonTokenType.Null ? throw new JsonException() : converter.Read(ref reader, typeof(T), options)!);
            return elements.DrainToImmutable();
        }

        public override void Write(Utf8JsonWriter writer, ImmutableArray<T> array, JsonSerializerOptions options)
        {
            if (array.IsDefault)
                throw new JsonException();
            var converter = (JsonConverter<T>)options.GetConverter(typeof(T));
            writer.WriteStartArray();
            foreach (var element in array)
                converter.Write(writer, element ?? throw new JsonException(), options);
            writer.WriteEndArray();
        }
    }
}
