using CommerceCore.Application.Catalog.Products.Commands.ActivateProduct;
using CommerceCore.Application.Catalog.Products.Commands.ArchiveProduct;
using CommerceCore.Application.Catalog.Products.Commands.DeactivateProduct;
using CommerceCore.Application.Catalog.Products.Commands.RestoreProduct;
using CommerceCore.Application.Catalog.Products.Queries.GetProductById;
using FluentValidation.TestHelper;

namespace CommerceCore.Application.UnitTests.Catalog.Products;

// The lifecycle commands and the get-by-id query validate one route id.
// Each validator gets an empty id that must fail and a real id that must
// pass, so both a dropped rule and a rule that rejects everything fail.
public sealed class ProductIdValidatorTests
{
    [Fact]
    public void ActivateProductCommandValidator_EmptyProductId_HasError()
    {
        TestValidationResult<ActivateProductCommand> result =
            new ActivateProductCommandValidator().TestValidate(
                new ActivateProductCommand(Guid.Empty));

        result.ShouldHaveValidationErrorFor(command => command.ProductId)
            .WithErrorCode("NotEmptyValidator")
            .Only();
    }

    [Fact]
    public void ActivateProductCommandValidator_NonEmptyProductId_HasNoError()
    {
        TestValidationResult<ActivateProductCommand> result =
            new ActivateProductCommandValidator().TestValidate(
                new ActivateProductCommand(Guid.NewGuid()));

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void ArchiveProductCommandValidator_EmptyProductId_HasError()
    {
        TestValidationResult<ArchiveProductCommand> result =
            new ArchiveProductCommandValidator().TestValidate(
                new ArchiveProductCommand(Guid.Empty));

        result.ShouldHaveValidationErrorFor(command => command.ProductId)
            .WithErrorCode("NotEmptyValidator")
            .Only();
    }

    [Fact]
    public void ArchiveProductCommandValidator_NonEmptyProductId_HasNoError()
    {
        TestValidationResult<ArchiveProductCommand> result =
            new ArchiveProductCommandValidator().TestValidate(
                new ArchiveProductCommand(Guid.NewGuid()));

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void DeactivateProductCommandValidator_EmptyProductId_HasError()
    {
        TestValidationResult<DeactivateProductCommand> result =
            new DeactivateProductCommandValidator().TestValidate(
                new DeactivateProductCommand(Guid.Empty));

        result.ShouldHaveValidationErrorFor(command => command.ProductId)
            .WithErrorCode("NotEmptyValidator")
            .Only();
    }

    [Fact]
    public void DeactivateProductCommandValidator_NonEmptyProductId_HasNoError()
    {
        TestValidationResult<DeactivateProductCommand> result =
            new DeactivateProductCommandValidator().TestValidate(
                new DeactivateProductCommand(Guid.NewGuid()));

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void RestoreProductCommandValidator_EmptyProductId_HasError()
    {
        TestValidationResult<RestoreProductCommand> result =
            new RestoreProductCommandValidator().TestValidate(
                new RestoreProductCommand(Guid.Empty));

        result.ShouldHaveValidationErrorFor(command => command.ProductId)
            .WithErrorCode("NotEmptyValidator")
            .Only();
    }

    [Fact]
    public void RestoreProductCommandValidator_NonEmptyProductId_HasNoError()
    {
        TestValidationResult<RestoreProductCommand> result =
            new RestoreProductCommandValidator().TestValidate(
                new RestoreProductCommand(Guid.NewGuid()));

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void GetProductByIdQueryValidator_EmptyProductId_HasError()
    {
        TestValidationResult<GetProductByIdQuery> result =
            new GetProductByIdQueryValidator().TestValidate(
                new GetProductByIdQuery(Guid.Empty));

        result.ShouldHaveValidationErrorFor(query => query.ProductId)
            .WithErrorCode("NotEmptyValidator")
            .Only();
    }

    [Fact]
    public void GetProductByIdQueryValidator_NonEmptyProductId_HasNoError()
    {
        TestValidationResult<GetProductByIdQuery> result =
            new GetProductByIdQueryValidator().TestValidate(
                new GetProductByIdQuery(Guid.NewGuid()));

        result.ShouldNotHaveAnyValidationErrors();
    }
}
