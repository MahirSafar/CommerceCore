using CommerceCore.Application.Catalog.Products.Commands.ChangeProductName;
using FluentValidation.TestHelper;

namespace CommerceCore.Application.UnitTests.Catalog.Products;

public sealed class ChangeProductNameCommandValidatorTests
{
    private readonly ChangeProductNameCommandValidator _validator = new();

    [Fact]
    public void ChangeProductNameCommandValidator_ValidCommand_HasNoError()
    {
        TestValidationResult<ChangeProductNameCommand> result =
            _validator.TestValidate(ValidCommand());

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void ChangeProductNameCommandValidator_EmptyProductId_HasError()
    {
        TestValidationResult<ChangeProductNameCommand> result =
            _validator.TestValidate(ValidCommand() with { ProductId = Guid.Empty });

        result.ShouldHaveValidationErrorFor(command => command.ProductId)
            .WithErrorCode("NotEmptyValidator")
            .Only();
    }

    [Theory]
    [InlineData("")]
    [InlineData("en_US")]
    [InlineData("xx-!!")]
    public void ChangeProductNameCommandValidator_InvalidDefaultLanguage_HasError(
        string defaultLanguage)
    {
        // Only the key is pinned. R4.6 (S2-QUAL-02) replaces the copied
        // pattern with the LanguageCode rule, which changes code and message.
        TestValidationResult<ChangeProductNameCommand> result =
            _validator.TestValidate(
                ValidCommand() with { DefaultLanguage = defaultLanguage });

        result.ShouldHaveValidationErrorFor(command => command.DefaultLanguage);
    }

    [Fact]
    public void ChangeProductNameCommandValidator_EmptyNameTranslations_HasError()
    {
        TestValidationResult<ChangeProductNameCommand> result =
            _validator.TestValidate(
                ValidCommand() with
                {
                    NameTranslations = new Dictionary<string, string>(),
                });

        result.ShouldHaveValidationErrorFor(command => command.NameTranslations)
            .WithErrorCode("NotEmptyValidator");
    }

    [Fact]
    public void ChangeProductNameCommandValidator_InvalidTranslationKey_HasError()
    {
        TestValidationResult<ChangeProductNameCommand> result =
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
    public void ChangeProductNameCommandValidator_DuplicateLanguageCaseInsensitive_HasError()
    {
        TestValidationResult<ChangeProductNameCommand> result =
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
    public void ChangeProductNameCommandValidator_MissingDefaultTranslation_HasError()
    {
        TestValidationResult<ChangeProductNameCommand> result =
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
    public void ChangeProductNameCommandValidator_NameLongerThan200Characters_HasError()
    {
        TestValidationResult<ChangeProductNameCommand> result =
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

    private static ChangeProductNameCommand ValidCommand() => new(
        ProductId: Guid.NewGuid(),
        DefaultLanguage: "en",
        NameTranslations: new Dictionary<string, string>
        {
            ["en"] = "Desk lamp",
            ["az"] = "Lampa",
        });
}
