using Muninn.Media;

namespace Muninn.NativeUi;

/// <summary>History filter of the Jobs workspace. Pure view state: it hides rows, it never cancels, retries or clears anything.</summary>
internal enum JobsFilter { All, Active, Attention, Done }

internal static class JobsFilterRules
{
    /// <summary>Failed jobs, and finished jobs that left a message the person should read, need attention.</summary>
    internal static bool NeedsAttention(MediaJobView job) =>
        job.State == MediaJobState.Failed || job.State == MediaJobState.Completed && !string.IsNullOrWhiteSpace(job.Message);

    internal static bool Matches(JobsFilter filter, MediaJobView job) => filter switch
    {
        JobsFilter.Active => job.Active,
        JobsFilter.Attention => NeedsAttention(job),
        JobsFilter.Done => !job.Active && !NeedsAttention(job),
        _ => true,
    };

    internal static string Label(JobsFilter filter, int count) => RecordingText.Format("jobs.filter." + filter.ToString().ToLowerInvariant(), count);

    internal static string Empty(JobsFilter filter) => RecordingText.Get("jobs.filter.empty." + filter.ToString().ToLowerInvariant());
}
