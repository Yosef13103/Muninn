using System.IO;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace MuninnE2E;

// Narrow assertions on the actual owned preview. These are evidence for
// individual subrequirements, not automatic owner checklist acceptance.
internal static class RequirementProbes
{
    private static AutomationElement Card(NativePage p) =>
        Check.Until(()=>p.ClipCards().SingleOrDefault(e=>e.Properties.Name.ValueOrDefault=="fixture-a"),"Exact fixture-a card",30);
    private static string RuntimeId(AutomationElement e)
    {
        var id=e.Properties.RuntimeId.ValueOrDefault;
        Check.That(id is {Length:>0},"UIA runtime identity unavailable");
        return string.Join(",",id!);
    }
    private static void Evidence(string id,string check,object details) =>
        Check.Log("requirement_probe",new{id,check,modality="semantic",details});
    internal static void GalleryGeometry(AcceptanceContext c)
    {
        var p=c.Page;
        p.Nav("NavClips");p.Get("ImportClip");
        string search=p.Value("GallerySearch");
        p.Set("GallerySearch","fixture-a");_ = Card(p);
        p.ResizeOwned(1440,900);
        var sizes=new List<double>();
        var samples=new List<object>();
        foreach(var size in new[]{"S","M","L"})
        {
            p.Click("Size"+size);
            // Wait for the actual regenerated thumbnail, not a stale previous preset.
            double expectedDip=size=="S"?190:size=="M"?250:330;
            var root=p.Root.BoundingRectangle;
            // Relative target comparisons across viewports are DPI independent;
            // the nominal DIP value is recorded as source contract, not pixels.
            Thread.Sleep(350);
            double target=Card(p).BoundingRectangle.Width;
            Check.That(target>0,"Card geometry missing");
            if(sizes.Count>0)Check.That(target>sizes[^1]+10,"Preset failed to grow");
            sizes.Add(target);
            foreach(int width in new[]{1440,1320,1200,1080,1200,1320,1440})
            {
                p.ResizeOwned(width,900);
                Thread.Sleep(250);
                var card=Card(p).BoundingRectangle;
                Check.That(Math.Abs(card.Width-target)<=2,$"{size} width changed at {width}: {card.Width} vs {target}");
                Check.That(Math.Abs(card.Height-card.Width*9d/16)<=2,"Thumbnail aspect changed");
                Check.That(p.Value("GallerySearch")=="fixture-a","Resize lost query");
                samples.Add(new{size,expectedDip,viewport=width,cardWidth=card.Width,cardHeight=card.Height});
            }
        }
        p.Click("SizeM");p.Set("GallerySearch",search);
        Evidence("C-05","presets-stable-on-owned-window-resize",new{samples,note="UIA geometry; discrete wide-to-narrow-to-wide sweep, no physical drag/custom zoom or visual motion claim"});
    }
    internal static void Favorites(AcceptanceContext c)
    {
        var p=c.Page;
        p.Nav("NavClips");p.Get("ImportClip");p.Click("Filterall");
        string query=p.Value("GallerySearch");
        p.Set("GallerySearch","fixture-a");
        string cardId=Card(p).Properties.AutomationId.Value;
        string suffix=cardId["Clip".Length..], fav="Favorite"+suffix, sel="Select"+suffix;
        bool IsFavorite()=>p.Name(fav).StartsWith("Remove favorite from ",StringComparison.Ordinal);
        bool initial=IsFavorite();
        p.Click("SelectMode");p.Click(cardId);
        Check.Wait(()=>p.Name(sel)=="Deselect fixture-a","Selected fixture");
        var before=RuntimeId(p.Get(cardId));
        var beforeButton=RuntimeId(p.Get(fav));
        var bounds=p.Get(cardId).BoundingRectangle;
        p.Click(fav);
        Check.Wait(()=>IsFavorite()!=initial,"Favorite mutation UI readback",25);
        Check.That(RuntimeId(p.Get(cardId))==before&&RuntimeId(p.Get(fav))==beforeButton,"Favorite replaced the card or button UIA identity");
        Check.That(p.Get(cardId).BoundingRectangle==bounds,"Favorite displaced card");
        Check.That(p.Name(sel)=="Deselect fixture-a"&&p.Value("GallerySearch")=="fixture-a","Favorite lost selected item or query");
        p.Click("SelectMode");
        // Prove both membership transitions; finish with a favorite in the
        // disposable DB for independent post-exit SQLite verification.
        if(!IsFavorite()){p.Click(fav);Check.Wait(IsFavorite,"Restore favorite for filter check");}
        p.Click("Filterfavorites");
        Check.Wait(()=>p.ClipCards().Any(e=>e.Properties.Name.ValueOrDefault=="fixture-a"),"Favorite visible under Favorites filter");
        p.Click(fav);
        Check.Wait(()=>p.ClipCards().All(e=>e.Properties.Name.ValueOrDefault!="fixture-a"),"Removed favorite disappears from Favorites filter",30);
        p.Click("Filterall");_ = Card(p);
        Check.That(!IsFavorite(),"Favorite removal not reflected in All clips");
        p.Click(fav);Check.Wait(IsFavorite,"Final favorite persisted in projection");
        p.Nav("NavGames");p.Get("GameSearch");p.Nav("NavClips");p.Get("ImportClip");
        p.Set("GallerySearch","fixture-a");_ = Card(p);Check.That(IsFavorite(),"Favorite lost after workspace recreation");
        p.Set("GallerySearch",query);
        Evidence("C-08","favorite-in-place-filter-and-revisit",new{cardId,initial,expectedFavorite=true,source="fixture-a.mp4",runtimeIdentityPreserved=true,selectionPreserved=true,geometryPreserved=true,note="Not physical hover, scroll-motion or restart proof"});
    }
    internal static void StoreFilter(AcceptanceContext c)
    {
        var p=c.Page;p.Nav("NavGames");p.Get("GameSearch");
        var store=p.Get("GameStoreSteam");
        Check.That(store.Patterns.Toggle.IsSupported,"Steam discovery toggle not exposed");
        var state=store.Patterns.Toggle.Pattern.ToggleState.Value;
        var identity=RuntimeId(store);var bounds=store.BoundingRectangle;
        var refresh=p.Get("GameStoreRefresh:Steam",false);
        bool refreshEnabled=refresh.Properties.IsEnabled.ValueOrDefault;
        p.Click("GameSourceFilterSteam");
        Check.Wait(()=>p.Name("GameSourceFilterSteam").Contains(", selected",StringComparison.Ordinal),"Steam filter selected");
        Check.Wait(()=>!p.HasText("GameList","Fixture Arena")&&!p.HasText("GameList","Fixture Orbit"),"Manual fixtures excluded by Steam filter");
        Check.That(p.Get("GameStoreSteam").Patterns.Toggle.Pattern.ToggleState.Value==state,"Filtering changed discovery enable");
        Check.That(RuntimeId(p.Get("GameStoreSteam"))==identity&&p.Get("GameStoreSteam").BoundingRectangle==bounds,"Filter rebuilt or shifted store tile");
        Check.That(p.Get("GameStoreRefresh:Steam",false).Properties.IsEnabled.ValueOrDefault==refreshEnabled,"Filter changed refresh availability");
        p.Click("GameSourceFilterAll");
        Check.Wait(()=>p.HasText("GameList","Fixture Arena")&&p.HasText("GameList","Fixture Orbit"),"All sources restores fixture games");
        Check.That(p.Get("GameStoreSteam").Patterns.Toggle.Pattern.ToggleState.Value==state,"All sources changed discovery");
        p.Capture(Path.Combine(c.Output,"stores-after-filter.png"));
        Evidence("GM-05","store-filter-preserves-discovery-state",new{source="Steam",initial=state.ToString(),refreshEnabled,identityPreserved=true,geometryPreserved=true,note="No real store scan; converse enable transition covered separately by product tests"});
        p.Nav("NavClips");p.Get("ImportClip");
    }
    internal static void Mixer(AcceptanceContext c)
    {
        var p=c.Page;p.Nav("NavClips");p.Get("ImportClip");p.OpenClip("fixture-a");
        p.Click("ModeAdvanced");p.Get("LaneGainPercent1");
        string initial=p.Value("LaneGainPercent1");
        Check.That(p.Maximum("LaneGain1")==200,"Advanced slider contract uses percent");
        double initialGain=p.Position("LaneGain1"),other=p.Position("LaneGain2");
        void SetAndObserve(string id,string value)
        {
            p.AdmitAction();
            p.Set(id,value);
            var field=p.Get(id,false);
            Check.Log("gain_readback",new{id,value=p.Value(id),focused=field.Properties.HasKeyboardFocus.ValueOrDefault,percent=p.Value("LaneGainPercent1"),db=p.Value("LaneGainDb1"),slider=p.Position("LaneGain1")});
            if(field.Properties.HasKeyboardFocus.ValueOrDefault)
            {
                // Semantic owned-element focus transition, never global keyboard input.
                p.Get("ModeAdvanced").Focus();
                Check.Wait(()=>!p.Get(id,false).Properties.HasKeyboardFocus.ValueOrDefault,"Gain field focus committed",5);
                Check.Log("gain_focus_commit",new{id,percent=p.Value("LaneGainPercent1"),db=p.Value("LaneGainDb1"),slider=p.Position("LaneGain1")});
            }
        }
        SetAndObserve("LaneGainPercent1","25%");
        Check.Wait(()=>Math.Abs(p.Position("LaneGain1")-25)<.001&&p.Value("LaneGainDb1")=="-12 dB","Percent field commits dB and slider");
        SetAndObserve("LaneGainDb1","-20");
        Check.Wait(()=>Math.Abs(p.Position("LaneGain1")-10)<.001&&p.Value("LaneGainPercent1")=="10%","dB field commits percent and slider");
        SetAndObserve("LaneGainPercent1","900");
        Check.Wait(()=>p.Value("LaneGainPercent1")=="10%","Invalid percent rejected");
        Check.That(Math.Abs(p.Position("LaneGain2")-other)<.001,"Other stem changed");
        p.Toggle("Track1");
        Check.Wait(()=>!p.Get("LaneGainPercent1",false).Properties.IsEnabled.ValueOrDefault,"Muted gain field disabled");
        p.Toggle("Track1");
        Check.Wait(()=>Math.Abs(p.Position("LaneGain1")-10)<.001&&p.Get("LaneGainPercent1").Properties.IsEnabled.ValueOrDefault,"Unmute restores gain");
        p.Click("ModeQuickEdit");
        Check.That(p.Maximum("QuickGain1")==2,"Quick slider contract uses linear gain");
        Check.Wait(()=>Math.Abs(p.Position("QuickGain1")-.1)<.001&&p.Value("QuickGainPercent1")=="10%","Quick mixer shares gain");
        p.Click("ModeAdvanced");
        Check.Wait(()=>p.Value("LaneGainPercent1")=="10%","Advanced retains gain");
        SetAndObserve("LaneGainPercent1",initial);
        Check.Wait(()=>Math.Abs(p.Position("LaneGain1")-initialGain)<.001,"Gain restored");
        Evidence("E-09","numeric-gain-roundtrip-mute-and-mode-continuity",new{percent="25% → 10%",db="-12 dB → -20 dB",invalidRejected=true,unrelatedStemPreserved=true,restored=true,note="Actual UI binding; decoded PCM and keyboard/physical tests separate"});
        p.Click("ModeWatch");p.Nav("NavClips");p.Get("ImportClip");
    }
}
