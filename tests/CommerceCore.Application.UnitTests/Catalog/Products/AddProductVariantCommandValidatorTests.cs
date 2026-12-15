using CommerceCore.Application.Catalog.Products.Commands.AddProductVariant;
using CommerceCore.Domain.Catalog.Attributes.ValueObjects;
using FluentValidation.TestHelper;

namespace CommerceCore.Application.UnitTests.Catalog.Products;

public sealed class AddProductVariantCommandValidatorTests
{
    private const string ScaleMessage =
        "Price cannot have more than 4 decimal places.";

    private const string SkuCharacterMessage =
        "SKU can contain only ASCII letters, digits, '-', '_' and '.'.";

    private readonly AddProductVariantCommandValidator _validator = new();

    [Theory]
    [InlineData("LAMP-1.A_B")]
    [InlineData("lamp-1")]
    public void AddProductVariantCommandValidator_ValidSku_HasNoError(string sku)
    {
        // Lower case passes because VariantSku.Create upper-cases the SKU.
        TestValidationResult<AddProductVariantCommand> result =
            _validator.TestValidate(ValidCommand() with { Sku = sku });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void AddProductVariantCommandValidator_EmptyProductId_HasError()
    {
        TestValidationResult<AddProductVariantCommand> result =
            _validator.TestValidate(ValidCommand() with { ProductId = Guid.Empty });

        result.ShouldHaveValidationErrorFor(command => command.ProductId)
            .WithErrorMessage("Product ID cannot be empty.")
            .Only();
    }

    [Fact]
    public void AddProductVariantCommandValidator_EmptySku_HasNotEmptyError()
    {
        // The charset rule also fails for an empty SKU today. S2-APP-06
        // (roadmap R1.2) stops that, so only the NotEmpty failure is pinned.
        TestValidationResult<AddProductVariantCommand> result =
            _validator.TestValidate(ValidCommand() with { Sku = "" });

        result.ShouldHaveValidationErrorFor(command => command.Sku)
            .WithErrorCode("NotEmptyValidator");
    }

    [Fact]
    public void AddProductVariantCommandValidator_SkuOf128Characters_HasNoError()
    {
        TestValidationResult<AddProductVariantCommand> result =
            _validator.TestValidate(
                ValidCommand() with { Sku = new string('A', 128) });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void AddProductVariantCommandValidator_SkuLongerThan128Characters_HasMaximumLengthError()
    {
        // As for the empty SKU, the extra charset failure (S2-APP-06) is
        // not pinned.
        TestValidationResult<AddProductVariantCommand> result =
            _validator.TestValidate(
                ValidCommand() with { Sku = new string('A', 129) });

        result.ShouldHaveValidationErrorFor(command => command.Sku)
            .WithErrorCode("MaximumLengthValidator");
    }

    [Theory]
    [InlineData("LAMP 1")]
    [InlineData("LAMP/1")]
    [InlineData("LAMP\u018F")]
    public void AddProductVariantCommandValidator_SkuWithInvalidCharacter_HasError(
        string sku)
    {
        TestValidationResult<AddProductVariantCommand> result =
            _validator.TestValidate(ValidCommand() with { Sku = sku });

        result.ShouldHaveValidationErrorFor(command => command.Sku)
            .WithErrorMessage(SkuCharacterMessage)
            .Only();
    }

    [Fact]
    public void AddProductVariantCommandValidator_ScaleFour_HasNoError()
    {
        TestValidationResult<AddProductVariantCommand> result =
            _validator.TestValidate(ValidCommand() with { PriceAmount = 1.0001m });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void AddProductVariantCommandValidator_ScaleFive_HasError()
    {
        TestValidationResult<AddProductVariantCommand> result =
            _validator.TestValidate(ValidCommand() with { PriceAmount = 1.00001m });

        result.ShouldHaveValidationErrorFor(command => command.PriceAmount)
            .WithErrorMessage(ScaleMessage)
            .Only();
    }

    [Fact]
    public void AddProductVariantCommandValidator_NegativePrice_HasError()
    {
        TestValidationResult<AddProductVariantCommand> result =
            _validator.TestValidate(ValidCommand() with { PriceAmount = -0.01m });

        result.ShouldHaveValidationErrorFor(command => command.PriceAmount)
            .WithErrorCode("GreaterThanOrEqualValidator")
            .Only();
    }

    [Fact]
    public void AddProductVariantCommandValidator_LowerCaseCurrency_HasNoError()
    {
        TestValidationResult<AddProductVariantCommand> result =
            _validator.TestValidate(ValidCommand() with { Currency = "azn" });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData("")]
    [InlineData("AZ")]
    [InlineData("A1N")]
    public void AddProductVariantCommandValidator_InvalidCurrency_HasError(
        string currency)
    {
        TestValidationResult<AddProductVariantCommand> result =
            _validator.TestValidate(ValidCommand() with { Currency = currency });

        result.ShouldHaveValidationErrorFor(command => command.Currency)
            .Only();
    }

    [Fact]
    public void AddProductVariantCommandValidator_NullOptions_HasError()
    {
        TestValidationResult<AddProductVariantCommand> result =
            _validator.TestValidate(ValidCommand() with { Options = null! });

        result.ShouldHaveValidationErrorFor(command => command.Options)
            .WithErrorCode("NotNullValidator")
            .Only();
    }

    private static AddProductVariantCommand ValidCommand() => new(
        ProductId: Guid.NewGuid(),
        Sku: "LAMP-1.A_B",
        PriceAmount: 24.5m,
        Currency: "AZN",
        Options: AttributeValueBag.Empty,
        IsDefault: false);
}
