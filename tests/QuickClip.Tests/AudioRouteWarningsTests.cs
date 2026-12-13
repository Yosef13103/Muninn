using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class AudioRouteWarningsTests
{
    private const int Busy = unchecked((int)0x8889000A);
    private static readonly EndpointTrack Speakers = new(EndpointFlow.Playback, "Render-A", "Speakers");
    private static readonly EndpointTrack Input = new(EndpointFlow.Microphone, "mic-a", "Input");

    private static AudioRoutingPreferences Exact(params EndpointTrack[] tracks) => new(true, false, false, [], [.. tracks]);

    // Native lane zero, silent: no packets and no peak.
    private static AudioGraphReading Reading(long generation, EndpointStage stage, int result = 0) =>
        new(generation, [new(Speakers, new EndpointStatus(0, EndpointFlow.Playback, stage, result, 48000, 2, 48000, 0, null, null))]);

    [Fact]
    public void Only_a_successful_inventory_marks_an_enabled_exact_source_absent()
    {
        var warnings = new AudioRouteWarnings();
        var selection = Exact(Speakers, Input with { Enabled = false });
        Assert.Empty(warnings.Project(selection, null));
        var absent = Assert.Single(warnings.Project(selection, []));
        Assert.Equal((EndpointFlow.Playback, "Render-A", (int?)null), (absent.Flow, absent.DeviceId, absent.HResult));
        Assert.Single(warnings.Project(selection, [new(EndpointFlow.Microphone, "render-a", "Other flow", true)]));
        Assert.Empty(warnings.Project(selection, [new(EndpointFlow.Playback, "render-a", "Speakers", true)]));
        Assert.Empty(warnings.Project(selection with { Exact = false }, []));
    }

    [Fact]
    public void Native_failure_is_retained_through_pending_and_cleared_by_silent_streaming()
    {
        var warnings = new AudioRouteWarnings();
        // The selected source's position differs from its native lane index.
        var selection = Exact(Input, Speakers);
        Assert.Empty(warnings.Project(selection, null, Reading(1, EndpointStage.Activate)));

        var busy = Assert.Single(warnings.Project(selection, null, Reading(1, EndpointStage.Initialize, Busy)));
        Assert.Equal(("Render-A", (int?)Busy, true), (busy.DeviceId, busy.HResult, busy.Busy));

        Assert.Single(warnings.Project(selection, null, Reading(1, EndpointStage.Activate)));
        Assert.Single(warnings.Project(selection, null, null));
        Assert.Single(warnings.Project(selection, null, new(1, [new(Speakers, null)])));
        Assert.Single(warnings.Project(selection, null));

        Assert.Empty(warnings.Project(selection, null, Reading(1, EndpointStage.Streaming)));
        // Live streaming outranks an older device list.
        Assert.Empty(warnings.Project(selection, [new(Input.Flow, Input.DeviceId, "Input", false)]));
        Assert.Single(warnings.Project(selection, null, Reading(1, EndpointStage.Initialize, Busy)));
        Assert.Empty(warnings.Project(Exact(Speakers with { Enabled = false }), null));
        Assert.Empty(warnings.Project(selection, null, Reading(1, EndpointStage.Initialize, Busy)));
        Assert.Single(warnings.Project(selection, null, Reading(2, EndpointStage.Initialize, Busy)));
        Assert.Empty(warnings.Project(selection with { Exact = false }, null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Retry_keeps_verified_failure_only_until_success_or_selection_change(bool busy)
    {
        var warnings = new AudioRouteWarnings();
        var selection = Exact(Speakers);
        var pending = Reading(1, EndpointStage.Pending);
        var first = busy ? Reading(1, EndpointStage.Initialize, Busy) : pending;
        var found = warnings.Project(selection, busy ? null : [], first);
        Assert.Equal(busy, Assert.Single(found).Busy);
        Assert.Single(warnings.Project(selection, null, pending));
        Assert.Empty(warnings.Project(selection, null, Reading(1, EndpointStage.Streaming)));
        Assert.Empty(warnings.Project(selection, null, pending));

        Assert.Single(warnings.Project(selection, busy ? null : [], first));
        Assert.Empty(warnings.Project(Exact(Speakers with { Enabled = false }), null));
        Assert.Empty(warnings.Project(selection, null, pending));
        Assert.Single(warnings.Project(selection, busy ? null : [], first with { Generation = 2 }));
        Assert.Empty(warnings.Project(selection, null, Reading(3, EndpointStage.Pending)));
    }

    [Fact]
    public void Changing_another_enabled_source_retires_the_old_graph_but_mix_edits_do_not()
    {
        var warnings = new AudioRouteWarnings();
        var busy = Reading(4, EndpointStage.Initialize, Busy);
        Assert.Single(warnings.Project(Exact(Speakers), null, busy));
        Assert.Single(warnings.Project(Exact(Speakers with { DefaultMixPercent = 50 }), null));
        Assert.Empty(warnings.Project(Exact(Speakers, Input), null, busy));
        Assert.Empty(warnings.Project(Exact(Speakers, Input), null, busy));
        Assert.Single(warnings.Project(Exact(Speakers, Input), null, busy with { Generation = 6 }));
    }

    [Fact]
    public void Incomplete_native_inventory_cannot_prove_absence_even_after_callbacks()
    {
        Assert.Throws<InvalidOperationException>(() => CaptureEngine.ReadAudioInventory(callback =>
        {
            callback((int)Input.Flow, Input.DeviceId, Input.Label, 1);
            return 0;
        }));
        Assert.Empty(CaptureEngine.ReadAudioInventory(_ => 1));
    }

    [Fact]
    public void Late_failure_cannot_revive_a_retired_graph_or_replace_a_current_result()
    {
        var warnings = new AudioRouteWarnings();
        var selection = Exact(Speakers);
        var late = Reading(3, EndpointStage.Initialize, Busy);
        Assert.Single(warnings.Project(selection, null, late));
        Assert.Empty(warnings.Project(selection, null, new(null, [])));
        Assert.Empty(warnings.Project(selection, null, late));
        Assert.Empty(warnings.Project(selection, null, Reading(5, EndpointStage.Streaming)));
        Assert.Empty(warnings.Project(selection, null, late));
    }

    [Fact]
    public void Idle_and_unrelated_lanes_cannot_seed_an_enabled_route_warning()
    {
        var warnings = new AudioRouteWarnings();
        var selection = Exact(Input);
        Assert.Empty(warnings.Project(selection, null, new(null, [])));
        Assert.Empty(warnings.Project(selection, null, Reading(1, EndpointStage.Initialize, Busy)));
        Assert.Empty(warnings.Project(Exact(Speakers), null, Reading(1, EndpointStage.Pending)));
    }

    [Theory]
    [InlineData(2L)]
    [InlineData(null)]
    public void Failures_from_an_obsolete_graph_are_dropped(long? next)
    {
        var warnings = new AudioRouteWarnings();
        Assert.Single(warnings.Project(Exact(Speakers), null, Reading(1, EndpointStage.Initialize, Busy)));
        Assert.Empty(warnings.Project(Exact(Speakers), null, new(next, next == null ? [] : [new(Speakers, null)])));
    }
}
