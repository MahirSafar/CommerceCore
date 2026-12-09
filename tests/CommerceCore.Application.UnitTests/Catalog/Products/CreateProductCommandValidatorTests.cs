using CommerceCore.Application.Catalog.Products.Commands.CreateProduct;
using FluentValidation.TestHelper;

namespace CommerceCore.Application.UnitTests.Catalog.Products;

public sealed class CreateProductCommandValidatorTests
{
    private const string ScaleMessage =
        "Price cannot have more than 4 decimal places.";

    private readonly CreateProductCommandValidator _validator = new();

    [Fact]
    public void CreateProductCommandValidator_ValidCommand_HasNoError()
    {
        TestValidationResult<CreateProductCommand> result =
            _validator.TestValidate(ValidCommand());

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void CreateProductCommandValidator_EmptyProductTypeId_HasError()
    {
        TestValidationResult<CreateProductCommand> result =
            _validator.TestValidate(
                ValidCommand() with { ProductTypeId = Guid.Empty });

        result.ShouldHaveValidationErrorFor(command => command.ProductTypeId)
            .WithErrorMessage("Product type ID cannot be empty.")
            .Only();
    }

    [Fact]
    public void CreateProductCommandValidator_ScaleFour_HasNoError()
    {
        TestValidationResult<CreateProductCommand> result =
            _validator.TestValidate(ValidCommand() with { PriceAmount = 1.0001m });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void CreateProductCommandValidator_ScaleFive_HasError()
    {
        TestValidationResult<CreateProductCommand> result =
            _validator.TestValidate(ValidCommand() with { PriceAmount = 1.00001m });

        result.ShouldHaveValidationErrorFor(command => command.PriceAmount)
            .WithErrorMessage(ScaleMessage)
            .Only();
    }

    [Fact]
    public void CreateProductCommandValidator_NegativePrice_HasError()
    {
        TestValidationResult<CreateProductCommand> result =
            _validator.TestValidate(ValidCommand() with { PriceAmount = -0.01m });

        result.ShouldHaveValidationErrorFor(command => command.PriceAmount)
            .WithErrorCode("GreaterThanOrEqualValidator")
            .Only();
    }

    [Fact]
    public void CreateProductCommandValidator_LowerCaseCurrency_HasNoError()
    {
        TestValidationResult<CreateProductCommand> result =
            _validator.TestValidate(ValidCommand() with { Currency = "azn" });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData("")]
    [InlineData("AZ")]
    [InlineData("A1N")]
    public void CreateProductCommandValidator_InvalidCurrency_HasError(
        string currency)
    {
        TestValidationResult<CreateProductCommand> result =
            _validator.TestValidate(ValidCommand() with { Currency = currency });

        result.ShouldHaveValidationErrorFor(command => command.Currency)
            .Only();
    }

    [Theory]
    [InlineData("")]
    [InlineData("en_US")]
    [InlineData("xx-!!")]
    public void CreateProductCommandValidator_InvalidDefaultLanguage_HasError(
        string defaultLanguage)
    {
        // Only the key is pinned. R4.6 (S2-QUAL-02) replaces the copied
        // pattern with the LanguageCode rule, which changes code and message.
        TestValidationResult<CreateProductCommand> result =
            _validator.TestValidate(
                ValidCommand() with { DefaultLanguage = defaultLanguage });

        result.ShouldHaveValidationErrorFor(command => command.DefaultLanguage);
    }

    [Fact]
    public void CreateProductCommandValidator_EmptyNameTranslations_HasError()
    {
        TestValidationResult<CreateProductCommand> result =
            _validator.TestValidate(
                ValidCommand() with
                {
                    NameTranslations = new Dictionary<string, string>(),
                });

        result.ShouldHaveValidationErrorFor(command => command.NameTranslations)
            .WithErrorCode("NotEmptyValidator");
    }

    [Fact]
    public void CreateProductCommandValidator_InvalidTranslationKey_HasError()
    {
        // Without the Custom rule this key would reach LanguageCode.Create
        // in the handler instead of becoming a 400.
        TestValidationResult<CreateProductCommand> result =
            _validator.TestValidate(
                ValidCommand() with
                {
                    NameTranslations = new Dictionary<string, string>
                    {
                        ["en"] = "Desk lamp",
                        ["xx-!!"] = "Lampa",
                    },
                });

        result.ShouldHaveValidationErrorFor(command => command.NameTranslations)
            .WithErrorMessage("'xx-!!' is not a valid language code.")
            .Only();
    }

    [Fact]
    public void CreateProductCommandValidator_DuplicateLanguageCaseInsensitive_HasError()
    {
        TestValidationResult<CreateProductCommand> result =
            _validator.TestValidate(
                ValidCommand() with
                {
                    NameTranslations = new Dictionary<string, string>
                    {
                        ["en"] = "Desk lamp",
                        ["EN"] = "Desk lamp",
                    },
                });

        result.ShouldHaveValidationErrorFor(command => command.NameTranslations)
            .WithErrorMessage("Duplicate translation exists for 'en'.")
            .Only();
    }

    [Fact]
    public void CreateProductCommandValidator_MissingDefaultTranslation_HasError()
    {
        TestValidationResult<CreateProductCommand> result =
            _validator.TestValidate(
                ValidCommand() with
                {
                    DefaultLanguage = "az",
                    NameTranslations = new Dictionary<string, string>
                    {
                        ["en"] = "Desk lamp",
                    },
                });

        result.ShouldHaveValidationErrorFor(command => command.NameTranslations)
            .WithErrorMessage("A translation for the default language is required.")
            .Only();
    }

    [Fact]
    public void CreateProductCommandValidator_NameLongerThan200Characters_HasError()
    {
        TestValidationResult<CreateProductCommand> result =
            _validator.TestValidate(
                ValidCommand() with
                {
                    NameTranslations = new Dictionary<string, string>
                    {
                        ["en"] = new string('a', 201),
                    },
                });

        result.ShouldHaveValidationErrorFor(command => command.NameTranslations)
            .WithErrorMessage("Translation for 'en' cannot exceed 200 characters.")
            .Only();
    }

    [Fact]
    public void CreateProductCommandValidator_NameOf200Characters_HasNoError()
    {
        TestValidationResult<CreateProductCommand> result =
            _validator.TestValidate(
                ValidCommand() with
                {
                    NameTranslations = new Dictionary<string, string>
                    {
                        ["en"] = new string('a', 200),
                    },
                });

        result.ShouldNotHaveAnyValidationErrors();
    }

    private static CreateProductCommand ValidCommand() => new(
        ProductTypeId: Guid.NewGuid(),
        DefaultLanguage: "en",
        NameTranslations: new Dictionary<string, string>
        {
            ["en"] = "Desk lamp",
            ["az"] = "Lampa",
        },
        PriceAmount: 19.99m,
        Currency: "AZN");
}
