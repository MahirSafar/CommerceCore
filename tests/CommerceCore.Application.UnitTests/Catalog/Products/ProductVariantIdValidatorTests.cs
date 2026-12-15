using CommerceCore.Application.Catalog.Products.Commands.ActivateProductVariant;
using CommerceCore.Application.Catalog.Products.Commands.DeactivateProductVariant;
using CommerceCore.Application.Catalog.Products.Commands.SetProductDefaultVariant;
using FluentValidation.TestHelper;

namespace CommerceCore.Application.UnitTests.Catalog.Products;

// The variant commands validate two route ids. Each id is emptied on its
// own, so a rule bound to the wrong member fails a test.
public sealed class ProductVariantIdValidatorTests
{
    [Fact]
    public void ActivateProductVariantCommandValidator_EmptyProductId_HasError()
    {
        TestValidationResult<ActivateProductVariantCommand> result =
            new ActivateProductVariantCommandValidator().TestValidate(
                new ActivateProductVariantCommand(Guid.Empty, Guid.NewGuid()));

        result.ShouldHaveValidationErrorFor(command => command.ProductId)
            .WithErrorCode("NotEmptyValidator")
            .Only();
    }

    [Fact]
    public void ActivateProductVariantCommandValidator_EmptyProductVariantId_HasError()
    {
        TestValidationResult<ActivateProductVariantCommand> result =
            new ActivateProductVariantCommandValidator().TestValidate(
                new ActivateProductVariantCommand(Guid.NewGuid(), Guid.Empty));

        result.ShouldHaveValidationErrorFor(command => command.ProductVariantId)
            .WithErrorCode("NotEmptyValidator")
            .Only();
    }

    [Fact]
    public void ActivateProductVariantCommandValidator_NonEmptyIds_HasNoError()
    {
        TestValidationResult<ActivateProductVariantCommand> result =
            new ActivateProductVariantCommandValidator().TestValidate(
                new ActivateProductVariantCommand(Guid.NewGuid(), Guid.NewGuid()));

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void DeactivateProductVariantCommandValidator_EmptyProductId_HasError()
    {
        TestValidationResult<DeactivateProductVariantCommand> result =
            new DeactivateProductVariantCommandValidator().TestValidate(
                new DeactivateProductVariantCommand(Guid.Empty, Guid.NewGuid()));

        result.ShouldHaveValidationErrorFor(command => command.ProductId)
            .WithErrorCode("NotEmptyValidator")
            .Only();
    }

    [Fact]
    public void DeactivateProductVariantCommandValidator_EmptyProductVariantId_HasError()
    {
        TestValidationResult<DeactivateProductVariantCommand> result =
            new DeactivateProductVariantCommandValidator().TestValidate(
                new DeactivateProductVariantCommand(Guid.NewGuid(), Guid.Empty));

        result.ShouldHaveValidationErrorFor(command => command.ProductVariantId)
            .WithErrorCode("NotEmptyValidator")
            .Only();
    }

    [Fact]
    public void DeactivateProductVariantCommandValidator_NonEmptyIds_HasNoError()
    {
        TestValidationResult<DeactivateProductVariantCommand> result =
            new DeactivateProductVariantCommandValidator().TestValidate(
                new DeactivateProductVariantCommand(Guid.NewGuid(), Guid.NewGuid()));

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void SetProductDefaultVariantCommandValidator_EmptyProductId_HasError()
    {
        TestValidationResult<SetProductDefaultVariantCommand> result =
            new SetProductDefaultVariantCommandValidator().TestValidate(
                new SetProductDefaultVariantCommand(Guid.Empty, Guid.NewGuid()));

        result.ShouldHaveValidationErrorFor(command => command.ProductId)
            .WithErrorCode("NotEmptyValidator")
            .Only();
    }

    [Fact]
    public void SetProductDefaultVariantCommandValidator_EmptyProductVariantId_HasError()
    {
        TestValidationResult<SetProductDefaultVariantCommand> result =
            new SetProductDefaultVariantCommandValidator().TestValidate(
                new SetProductDefaultVariantCommand(Guid.NewGuid(), Guid.Empty));

        result.ShouldHaveValidationErrorFor(command => command.ProductVariantId)
            .WithErrorCode("NotEmptyValidator")
            .Only();
    }

    [Fact]
    public void SetProductDefaultVariantCommandValidator_NonEmptyIds_HasNoError()
    {
        TestValidationResult<SetProductDefaultVariantCommand> result =
            new SetProductDefaultVariantCommandValidator().TestValidate(
                new SetProductDefaultVariantCommand(Guid.NewGuid(), Guid.NewGuid()));

        result.ShouldNotHaveAnyValidationErrors();
    }
}
