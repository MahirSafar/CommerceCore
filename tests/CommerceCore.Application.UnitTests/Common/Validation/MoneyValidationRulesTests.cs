using CommerceCore.Application.Common.Validation;
using FluentValidation;
using FluentValidation.TestHelper;

namespace CommerceCore.Application.UnitTests.Common.Validation;

public sealed class MoneyValidationRulesTests
{
    private const string ScaleMessage =
        "Price cannot have more than 4 decimal places.";

    public static TheoryData<decimal> AmountsWithAtMostFourDecimalPlaces => new()
    {
        0m,
        19.9m,
        1.0001m,
    };

    [Theory]
    [MemberData(nameof(AmountsWithAtMostFourDecimalPlaces))]
    public void HasValidMoneyAmount_AtMostFourDecimalPlaces_HasNoError(
        decimal amount)
    {
        TestValidationResult<PriceInput> result = Validate(amount, "AZN");

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void HasValidMoneyAmount_FiveDecimalPlaces_HasError()
    {
        TestValidationResult<PriceInput> result = Validate(1.00001m, "AZN");

        result.ShouldHaveValidationErrorFor(input => input.Amount)
            .WithErrorMessage(ScaleMessage)
            .Only();
    }

    [Fact]
    public void HasValidMoneyAmount_TrailingZerosBeyondFourDecimalPlaces_HasError()
    {
        // The explicit decision S2-TEST-01 asks for. The rule counts the
        // stored scale of the decimal, as Money.Create does, so 19.90000 is
        // rejected although it equals 19.9. S2-DOM-05 (roadmap R1.2) plans to
        // accept it in both places; this test changes with that fix.
        TestValidationResult<PriceInput> result = Validate(19.90000m, "AZN");

        result.ShouldHaveValidationErrorFor(input => input.Amount)
            .WithErrorMessage(ScaleMessage)
            .Only();
    }

    [Fact]
    public void HasValidMoneyAmount_NegativeAmount_HasError()
    {
        TestValidationResult<PriceInput> result = Validate(-0.01m, "AZN");

        result.ShouldHaveValidationErrorFor(input => input.Amount)
            .WithErrorCode("GreaterThanOrEqualValidator")
            .Only();
    }

    [Theory]
    [InlineData("AZN")]
    [InlineData("azn")]
    public void HasValidCurrency_ThreeLetters_HasNoError(string currency)
    {
        // Lower case is accepted because Money.Create upper-cases the code.
        TestValidationResult<PriceInput> result = Validate(10m, currency);

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData("")]
    [InlineData("AZ")]
    [InlineData("AZNX")]
    [InlineData("A1N")]
    [InlineData(" AZN")]
    public void HasValidCurrency_NotThreeLetters_HasError(string currency)
    {
        TestValidationResult<PriceInput> result = Validate(10m, currency);

        result.ShouldHaveValidationErrorFor(input => input.Currency)
            .Only();
    }

    private static TestValidationResult<PriceInput> Validate(
        decimal amount,
        string currency)
    {
        InlineValidator<PriceInput> validator = new();

        validator.RuleFor(input => input.Amount).HasValidMoneyAmount();
        validator.RuleFor(input => input.Currency).HasValidCurrency();

        return validator.TestValidate(new PriceInput(amount, currency));
    }

    private sealed record PriceInput(decimal Amount, string Currency);
}
