using QuickClip.Discovery;
using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class RecordingProfileSelectionTests
{
    private static CatalogEntry Game(string id, string name) =>
        new(id, name, CatalogSource.Steam, [], [], new());

    [Fact]
    public void All_games_first_then_customized_alphabetically_separator_then_inherited()
    {
        var entries = new[] { Game("steam:1", "Zebra"), Game("steam:2", "Alpha"),
            Game("steam:3", "Beta"), Game("steam:4", "Delta") };
        var document = new GameProfileDocument
        {
            Profiles = new GameProfileDocument().Profiles
                .Add("steam:1", new() { Fps = 30 }).Add("steam:3", new() { Aspect = "16:9" }),
        };
        var rows = RecordingProfileSelection.Build(entries, document);
        Assert.Equal(new[] { "All Games", "Beta", "Zebra", "────────", "Alpha", "Delta" },
            rows.Select(row => row.Label));
        Assert.False(rows[3].Enabled);
        Assert.True(rows[1].HasOverrides);
        Assert.False(rows[4].HasOverrides);
        Assert.Single(RecordingProfileSelection.Build([], document));
    }

    [Fact]
    public void Alias_keeps_saved_policy_and_renamed_game_and_reset_preserves_other_profiles()
    {
        var game = Game("steam:220", "New name") with { AliasIds = ["steam:380"] };
        var policy = new GameRecordingPolicy { Aspect = "16:9", Fps = 30 };
        var orphan = new GameRecordingPolicy { Quality = RecordingQuality.High };
        var doc = new GameProfileDocument
        {
            Profiles = new GameProfileDocument().Profiles.Add("steam:380", policy).Add("steam:offline", orphan),
        };
        var row = RecordingProfileSelection.Build([game], doc)[1];
        Assert.Equal("steam:380", row.ProfileKey);
        Assert.True(row.HasOverrides);
        var changed = RecordingProfileSelection.Change(doc, row, policy with { Fps = null });
        var effective = changed.Resolve(row.ProfileKey, new() { Fps = 60, Aspect = "21:9" });
        Assert.Equal(60, effective.Fps);
        Assert.Equal("16:9", effective.Aspect);
        Assert.Throws<InvalidOperationException>(() => RecordingProfileSelection.Change(changed, row, new()));
        var reset = RecordingProfileSelection.Change(changed, RecordingProfileSelection.Build([game], changed)[1], new());
        Assert.False(reset.Profiles.ContainsKey("steam:380"));
        Assert.Equal(orphan, reset.Profiles["steam:offline"]);
    }

    [Fact]
    public void Colliding_aliases_and_shared_profile_keys_require_resolution_and_names_are_disambiguated()
    {
        var a = Game("steam:1", "Same") with { AliasIds = ["steam:3"] };
        var b = Game("steam:2", "Same");
        var doc = new GameProfileDocument
        {
            Profiles = new GameProfileDocument().Profiles.Add(a.Id, new() { Fps = 30 }).Add("steam:3", new() { Fps = 60 }),
        };
        var rows = RecordingProfileSelection.Build([a, b], doc);
        var conflicted = rows.Single(row => row.GameId == a.Id);
        Assert.True(conflicted.Conflict);
        Assert.False(conflicted.Enabled);
        Assert.Contains(a.Id, conflicted.Label);
        Assert.Throws<ArgumentException>(() => RecordingProfileSelection.Change(doc, conflicted, new()));
        var shared = RecordingProfileSelection.Build([
            a with { Rules = new(ProfileId: "shared"), AliasIds = [] },
            b with { Rules = new(ProfileId: "shared") }], new());
        Assert.All(shared.Where(r => r.Kind == RecordingProfileRowKind.Game), row => Assert.True(row.Conflict));
    }

    [Theory]
    [InlineData("performance", "Performance", 720, RecordingQuality.Medium)]
    [InlineData("balanced", "Balanced", 1080, RecordingQuality.High)]
    [InlineData("quality", "Quality", 0, RecordingQuality.Ultra)]
    public void Preset_drives_real_video_options_and_preserves_unrelated_overrides(string id, string label,
        int resolution, RecordingQuality quality)
    {
        var game = Game("steam:1", "Fixture");
        var doc = new GameProfileDocument();
        var row = RecordingProfileSelection.Build([game], doc)[1];
        Assert.Equal("Global settings", row.ProfileLabel);
        var prior = new GameRecordingPolicy
        {
            ReplaySeconds = 90, Aspect = "", Codec = GameRecordingCodec.Hevc,
            Bitrate = new(GameRateControl.CustomBitrate, 12000), Tags = ["legacy"]
        };
        var preset = GameRecordingPreset.All.Single(value => value.Id == id);
        var applied = preset.Apply(prior);
        Assert.Equal(prior, applied with { ResolutionShortSide = null, Fps = null, Quality = null });
        var changed = RecordingProfileSelection.Change(doc, row, applied);
        var appliedRow = RecordingProfileSelection.Build([game], changed)[1];
        Assert.Equal(label, appliedRow.ProfileLabel);
        var actual = RecordingVideoOptions.Resolve(new AppSettings(), RecordingVideoOptions.FindPolicy(game.Id, [game], changed));
        Assert.Equal((resolution, 60, quality), (actual.Resolution, actual.Fps, actual.Quality));
        Assert.Equal(("", 90, GameRecordingCodec.Hevc, 12000), (actual.Aspect, actual.ReplaySeconds, actual.Codec, actual.TargetKbps));
        var customized = RecordingProfileSelection.Change(changed, appliedRow, applied with { Fps = 120 });
        Assert.Equal("Custom settings", RecordingProfileSelection.Build([game], customized)[1].ProfileLabel);
    }

    [Fact]
    public void A_name_is_independent_of_inheritance_and_stale_renames_cannot_overwrite_it()
    {
        var game = Game("steam:1", "Fixture");
        var doc = new GameProfileDocument();
        var row = RecordingProfileSelection.Build([game], doc)[1];
        var named = RecordingProfileSelection.Change(doc, row, new(), "Ranked clips");
        var namedRow = RecordingProfileSelection.Build([game], named)[1];
        Assert.Equal("Ranked clips", namedRow.ProfileLabel);
        Assert.False(namedRow.HasOverrides);
        Assert.Equal(120, named.Resolve(namedRow.ProfileKey, new() { Fps = 120 }).Fps);

        var renamed = RecordingProfileSelection.Change(named, namedRow, new(), "League matches");
        Assert.Throws<InvalidOperationException>(() => RecordingProfileSelection.Change(renamed, namedRow, new(), "Stale edit"));
        var renamedRow = RecordingProfileSelection.Build([game], renamed)[1];
        var reset = RecordingProfileSelection.Change(renamed, renamedRow, new(), null);
        Assert.Empty(reset.Profiles);
        Assert.Empty(reset.Names);
    }

    [Fact]
    public void Shared_claims_include_disabled_games_and_retained_assignments()
    {
        var game = Game("steam:1", "Arena") with { AliasIds = ["steam:old"] };
        var excluded = Game("steam:2", "Orbit") with
        {
            AliasIds = ["steam:alt"], Rules = new(Inclusion: CatalogInclusion.Exclude, ProfileId: "orbit")
        };
        var retained = new CatalogOverride("gog:missing", new(ProfileId: "retained"));
        var own = new CatalogOverride("steam:old", new(ProfileId: "own-profile"));
        var claimed = RecordingProfileSelection.KeysClaimedByOtherGames(game, [game, excluded], [retained, own]);
        Assert.Equal(new[] { "gog:missing", "orbit", "retained", "steam:2", "steam:alt" }, claimed.Order(StringComparer.Ordinal));
        var doc = new GameProfileDocument { Profiles = new GameProfileDocument().Profiles.Add("orbit", new() { Fps = 30 }) };
        Assert.DoesNotContain(RecordingProfileSelection.Build([game, excluded], doc), row => row.GameId == excluded.Id);
        Assert.Equal("Custom settings", RecordingProfileSelection.Build([game, excluded], doc, includeExcluded: true)
            .Single(row => row.GameId == excluded.Id).ProfileLabel);
    }
}
