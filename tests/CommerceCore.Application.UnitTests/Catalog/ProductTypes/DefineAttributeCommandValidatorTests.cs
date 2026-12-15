using CommerceCore.Application.Catalog.ProductTypes.Commands.DefineAttribute;
using CommerceCore.Domain.Catalog.ProductTypes.Enums;
using FluentValidation.TestHelper;

namespace CommerceCore.Application.UnitTests.Catalog.ProductTypes;

// Six rules read the whole command and report under an empty property name.
// R2.5 (S2-API-16) moves them to field names, so their tests check the
// message and that nothing else failed, not the property name. Negative and
// zero lengths are left out: R2.5 and R1.2 (S2-SCH-09) change how they fail.
public sealed class DefineAttributeCommandValidatorTests
{
    private const string KeyMessage =
        "Attribute key must be lowercase snake_case, start with a letter, " +
        "end with a letter or digit, and be at most 64 characters.";

    private const string NumericConstraintsMessage =
        "Numeric constraints are only valid for Integer, Decimal, and Measurement attributes.";

    private const string ValueRangeMessage =
        "Minimum value cannot be greater than maximum value.";

    private const string WholeNumberMessage =
        "Integer attribute range values must be whole numbers.";

    private const string LengthConstraintsMessage =
        "Length constraints are only valid for Text attributes.";

    private const string LengthRangeMessage =
        "Minimum length cannot be greater than maximum length.";

    private const string UnitFamilyMessage =
        "Measurement attributes require a valid lowercase snake_case measurement unit family; " +
        "other types cannot define one.";

    private readonly DefineAttributeCommandValidator _validator = new();

    [Theory]
    [InlineData(AttributeDataType.Text)]
    [InlineData(AttributeDataType.Integer)]
    [InlineData(AttributeDataType.Decimal)]
    [InlineData(AttributeDataType.Boolean)]
    [InlineData(AttributeDataType.SingleSelect)]
    [InlineData(AttributeDataType.MultiSelect)]
    [InlineData(AttributeDataType.Measurement)]
    public void DefineAttributeCommandValidator_ValidCommand_HasNoError(
        AttributeDataType dataType)
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(ValidCommand(dataType));

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void DefineAttributeCommandValidator_VariantOptionScope_HasNoError()
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                ValidCommand(AttributeDataType.SingleSelect) with
                {
                    Scope = AttributeScope.VariantOption,
                });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void DefineAttributeCommandValidator_EmptyProductTypeId_HasError()
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                UnconstrainedCommand() with { ProductTypeId = Guid.Empty });

        result.ShouldHaveValidationErrorFor(command => command.ProductTypeId)
            .WithErrorCode("NotEqualValidator")
            .Only();
    }

    [Fact]
    public void DefineAttributeCommandValidator_EmptyKey_HasNotEmptyError()
    {
        // The format rule also fails for an empty key, because the rule has
        // no cascade. Only the NotEmpty failure is pinned.
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(UnconstrainedCommand() with { Key = "" });

        result.ShouldHaveValidationErrorFor(command => command.Key)
            .WithErrorCode("NotEmptyValidator");
    }

    [Theory]
    [InlineData("Weight")]
    [InlineData("1weight")]
    [InlineData("weight_")]
    [InlineData("net-weight")]
    [InlineData("net weight")]
    public void DefineAttributeCommandValidator_InvalidKey_HasError(string key)
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(UnconstrainedCommand() with { Key = key });

        result.ShouldHaveValidationErrorFor(command => command.Key)
            .WithErrorMessage(KeyMessage)
            .Only();
    }

    [Fact]
    public void DefineAttributeCommandValidator_KeyOf64Characters_HasNoError()
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                UnconstrainedCommand() with { Key = new string('a', 64) });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void DefineAttributeCommandValidator_KeyLongerThan64Characters_HasError()
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                UnconstrainedCommand() with { Key = new string('a', 65) });

        result.ShouldHaveValidationErrorFor(command => command.Key)
            .WithErrorMessage(KeyMessage)
            .Only();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void DefineAttributeCommandValidator_OutOfRangeDataType_HasError(int dataType)
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                UnconstrainedCommand() with { DataType = (AttributeDataType)dataType });

        result.ShouldHaveValidationErrorFor(command => command.DataType)
            .WithErrorCode("EnumValidator")
            .Only();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void DefineAttributeCommandValidator_OutOfRangeScope_HasError(int scope)
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                UnconstrainedCommand() with { Scope = (AttributeScope)scope });

        result.ShouldHaveValidationErrorFor(command => command.Scope)
            .WithErrorCode("EnumValidator")
            .Only();
    }

    [Fact]
    public void DefineAttributeCommandValidator_NegativeDisplayOrder_HasError()
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(UnconstrainedCommand() with { DisplayOrder = -1 });

        result.ShouldHaveValidationErrorFor(command => command.DisplayOrder)
            .WithErrorCode("GreaterThanOrEqualValidator")
            .Only();
    }

    [Theory]
    [InlineData(AttributeDataType.Text)]
    [InlineData(AttributeDataType.Boolean)]
    [InlineData(AttributeDataType.SingleSelect)]
    [InlineData(AttributeDataType.MultiSelect)]
    public void DefineAttributeCommandValidator_NumericConstraintsOnNonNumericType_HasError(
        AttributeDataType dataType)
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                ValidCommand(dataType) with
                {
                    MinimumValue = 1m,
                    MaximumValue = 2m,
                });

        result.ShouldHaveValidationErrors()
            .WithErrorMessage(NumericConstraintsMessage)
            .Only();
    }

    [Fact]
    public void DefineAttributeCommandValidator_MinGreaterThanMax_HasError()
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                ValidCommand(AttributeDataType.Decimal) with
                {
                    MinimumValue = 5m,
                    MaximumValue = 4m,
                });

        result.ShouldHaveValidationErrors()
            .WithErrorMessage(ValueRangeMessage)
            .Only();
    }

    [Fact]
    public void DefineAttributeCommandValidator_MinEqualToMax_HasNoError()
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                ValidCommand(AttributeDataType.Decimal) with
                {
                    MinimumValue = 4.5m,
                    MaximumValue = 4.5m,
                });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData(1.5, 10.0)]
    [InlineData(0.0, 2.5)]
    public void DefineAttributeCommandValidator_FractionalIntegerBound_HasError(
        double minimumValue,
        double maximumValue)
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                ValidCommand(AttributeDataType.Integer) with
                {
                    MinimumValue = (decimal)minimumValue,
                    MaximumValue = (decimal)maximumValue,
                });

        result.ShouldHaveValidationErrors()
            .WithErrorMessage(WholeNumberMessage)
            .Only();
    }

    [Fact]
    public void DefineAttributeCommandValidator_IntegerBoundsWithTrailingZeros_HasNoError()
    {
        // 1.0 and 2.00 are whole numbers; their scale does not matter.
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                ValidCommand(AttributeDataType.Integer) with
                {
                    MinimumValue = 1.0m,
                    MaximumValue = 2.00m,
                });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData(AttributeDataType.Integer)]
    [InlineData(AttributeDataType.Decimal)]
    [InlineData(AttributeDataType.Boolean)]
    [InlineData(AttributeDataType.SingleSelect)]
    [InlineData(AttributeDataType.MultiSelect)]
    [InlineData(AttributeDataType.Measurement)]
    public void DefineAttributeCommandValidator_LengthConstraintsOnNonTextType_HasError(
        AttributeDataType dataType)
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                ValidCommand(dataType) with
                {
                    MinimumLength = 1,
                    MaximumLength = 10,
                });

        result.ShouldHaveValidationErrors()
            .WithErrorMessage(LengthConstraintsMessage)
            .Only();
    }

    [Fact]
    public void DefineAttributeCommandValidator_MinimumLengthGreaterThanMaximumLength_HasError()
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                ValidCommand(AttributeDataType.Text) with
                {
                    MinimumLength = 10,
                    MaximumLength = 9,
                });

        result.ShouldHaveValidationErrors()
            .WithErrorMessage(LengthRangeMessage)
            .Only();
    }

    [Fact]
    public void DefineAttributeCommandValidator_MinimumLengthEqualToMaximumLength_HasNoError()
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                ValidCommand(AttributeDataType.Text) with
                {
                    MinimumLength = 10,
                    MaximumLength = 10,
                });

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("Length")]
    public void DefineAttributeCommandValidator_MeasurementWithoutValidUnitFamily_HasError(
        string? unitFamily)
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                ValidCommand(AttributeDataType.Measurement) with
                {
                    MeasurementUnitFamily = unitFamily,
                });

        result.ShouldHaveValidationErrors()
            .WithErrorMessage(UnitFamilyMessage)
            .Only();
    }

    [Theory]
    [InlineData(AttributeDataType.Text)]
    [InlineData(AttributeDataType.Integer)]
    [InlineData(AttributeDataType.Decimal)]
    [InlineData(AttributeDataType.Boolean)]
    [InlineData(AttributeDataType.SingleSelect)]
    [InlineData(AttributeDataType.MultiSelect)]
    public void DefineAttributeCommandValidator_UnitFamilyOnNonMeasurementType_HasError(
        AttributeDataType dataType)
    {
        TestValidationResult<DefineAttributeCommand> result =
            _validator.TestValidate(
                ValidCommand(dataType) with { MeasurementUnitFamily = "mass" });

        result.ShouldHaveValidationErrors()
            .WithErrorMessage(UnitFamilyMessage)
            .Only();
    }

    // Each data type gets the constraints it accepts: a length range for Text,
    // a value range for Integer and Decimal, and a unit family for Measurement.
    // Measurement bounds are left out because R1.2 (S2-SCH-04) changes the
    // unit they are read in.
    private static DefineAttributeCommand ValidCommand(AttributeDataType dataType)
    {
        DefineAttributeCommand command = UnconstrainedCommand() with { DataType = dataType };

        return dataType switch
        {
            AttributeDataType.Text => command with { MinimumLength = 1, MaximumLength = 100 },
            AttributeDataType.Integer => command with { MinimumValue = 0m, MaximumValue = 10m },
            AttributeDataType.Decimal => command with { MinimumValue = 0.5m, MaximumValue = 99.5m },
            AttributeDataType.Measurement => command with { MeasurementUnitFamily = "length" },
            _ => command,
        };
    }

    // A Boolean attribute without constraints passes every rule that depends
    // on the data type, so tests of the other members start from it.
    private static DefineAttributeCommand UnconstrainedCommand() => new(
        ProductTypeId: Guid.NewGuid(),
        Key: "material",
        DataType: AttributeDataType.Boolean,
        Scope: AttributeScope.ProductSpecification,
        IsRequired: false,
        DisplayOrder: 0,
        MinimumValue: null,
        MaximumValue: null,
        MinimumLength: null,
        MaximumLength: null,
        MeasurementUnitFamily: null);
}
