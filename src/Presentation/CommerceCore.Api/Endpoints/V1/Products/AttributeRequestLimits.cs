using System.Text.Json;

namespace CommerceCore.Api.Endpoints.V1.Products;

internal static class AttributeRequestLimits
{
    public const int MaximumAttributes = 50;

    public static bool HasTooManyAttributes(JsonElement value)
    {
        using JsonElement.ObjectEnumerator properties =
            value.EnumerateObject();

        for (int count = 0; count <= MaximumAttributes; count++)
        {
            if (!properties.MoveNext())
            {
                return false;
            }
        }

        return true;
    }

    public static bool HasExactlyTwoProperties(
        JsonElement value,
        string firstName,
        string secondName)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        using JsonElement.ObjectEnumerator properties =
            value.EnumerateObject();

        if (!properties.MoveNext())
        {
            return false;
        }

        JsonProperty first = properties.Current;

        if (!properties.MoveNext())
        {
            return false;
        }

        JsonProperty second = properties.Current;

        if (properties.MoveNext())
        {
            return false;
        }

        return (first.NameEquals(firstName) && second.NameEquals(secondName)) ||
               (first.NameEquals(secondName) && second.NameEquals(firstName));
    }
}
