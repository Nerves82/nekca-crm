using NekcaCrm.Core;
using NekcaCrm.Core.Security;

namespace NekcaCrm.Core.Tests;

// Test SSNs start with 000, which the SSA never issues.
public class SsnTests
{
    [Theory]
    [InlineData("000-12-3456", "***-**-3456")]
    [InlineData("000123456", "***-**-3456")]
    [InlineData(" 000 12 3456 ", "***-**-3456")]
    public void Masks_to_last_four(string input, string expected) => Assert.Equal(expected, Ssn.Mask(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("000-12-345")]
    [InlineData("000-12-34567")]
    [InlineData("000-12-345x")]
    public void Invalid_input_masks_to_nothing(string? input)
    {
        Assert.Equal("", Ssn.Mask(input));
        Assert.Null(Ssn.Format(input));
    }

    [Fact]
    public void Formats_with_dashes() => Assert.Equal("000-12-3456", Ssn.Format("000123456"));

    [Theory]
    [InlineData("000-12-3456", true)]
    [InlineData("900-12-3456", false)]
    [InlineData("bad", false)]
    public void Recognises_test_numbers(string input, bool expected) => Assert.Equal(expected, Ssn.IsTestNumber(input));
}

public class HostInfoTests
{
    [Fact]
    public void Defaults_to_development() => Assert.False(new HostInfo("0.1.0").IsProduction);

    [Fact]
    public void Production_is_case_insensitive() => Assert.True(new HostInfo("0.1.0", "production").IsProduction);
}
