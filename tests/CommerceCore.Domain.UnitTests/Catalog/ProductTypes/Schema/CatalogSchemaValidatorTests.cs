using CommerceCore.Domain.Catalog.Attributes.ValueObjects;
using CommerceCore.Domain.Catalog.ProductTypes.Enums;
using CommerceCore.Domain.Catalog.ProductTypes.Schema;
using CommerceCore.Domain.Catalog.ProductTypes.ValueObjects;

namespace CommerceCore.Domain.UnitTests.Catalog.ProductTypes.Schema;

public sealed class CatalogSchemaValidatorTests
{
    private readonly CatalogSchemaValidator _validator = new();

    public static TheoryData<AttributeDataType> DataTypes =>
        [.. Enum.GetValues<AttributeDataType>()];

    public static TheoryData<AttributeDataType, AttributeDataType> MismatchedDataTypes
    {
        get
        {
            TheoryData<AttributeDataType, AttributeDataType> pairs = [];

            foreach (AttributeDataType declared in Enum.GetValues<AttributeDataType>())
            {
                foreach (AttributeDataType actual in Enum.GetValues<AttributeDataType>())
                {
                    if (actual != declared)
                        pairs.Add(declared, actual);
                }
            }

            return pairs;
        }
    }

    [Fact]
    public void ValidateProductSpecifications_WithValidValues_ReturnsValid()
    {
        EffectiveProductTypeSchema schema = CreateSchema(
            CreateDefinition(
                key: "ram_gb",
                dataType: AttributeDataType.Integer,
                minimumValue: 4,
                maximumValue: 256),
            CreateDefinition(
                key: "screen_size",
                dataType: AttributeDataType.Decimal,
                minimumValue: 10,
                maximumValue: 20),
            CreateDefinition(
                key: "material",
                dataType: AttributeDataType.Text,
                minimumLength: 3,
                maximumLength: 50));

        AttributeValueBag specifications = AttributeValueBag.Empty
            .With(
                AttributeKey.Create("ram_gb"),
                AttributeValue.Integer.Create(16))
            .With(
                AttributeKey.Create("screen_size"),
                AttributeValue.Decimal.Create(15.6m))
            .With(
                AttributeKey.Create("material"),
                AttributeValue.Text.Create("Aluminum"));

        CatalogSchemaValidationResult result =
            _validator.ValidateProductSpecifications(
                AttributeValueBag.Empty,
                specifications,
                schema);

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void ValidateProductSpecifications_WithUnknownOrVariantAttribute_ReturnsErrors()
    {
        EffectiveProductTypeSchema schema = CreateSchema(
            CreateDefinition(
                key: "ram_gb",
                dataType: AttributeDataType.Integer),
            CreateDefinition(
                key: "color",
                dataType: AttributeDataType.SingleSelect,
                scope: AttributeScope.VariantOption));

        AttributeValueBag specifications = AttributeValueBag.Empty
            .With(
                AttributeKey.Create("unknown_key"),
                AttributeValue.Text.Create("value"))
            .With(
                AttributeKey.Create("color"),
                AttributeValue.SingleSelect.Create("space-black"));

        CatalogSchemaValidationResult result =
            _validator.ValidateProductSpecifications(
                AttributeValueBag.Empty,
                specifications,
                schema);

        Assert.False(result.IsValid);

        Assert.Collection(
            SortByKey(result.Errors),
            error => AssertError(error, "color", "catalog_schema.invalid_scope"),
            error => AssertError(error, "unknown_key", "catalog_schema.unknown_attribute"));
    }

    [Theory]
    [MemberData(nameof(DataTypes))]
    public void ValidateProductSpecifications_WithValueOfDeclaredType_ReturnsValid(
        AttributeDataType dataType)
    {
        CatalogSchemaValidationResult result = ValidateSample(dataType, dataType);

        Assert.Empty(result.Errors);
    }

    [Theory]
    [MemberData(nameof(MismatchedDataTypes))]
    public void ValidateProductSpecifications_WithWrongValueType_ReturnsError(
        AttributeDataType declaredType,
        AttributeDataType valueType)
    {
        CatalogSchemaValidationResult result = ValidateSample(declaredType, valueType);

        AssertError(
            Assert.Single(result.Errors),
            "sample",
            "catalog_schema.attribute_type_mismatch");
    }

    [Fact]
    public void ValidateProductSpecifications_RequiresOnlyEnforcedRequiredAttributes()
    {
        EffectiveProductTypeSchema schema = CreateSchema(
            CreateDefinition(
                key: "ram_gb",
                dataType: AttributeDataType.Integer,
                isRequired: true,
                enforcementStatus: AttributeEnforcementStatus.Enforced),
            CreateDefinition(
                key: "future_field",
                dataType: AttributeDataType.Text,
                isRequired: true,
                enforcementStatus: AttributeEnforcementStatus.Draft),
            CreateDefinition(
                key: "backfill_field",
                dataType: AttributeDataType.Text,
                isRequired: true,
                enforcementStatus: AttributeEnforcementStatus.Backfilling));

        CatalogSchemaValidationResult result =
            _validator.ValidateProductSpecifications(
                AttributeValueBag.Empty,
                AttributeValueBag.Empty,
                schema);

        CatalogSchemaValidationError error = Assert.Single(result.Errors);

        Assert.Equal("ram_gb", error.AttributeKey.Value);
        Assert.Equal(
            "catalog_schema.required_attribute_missing",
            error.Code);
    }

    [Theory]
    [InlineData(
        "ab",
        "catalog_schema.minimum_length",
        256,
        "catalog_schema.maximum_value",
        0.01,
        "catalog_schema.minimum_value")]
    [InlineData(
        "abcdef",
        "catalog_schema.maximum_length",
        2,
        "catalog_schema.minimum_value",
        2,
        "catalog_schema.maximum_value")]
    public void ValidateProductSpecifications_ValidatesTextAndNumericLimits(
        string title,
        string titleError,
        long ramGb,
        string ramError,
        decimal weightInKilograms,
        string weightError)
    {
        EffectiveProductTypeSchema schema = CreateSchema(
            CreateDefinition(
                key: "title",
                dataType: AttributeDataType.Text,
                minimumLength: 3,
                maximumLength: 5),
            CreateDefinition(
                key: "ram_gb",
                dataType: AttributeDataType.Integer,
                minimumValue: 4,
                maximumValue: 128),
            CreateDefinition(
                key: "weight",
                dataType: AttributeDataType.Measurement,
                minimumValue: 100,
                maximumValue: 1000,
                measurementUnitFamily:
                    MeasurementUnitFamily.Create("mass")));

        AttributeValueBag specifications = AttributeValueBag.Empty
            .With(
                AttributeKey.Create("title"),
                AttributeValue.Text.Create(title))
            .With(
                AttributeKey.Create("ram_gb"),
                AttributeValue.Integer.Create(ramGb))
            .With(
                AttributeKey.Create("weight"),
                AttributeValue.Measurement.Create(
                    value: weightInKilograms,
                    unit: "kg",
                    canonicalValue: weightInKilograms * 1000m,
                    canonicalUnit: "g"));

        CatalogSchemaValidationResult result =
            _validator.ValidateProductSpecifications(
                AttributeValueBag.Empty,
                specifications,
                schema);

        Assert.Collection(
            SortByKey(result.Errors),
            error => AssertError(error, "ram_gb", ramError),
            error => AssertError(error, "title", titleError),
            error => AssertError(error, "weight", weightError));
    }

    [Fact]
    public void ValidateProductSpecifications_WithUnknownOrDeprecatedOption_ReturnsError()
    {
        EffectiveProductTypeSchema schema =
            CreateFinishSchema(AttributeDataType.SingleSelect);

        CatalogSchemaValidationResult unknownOptionResult =
            _validator.ValidateProductSpecifications(
                AttributeValueBag.Empty,
                AttributeValueBag.Empty.With(
                    AttributeKey.Create("finish"),
                    AttributeValue.SingleSelect.Create("unknown")),
                schema);

        CatalogSchemaValidationResult deprecatedOptionResult =
            _validator.ValidateProductSpecifications(
                AttributeValueBag.Empty,
                AttributeValueBag.Empty.With(
                    AttributeKey.Create("finish"),
                    AttributeValue.SingleSelect.Create("old-gold")),
                schema);

        AssertError(
            Assert.Single(unknownOptionResult.Errors),
            "finish",
            "catalog_schema.option_not_allowed");

        AssertError(
            Assert.Single(deprecatedOptionResult.Errors),
            "finish",
            "catalog_schema.deprecated_option_read_only");
    }

    [Fact]
    public void ValidateProductSpecifications_WithMultiSelect_ReturnsErrorPerRejectedOption()
    {
        CatalogSchemaValidationResult result =
            _validator.ValidateProductSpecifications(
                AttributeValueBag.Empty,
                AttributeValueBag.Empty.With(
                    AttributeKey.Create("finish"),
                    AttributeValue.MultiSelect.Create(
                        ["unknown", "space-black", "old-gold"])),
                CreateFinishSchema(AttributeDataType.MultiSelect));

        // MultiSelect sorts its codes, so "old-gold" is checked before "unknown".
        Assert.Collection(
            result.Errors,
            error => AssertError(
                error,
                "finish",
                "catalog_schema.deprecated_option_read_only"),
            error => AssertError(
                error,
                "finish",
                "catalog_schema.option_not_allowed"));
    }

    [Theory]
    [InlineData(AttributeDataType.SingleSelect)]
    [InlineData(AttributeDataType.MultiSelect)]
    public void ValidateProductSpecifications_WithUnchangedDeprecatedOption_ReturnsValid(
        AttributeDataType dataType)
    {
        CatalogSchemaValidationResult result =
            _validator.ValidateProductSpecifications(
                CreateStoredFinish(),
                CreateStoredFinish(),
                CreateFinishSchema(dataType));

        Assert.Empty(result.Errors);

        AttributeValueBag CreateStoredFinish() =>
            AttributeValueBag.Empty.With(
                AttributeKey.Create("finish"),
                dataType == AttributeDataType.SingleSelect
                    ? AttributeValue.SingleSelect.Create("old-gold")
                    : AttributeValue.MultiSelect.Create(["old-gold"]));
    }

    [Fact]
    public void ValidateProductSpecifications_WithMeasurementWithoutUnitFamily_ReturnsError()
    {
        EffectiveProductTypeSchema schema = CreateSchema(
            CreateDefinition(
                key: "weight",
                dataType: AttributeDataType.Measurement));

        CatalogSchemaValidationResult result =
            _validator.ValidateProductSpecifications(
                AttributeValueBag.Empty,
                AttributeValueBag.Empty.With(
                    AttributeKey.Create("weight"),
                    CreateValue(AttributeDataType.Measurement)),
                schema);

        AssertError(
            Assert.Single(result.Errors),
            "weight",
            "catalog_schema.invalid_measurement_definition");
    }

    [Fact]
    public void ValidateProductSpecifications_AllowsUnchangedDeprecatedValues_ButBlocksChanges()
    {
        EffectiveProductTypeSchema schema = CreateSchema(
            CreateDefinition(
                key: "legacy_code",
                dataType: AttributeDataType.Text,
                isDeprecated: true));

        AttributeKey key = AttributeKey.Create("legacy_code");

        AttributeValueBag current = AttributeValueBag.Empty.With(
            key,
            AttributeValue.Text.Create("old-value"));

        CatalogSchemaValidationResult unchangedResult =
            _validator.ValidateProductSpecifications(
                current,
                current,
                schema);

        CatalogSchemaValidationResult changedResult =
            _validator.ValidateProductSpecifications(
                current,
                current.With(
                    key,
                    AttributeValue.Text.Create("new-value")),
                schema);

        Assert.True(unchangedResult.IsValid);

        AssertError(
            Assert.Single(changedResult.Errors),
            "legacy_code",
            "catalog_schema.deprecated_attribute_read_only");
    }

    private CatalogSchemaValidationResult ValidateSample(
        AttributeDataType declaredType,
        AttributeDataType valueType)
    {
        EffectiveProductTypeSchema schema = CreateSchema(
            CreateDefinition(
                key: "sample",
                dataType: declaredType,
                measurementUnitFamily:
                    declaredType == AttributeDataType.Measurement
                        ? MeasurementUnitFamily.Create("mass")
                        : null,
                options:
                    declaredType is AttributeDataType.SingleSelect
                        or AttributeDataType.MultiSelect
                        ? [new EffectiveAttributeOption(
                            AttributeOptionCode.Create("silver"),
                            IsDeprecated: false)]
                        : null));

        return _validator.ValidateProductSpecifications(
            AttributeValueBag.Empty,
            AttributeValueBag.Empty.With(
                AttributeKey.Create("sample"),
                CreateValue(valueType)),
            schema);
    }

    private static AttributeValue CreateValue(AttributeDataType dataType) =>
        dataType switch
        {
            AttributeDataType.Text => AttributeValue.Text.Create("Aluminum"),
            AttributeDataType.Integer => AttributeValue.Integer.Create(16),
            AttributeDataType.Decimal => AttributeValue.Decimal.Create(15.6m),
            AttributeDataType.Boolean => AttributeValue.Boolean.Create(true),
            AttributeDataType.SingleSelect => AttributeValue.SingleSelect.Create("silver"),
            AttributeDataType.MultiSelect => AttributeValue.MultiSelect.Create(["silver"]),
            AttributeDataType.Measurement => AttributeValue.Measurement.Create(
                value: 1.5m,
                unit: "kg",
                canonicalValue: 1500m,
                canonicalUnit: "g"),
            _ => throw new ArgumentOutOfRangeException(nameof(dataType), dataType, null)
        };

    private static void AssertError(
        CatalogSchemaValidationError error,
        string expectedKey,
        string expectedCode)
    {
        Assert.Equal(expectedKey, error.AttributeKey.Value);
        Assert.Equal(expectedCode, error.Code);
    }

    // The validator walks a dictionary, so the order of its errors is not a contract.
    private static IEnumerable<CatalogSchemaValidationError> SortByKey(
        IEnumerable<CatalogSchemaValidationError> errors) =>
        errors.OrderBy(
            error => error.AttributeKey.Value,
            StringComparer.Ordinal);

    private static EffectiveProductTypeSchema CreateFinishSchema(
        AttributeDataType dataType)
    {
        return CreateSchema(
            CreateDefinition(
                key: "finish",
                dataType: dataType,
                options:
                [
                    new EffectiveAttributeOption(
                        AttributeOptionCode.Create("space-black"),
                        IsDeprecated: false),
                    new EffectiveAttributeOption(
                        AttributeOptionCode.Create("old-gold"),
                        IsDeprecated: true)
                ]));
    }

    private static EffectiveProductTypeSchema CreateSchema(
        params EffectiveAttributeDefinition[] attributes)
    {
        return new EffectiveProductTypeSchema(
            EffectiveSchemaVersion: 1,
            Attributes: attributes);
    }

    private static EffectiveAttributeDefinition CreateDefinition(
        string key,
        AttributeDataType dataType,
        AttributeScope scope = AttributeScope.ProductSpecification,
        bool isRequired = false,
        AttributeEnforcementStatus enforcementStatus =
            AttributeEnforcementStatus.Enforced,
        bool isDeprecated = false,
        int? minimumLength = null,
        int? maximumLength = null,
        decimal? minimumValue = null,
        decimal? maximumValue = null,
        MeasurementUnitFamily? measurementUnitFamily = null,
        IReadOnlyList<EffectiveAttributeOption>? options = null)
    {
        return new EffectiveAttributeDefinition(
            AttributeKey.Create(key),
            dataType,
            scope,
            isRequired,
            enforcementStatus,
            isDeprecated,
            minimumLength,
            maximumLength,
            minimumValue,
            maximumValue,
            measurementUnitFamily,
            options ?? []);
    }
}