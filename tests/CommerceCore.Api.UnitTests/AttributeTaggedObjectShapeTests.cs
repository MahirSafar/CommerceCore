using System.Text.Json;
using CommerceCore.Api.Endpoints.V1.Products;
using FluentValidation;

namespace CommerceCore.Api.UnitTests;

public sealed class AttributeTaggedObjectShapeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parse_WithReversedTagAndValueOrder_AcceptsInput(
        bool parseOptions)
    {
        using JsonDocument document = JsonDocument.Parse(
            """
            {
              "color": {
                "v": "black",
                "t": "singleSelect"
              }
            }
            """);

        int count = ParseCount(document.RootElement, parseOptions);

        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData(
        false,
        """{"t":"singleSelect","t":"singleSelect","v":"black"}""")]
    [InlineData(
        true,
        """{"t":"singleSelect","t":"singleSelect","v":"black"}""")]
    [InlineData(
        false,
        """{"t":"singleSelect","v":"black","v":"white"}""")]
    [InlineData(
        true,
        """{"t":"singleSelect","v":"black","v":"white"}""")]
    [InlineData(
        false,
        """{"t":"singleSelect","v":"black","extra":true}""")]
    [InlineData(
        true,
        """{"t":"singleSelect","v":"black","extra":true}""")]
    public void Parse_WithInvalidTaggedObjectShape_RejectsInput(
        bool parseOptions,
        string taggedObject)
    {
        using JsonDocument document = JsonDocument.Parse(
            "{\"color\":" + taggedObject + "}");

        ValidationException exception =
            Assert.Throws<ValidationException>(
                () => ParseCount(document.RootElement, parseOptions));

        var failure = Assert.Single(exception.Errors);

        string prefix = parseOptions ? "options" : "specifications";

        Assert.Equal($"{prefix}.color", failure.PropertyName);
        Assert.Equal(
            $"{prefix}.value_invalid_shape",
            failure.ErrorCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parse_WithManyUnexpectedTaggedObjectMembers_RejectsInput(
        bool parseOptions)
    {
        string extraProperties = string.Join(
            ",",
            Enumerable.Range(0, 1000)
                .Select(index => $"\"extra_{index}\":0"));

        string json =
            "{\"color\":{\"t\":\"singleSelect\",\"v\":\"black\"," +
            extraProperties +
            "}}";

        using JsonDocument document = JsonDocument.Parse(json);

        ValidationException exception =
            Assert.Throws<ValidationException>(
                () => ParseCount(document.RootElement, parseOptions));

        var failure = Assert.Single(exception.Errors);

        string prefix = parseOptions ? "options" : "specifications";

        Assert.Equal($"{prefix}.color", failure.PropertyName);
        Assert.Equal(
            $"{prefix}.value_invalid_shape",
            failure.ErrorCode);
    }

    private static int ParseCount(
        JsonElement input,
        bool parseOptions) => parseOptions
        ? VariantOptionsRequestParser.Parse(input).Count
        : AttributeValueBagRequestParser.Parse(input).Count;
}
