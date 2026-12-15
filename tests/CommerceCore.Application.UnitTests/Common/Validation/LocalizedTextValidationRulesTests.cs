using CommerceCore.Application.Common.Validation;
using FluentValidation;
using FluentValidation.TestHelper;

namespace CommerceCore.Application.UnitTests.Common.Validation;

// FluentValidation 12 keeps ValidationContext<T>.Failures internal, so a bare
// context cannot be inspected. The helper runs instead inside an
// InlineValidator with one Custom rule, the way the product validators call it.
public sealed class LocalizedTextValidationRulesTests
{
    private const string TranslationsProperty = "Translations";

    private const int MaximumTextLength = 10;

    [Fact]
    public void LocalizedTextValidationRules_ValidTranslations_AddsNoFailure()
    {
        TestValidationResult<LocalizedTextInput> result = Validate(
            "en",
            new Dictionary<string, string>
            {
                ["en"] = "Desk lamp",
                ["az"] = "Lampa",
            });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void LocalizedTextValidationRules_NullTranslations_AddsNoFailure()
    {
        // The NotNull rule of each validator reports a missing dictionary;
        // the helper only skips it.
        TestValidationResult<LocalizedTextInput> result = Validate("en", null);

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData("xx-!!")]
    [InlineData("e")]
    [InlineData("en_US")]
    [InlineData("   ")]
    public void LocalizedTextValidationRules_InvalidKey_AddsFailure(string key)
    {
        TestValidationResult<LocalizedTextInput> result = Validate(
            "en",
            new Dictionary<string, string>
            {
                ["en"] = "Desk lamp",
                [key] = "Lampa",
            });

        result.ShouldHaveValidationErrorFor(TranslationsProperty)
            .WithErrorMessage($"'{key}' is not a valid language code.")
            .Only();
    }

    [Theory]
    [InlineData("en", "EN", "en")]
    [InlineData("en-us", "en-US", "en-US")]
    public void LocalizedTextValidationRules_DuplicateLanguageCaseInsensitive_AddsFailure(
        string firstKey,
        string secondKey,
        string normalizedLanguage)
    {
        // Both keys normalize to the same language code, so the second one
        // is a duplicate although the dictionary keys differ.
        TestValidationResult<LocalizedTextInput> result = Validate(
            firstKey,
            new Dictionary<string, string>
            {
                [firstKey] = "Desk lamp",
                [secondKey] = "Desk lamp",
            });

        result.ShouldHaveValidationErrorFor(TranslationsProperty)
            .WithErrorMessage(
                $"Duplicate translation exists for '{normalizedLanguage}'.")
            .Only();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void LocalizedTextValidationRules_BlankTranslation_AddsFailure(
        string translation)
    {
        TestValidationResult<LocalizedTextInput> result = Validate(
            "en",
            new Dictionary<string, string> { ["en"] = translation });

        result.ShouldHaveValidationErrorFor(TranslationsProperty)
            .WithErrorMessage("Translation for 'en' cannot be empty.")
            .Only();
    }

    [Fact]
    public void LocalizedTextValidationRules_TranslationLongerThanMaximum_AddsFailure()
    {
        TestValidationResult<LocalizedTextInput> result = Validate(
            "en",
            new Dictionary<string, string>
            {
                ["en"] = new string('a', MaximumTextLength + 1),
            });

        result.ShouldHaveValidationErrorFor(TranslationsProperty)
            .WithErrorMessage(
                $"Translation for 'en' cannot exceed {MaximumTextLength} characters.")
            .Only();
    }

    [Fact]
    public void LocalizedTextValidationRules_MaximumLengthAfterTrimming_AddsNoFailure()
    {
        // The length is measured after trimming, so the surrounding spaces
        // do not count against the maximum.
        TestValidationResult<LocalizedTextInput> result = Validate(
            "en",
            new Dictionary<string, string>
            {
                ["en"] = "  " + new string('a', MaximumTextLength) + "  ",
            });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void LocalizedTextValidationRules_MissingDefaultTranslation_AddsFailure()
    {
        TestValidationResult<LocalizedTextInput> result = Validate(
            "az",
            new Dictionary<string, string> { ["en"] = "Desk lamp" });

        result.ShouldHaveValidationErrorFor(TranslationsProperty)
            .WithErrorMessage("A translation for the default language is required.")
            .Only();
    }

    [Theory]
    [InlineData("EN", "en")]
    [InlineData("en-us", "en-US")]
    public void LocalizedTextValidationRules_DefaultLanguageInAnotherCase_AddsNoFailure(
        string defaultLanguage,
        string key)
    {
        TestValidationResult<LocalizedTextInput> result = Validate(
            defaultLanguage,
            new Dictionary<string, string> { [key] = "Desk lamp" });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void LocalizedTextValidationRules_SeveralInvalidTranslations_AddsOneFailureEach()
    {
        // The helper reports every problem instead of stopping at the first.
        TestValidationResult<LocalizedTextInput> result = Validate(
            "en",
            new Dictionary<string, string>
            {
                ["en"] = new string('a', MaximumTextLength + 1),
                ["xx-!!"] = "Lampa",
                ["az"] = " ",
            });

        Assert.Equal(3, result.Errors.Count);
        result.ShouldHaveValidationErrorFor(TranslationsProperty)
            .WithErrorMessage(
                $"Translation for 'en' cannot exceed {MaximumTextLength} characters.");
        result.ShouldHaveValidationErrorFor(TranslationsProperty)
            .WithErrorMessage("'xx-!!' is not a valid language code.");
        result.ShouldHaveValidationErrorFor(TranslationsProperty)
            .WithErrorMessage("Translation for 'az' cannot be empty.");
    }

    private static TestValidationResult<LocalizedTextInput> Validate(
        string? defaultLanguage,
        Dictionary<string, string>? translations)
    {
        InlineValidator<LocalizedTextInput> validator = new();

        validator.RuleFor(input => input)
            .Custom((input, context) =>
                LocalizedTextValidationRules.Validate(
                    input.DefaultLanguage,
                    input.Translations,
                    context,
                    TranslationsProperty,
                    MaximumTextLength));

        return validator.TestValidate(
            new LocalizedTextInput(defaultLanguage, translations));
    }

    private sealed record LocalizedTextInput(
        string? DefaultLanguage,
        Dictionary<string, string>? Translations);
}
