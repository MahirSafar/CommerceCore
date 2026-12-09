using CommerceCore.Application.Catalog.Products.Commands.SetProductSpecifications;
using CommerceCore.Domain.Catalog.ProductTypes.ValueObjects;
using FluentValidation.TestHelper;

namespace CommerceCore.Application.UnitTests.Catalog.Products;

public sealed class SetProductSpecificationsCommandValidatorTests
{
    private readonly SetProductSpecificationsCommandValidator _validator = new();

    [Theory]
    [InlineData(0)]
    [InlineData(50)]
    public void SetProductSpecificationsCommandValidator_AtMostFiftySpecifications_HasNoError(
        int count)
    {
        TestValidationResult<SetProductSpecificationsCommand> result =
            _validator.TestValidate(Command(Guid.NewGuid(), count));

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void SetProductSpecificationsCommandValidator_FiftyOneSpecifications_HasError()
    {
        TestValidationResult<SetProductSpecificationsCommand> result =
            _validator.TestValidate(Command(Guid.NewGuid(), 51));

        result.ShouldHaveValidationErrorFor(command => command.Specifications)
            .WithErrorMessage(
                "A product can contain at most 50 specification attributes.")
            .Only();
    }

    [Fact]
    public void SetProductSpecificationsCommandValidator_EmptyProductId_HasError()
    {
        TestValidationResult<SetProductSpecificationsCommand> result =
            _validator.TestValidate(Command(Guid.Empty, 1));

        result.ShouldHaveValidationErrorFor(command => command.ProductId)
            .WithErrorMessage("Product ID cannot be empty.")
            .Only();
    }

    private static SetProductSpecificationsCommand Command(
        Guid productId,
        int specificationCount)
    {
        // The validator only counts the entries, so every entry is the same
        // measurement under a distinct key.
        Dictionary<AttributeKey, ProductSpecificationInputValue> values = [];

        for (int index = 0; index < specificationCount; index++)
        {
            values.Add(
                AttributeKey.Create($"key_{index}"),
                new ProductSpecificationInputValue.Measurement(1m, "cm"));
        }

        return new SetProductSpecificationsCommand(
            productId,
            new ProductSpecificationsInput(values));
    }
}
