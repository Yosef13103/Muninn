using Muninn.Media;
using Muninn.NativeUi;
namespace Muninn.Tests;

// The Jobs history filter chooses rows to show. It must classify every state exactly once and use stable localized text.
public sealed class JobsFilterTests
{
    private static MediaJobView Job(MediaJobState state, string? message = null) =>
        new(Guid.NewGuid(), "clip", false, state, null, TimeSpan.Zero, null, null, message, false);

    [Fact]
    public void Every_state_lands_in_exactly_one_of_active_attention_or_done()
    {
        foreach (var state in Enum.GetValues<MediaJobState>())
            foreach (var message in new string?[] { null, "", "Output kept" })
            {
                var job = Job(state, message);
                var hits = new[] { JobsFilter.Active, JobsFilter.Attention, JobsFilter.Done }.Count(f => JobsFilterRules.Matches(f, job));
                Assert.True(hits == 1, $"{state}/{message}: {hits}");
                Assert.True(JobsFilterRules.Matches(JobsFilter.All, job));
            }
    }

    [Theory]
    [InlineData("Queued", null, "Active")]
    [InlineData("Validating", null, "Active")]
    [InlineData("Failed", null, "Attention")]
    [InlineData("Completed", "Saved with a warning", "Attention")]
    [InlineData("Completed", null, "Done")]
    [InlineData("Cancelled", null, "Done")]
    public void States_map_to_the_expected_filter(string state, string? message, string expected) =>
        Assert.True(JobsFilterRules.Matches(Enum.Parse<JobsFilter>(expected), Job(Enum.Parse<MediaJobState>(state), message)));

    [Fact]
    public void Filter_text_resolves_from_the_catalog_for_every_filter()
    {
        foreach (var filter in Enum.GetValues<JobsFilter>())
        {
            Assert.DoesNotContain("jobs.filter", JobsFilterRules.Label(filter, 3));
            Assert.Contains("3", JobsFilterRules.Label(filter, 3));
            Assert.DoesNotContain("jobs.filter", JobsFilterRules.Empty(filter));
        }
        Assert.Equal("Needs attention 2", JobsFilterRules.Label(JobsFilter.Attention, 2));
    }
}
