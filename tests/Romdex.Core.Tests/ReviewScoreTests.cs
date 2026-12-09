namespace Romdex.Core.Tests;

/// <summary>A review's score is read as out of 100, to colour it: numbers out of anything, and letter grades.</summary>
public sealed class ReviewScoreTests
{
    [Theory]
    [InlineData("88/100", 88.0)]
    [InlineData("8.5/10", 85.0)]
    [InlineData("80%", 80.0)]
    [InlineData("A+", 100.0)]
    [InlineData("A", 100.0)]
    [InlineData("A-", 91.7)]
    [InlineData("A−", 91.7)]
    [InlineData("B+", 83.3)]
    [InlineData("b", 75.0)]
    [InlineData("C", 50.0)]
    [InlineData("D-", 16.7)]
    [InlineData("F", 0.0)]
    [InlineData("Grade: B-", 66.7)]
    public void A_score_is_read_as_out_of_100(string score, double percent) =>
        Assert.Equal(percent, Romdex.Web.Format.Percent(score)!.Value, 1);

    [Theory]
    [InlineData("Must play")]
    [InlineData("E")]
    [InlineData("AA")]
    public void A_score_that_s_neither_isn_t(string score) => Assert.Null(Romdex.Web.Format.Percent(score));

    [Theory]
    [InlineData("A-", "owned")]
    [InlineData("B-", "partial")]
    [InlineData("D", "missing")]
    public void A_grade_is_coloured_as_its_score_is(string score, string badge) =>
        Assert.Equal(badge, Romdex.Web.Format.ScoreBadge(Romdex.Web.Format.Percent(score)!.Value));
}
