using CommerceCore.Application.Catalog.ProductTypes.Commands.CreateProductType;
using FluentValidation.TestHelper;

namespace CommerceCore.Application.UnitTests.Catalog.ProductTypes;

public sealed class CreateProductTypeCommandValidatorTests
{
    private const string CodeMessage =
        "Product type code must be lowercase snake_case, start with a letter, " +
        "end with a letter or digit, and be at most 64 characters.";

    private readonly CreateProductTypeCommandValidator _validator = new();

    [Fact]
    public void CreateProductTypeCommandValidator_ValidCommand_HasNoError()
    {
        TestValidationResult<CreateProductTypeCommand> result =
            _validator.TestValidate(ValidCommand());

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void CreateProductTypeCommandValidator_NonEmptyParentProductTypeId_HasNoError()
    {
        TestValidationResult<CreateProductTypeCommand> result =
            _validator.TestValidate(
                ValidCommand() with { ParentProductTypeId = Guid.NewGuid() });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void CreateProductTypeCommandValidator_EmptyParentProductTypeId_HasError()
    {
        TestValidationResult<CreateProductTypeCommand> result =
            _validator.TestValidate(
                ValidCommand() with { ParentProductTypeId = Guid.Empty });

        result.ShouldHaveValidationErrorFor(command => command.ParentProductTypeId)
            .WithErrorMessage("Parent product type ID cannot be empty.")
            .Only();
    }

    [Fact]
    public void CreateProductTypeCommandValidator_EmptyCode_HasNotEmptyError()
    {
        // The format rule also fails for an empty code, because the rule has
        // no cascade. Only the NotEmpty failure is pinned.
        TestValidationResult<CreateProductTypeCommand> result =
            _validator.TestValidate(ValidCommand() with { Code = "" });

        result.ShouldHaveValidationErrorFor(command => command.Code)
            .WithErrorCode("NotEmptyValidator");
    }

    [Theory]
    [InlineData("Desk_Lamps")]
    [InlineData("desk-lamps")]
    [InlineData("desk lamps")]
    [InlineData("1desk_lamps")]
    [InlineData("desk_lamps_")]
    public void CreateProductTypeCommandValidator_InvalidCode_HasError(string code)
    {
        TestValidationResult<CreateProductTypeCommand> result =
            _validator.TestValidate(ValidCommand() with { Code = code });

        result.ShouldHaveValidationErrorFor(command => command.Code)
            .WithErrorMessage(CodeMessage)
            .Only();
    }

    [Fact]
    public void CreateProductTypeCommandValidator_CodeOf64Characters_HasNoError()
    {
        TestValidationResult<CreateProductTypeCommand> result =
            _validator.TestValidate(
                ValidCommand() with { Code = new string('a', 64) });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void CreateProductTypeCommandValidator_CodeLongerThan64Characters_HasError()
    {
        TestValidationResult<CreateProductTypeCommand> result =
            _validator.TestValidate(
                ValidCommand() with { Code = new string('a', 65) });

        result.ShouldHaveValidationErrorFor(command => command.Code)
            .WithErrorMessage(CodeMessage)
            .Only();
    }

    private static CreateProductTypeCommand ValidCommand() => new(
        Code: "desk_lamps",
        ParentProductTypeId: null,
        IsAssignable: true);
}
