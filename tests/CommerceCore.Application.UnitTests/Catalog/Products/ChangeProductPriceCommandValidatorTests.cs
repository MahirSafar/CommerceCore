using CommerceCore.Application.Catalog.Products.Commands.ChangeProductPrice;
using FluentValidation.TestHelper;

namespace CommerceCore.Application.UnitTests.Catalog.Products;

public sealed class ChangeProductPriceCommandValidatorTests
{
    private const string ScaleMessage =
        "Price cannot have more than 4 decimal places.";

    private readonly ChangeProductPriceCommandValidator _validator = new();

    [Fact]
    public void ChangeProductPriceCommandValidator_ValidCommand_HasNoError()
    {
        TestValidationResult<ChangeProductPriceCommand> result =
            _validator.TestValidate(ValidCommand());

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void ChangeProductPriceCommandValidator_EmptyProductId_HasError()
    {
        TestValidationResult<ChangeProductPriceCommand> result =
            _validator.TestValidate(ValidCommand() with { ProductId = Guid.Empty });

        result.ShouldHaveValidationErrorFor(command => command.ProductId)
            .WithErrorCode("NotEmptyValidator")
            .Only();
    }

    [Fact]
    public void ChangeProductPriceCommandValidator_ScaleFour_HasNoError()
    {
        TestValidationResult<ChangeProductPriceCommand> result =
            _validator.TestValidate(ValidCommand() with { PriceAmount = 1.0001m });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void ChangeProductPriceCommandValidator_ScaleFive_HasError()
    {
        TestValidationResult<ChangeProductPriceCommand> result =
            _validator.TestValidate(ValidCommand() with { PriceAmount = 1.00001m });

        result.ShouldHaveValidationErrorFor(command => command.PriceAmount)
            .WithErrorMessage(ScaleMessage)
            .Only();
    }

    [Fact]
    public void ChangeProductPriceCommandValidator_NegativePrice_HasError()
    {
        TestValidationResult<ChangeProductPriceCommand> result =
            _validator.TestValidate(ValidCommand() with { PriceAmount = -0.01m });

        result.ShouldHaveValidationErrorFor(command => command.PriceAmount)
            .WithErrorCode("GreaterThanOrEqualValidator")
            .Only();
    }

    [Fact]
    public void ChangeProductPriceCommandValidator_LowerCaseCurrency_HasNoError()
    {
        TestValidationResult<ChangeProductPriceCommand> result =
            _validator.TestValidate(ValidCommand() with { Currency = "azn" });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData("")]
    [InlineData("AZ")]
    [InlineData("A1N")]
    public void ChangeProductPriceCommandValidator_InvalidCurrency_HasError(
        string currency)
    {
        TestValidationResult<ChangeProductPriceCommand> result =
            _validator.TestValidate(ValidCommand() with { Currency = currency });

        result.ShouldHaveValidationErrorFor(command => command.Currency)
            .Only();
    }

    private static ChangeProductPriceCommand ValidCommand() => new(
        ProductId: Guid.NewGuid(),
        PriceAmount: 19.99m,
        Currency: "AZN");
}
