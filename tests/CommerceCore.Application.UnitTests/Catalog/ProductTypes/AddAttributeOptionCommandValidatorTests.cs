using CommerceCore.Application.Catalog.ProductTypes.Commands.AddAttributeOption;
using FluentValidation.TestHelper;

namespace CommerceCore.Application.UnitTests.Catalog.ProductTypes;

public sealed class AddAttributeOptionCommandValidatorTests
{
    private const string CodeMessage =
        "Option code must be lowercase kebab-case, such as " +
        "'space-black', 'medium', or '250g'.";

    private readonly AddAttributeOptionCommandValidator _validator = new();

    [Theory]
    [InlineData("space-black")]
    [InlineData("medium")]
    [InlineData("250g")]
    public void AddAttributeOptionCommandValidator_ValidCode_HasNoError(string code)
    {
        TestValidationResult<AddAttributeOptionCommand> result =
            _validator.TestValidate(ValidCommand() with { Code = code });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void AddAttributeOptionCommandValidator_EmptyProductTypeId_HasError()
    {
        TestValidationResult<AddAttributeOptionCommand> result =
            _validator.TestValidate(ValidCommand() with { ProductTypeId = Guid.Empty });

        result.ShouldHaveValidationErrorFor(command => command.ProductTypeId)
            .WithErrorCode("NotEqualValidator")
            .Only();
    }

    [Fact]
    public void AddAttributeOptionCommandValidator_EmptyAttributeDefinitionId_HasError()
    {
        TestValidationResult<AddAttributeOptionCommand> result =
            _validator.TestValidate(
                ValidCommand() with { AttributeDefinitionId = Guid.Empty });

        result.ShouldHaveValidationErrorFor(command => command.AttributeDefinitionId)
            .WithErrorCode("NotEqualValidator")
            .Only();
    }

    [Fact]
    public void AddAttributeOptionCommandValidator_EmptyCode_HasNotEmptyError()
    {
        // The format rule also fails for an empty code, because the rule has
        // no cascade. Only the NotEmpty failure is pinned.
        TestValidationResult<AddAttributeOptionCommand> result =
            _validator.TestValidate(ValidCommand() with { Code = "" });

        result.ShouldHaveValidationErrorFor(command => command.Code)
            .WithErrorCode("NotEmptyValidator");
    }

    [Theory]
    [InlineData("Space-Black")]
    [InlineData("space_black")]
    [InlineData("space black")]
    [InlineData("-black")]
    [InlineData("black-")]
    public void AddAttributeOptionCommandValidator_InvalidCode_HasError(string code)
    {
        TestValidationResult<AddAttributeOptionCommand> result =
            _validator.TestValidate(ValidCommand() with { Code = code });

        result.ShouldHaveValidationErrorFor(command => command.Code)
            .WithErrorMessage(CodeMessage)
            .Only();
    }

    [Fact]
    public void AddAttributeOptionCommandValidator_CodeOf64Characters_HasNoError()
    {
        TestValidationResult<AddAttributeOptionCommand> result =
            _validator.TestValidate(
                ValidCommand() with { Code = new string('a', 64) });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void AddAttributeOptionCommandValidator_CodeLongerThan64Characters_HasError()
    {
        // The rule reuses the format message, which does not mention the
        // 64-character limit, so the test pins the failing rule, not the text.
        TestValidationResult<AddAttributeOptionCommand> result =
            _validator.TestValidate(
                ValidCommand() with { Code = new string('a', 65) });

        result.ShouldHaveValidationErrorFor(command => command.Code)
            .WithErrorCode("PredicateValidator")
            .Only();
    }

    [Fact]
    public void AddAttributeOptionCommandValidator_NegativeDisplayOrder_HasError()
    {
        TestValidationResult<AddAttributeOptionCommand> result =
            _validator.TestValidate(ValidCommand() with { DisplayOrder = -1 });

        result.ShouldHaveValidationErrorFor(command => command.DisplayOrder)
            .WithErrorCode("GreaterThanOrEqualValidator")
            .Only();
    }

    private static AddAttributeOptionCommand ValidCommand() => new(
        ProductTypeId: Guid.NewGuid(),
        AttributeDefinitionId: Guid.NewGuid(),
        Code: "space-black",
        DisplayOrder: 0);
}
