using Tala.Core.Pipeline;
using Xunit;

namespace Tala.Core.Tests;

public sealed class CorrectionGuardTests
{
    [Theory]
    [InlineData("drmolim", "drmolím.")]
    [InlineData("za druhy budem potrebovat", "Za druhý budem potřebovat, že?")]
    [InlineData("zmenit uzivatele v entre", "Změnit uživatele v Entra ID.")]
    [InlineData("to je 15 %", "To je 15 %, 9:30 a 250 Kč.")]
    [InlineData("привет a ahoj", "Привет a ahoj.")]
    public void Same_script_with_diacritics_and_punctuation_passes(string input, string correction) =>
        Assert.Empty(CorrectionGuard.ForeignScripts(correction, input));

    [Theory]
    [InlineData("drmolim", "drmोलím", "Devanagari")]
    [InlineData("ahoj", "ахој", "Cyrillic")]
    public void Letters_in_a_new_script_are_reported(string input, string correction, string script) =>
        Assert.Contains(script, CorrectionGuard.ForeignScripts(correction, input));

    [Fact]
    public void Scripts_without_a_name_are_reported_by_block() =>
        Assert.Equal(["U+4F00 block", "U+5900 block"], CorrectionGuard.ForeignScripts("ahoj 你好", "ahoj"));

    [Fact]
    public void Any_source_may_allow_a_script() =>
        Assert.Empty(CorrectionGuard.ForeignScripts("Привет", "privet", "Привет"));
}
