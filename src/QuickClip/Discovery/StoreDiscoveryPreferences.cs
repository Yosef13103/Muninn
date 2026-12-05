using System.Collections.Immutable;

namespace QuickClip.Discovery;

// Discovery preferences only. No catalogue UI filter, capture permission,
// manual entries, or clip-library operation is owned here.
internal static class StoreDiscoveryPreferences
{
    internal static readonly ImmutableArray<CatalogSource> Providers =
        [CatalogSource.Steam,CatalogSource.Epic,CatalogSource.Gog,CatalogSource.Xbox,
         CatalogSource.Ea,CatalogSource.Riot,CatalogSource.BattleNet,CatalogSource.Ubisoft,
         CatalogSource.Rockstar,CatalogSource.Heroic,CatalogSource.Origin,CatalogSource.Amazon,CatalogSource.Itch];

    internal static bool IsSupported(CatalogSource provider) =>
        Providers.Contains(provider) &&
        (provider is CatalogSource.Steam or CatalogSource.Epic or CatalogSource.Gog || LocalLaunchers.IsSupported(provider));

    // Materialize the old effective store grants before changing the periodic scan policy.
    // Opting out of background discovery does not revoke an already enabled catalog.
    internal static GameCatalogSettings SetAutoScan(GameCatalogSettings state,bool enabled) => state with
    {
        AutoScan=enabled,
        DiscoverSteam=state.DiscoverSteam??state.AutoScan,
        DiscoverEpic=state.DiscoverEpic??state.AutoScan
    };

    internal static GameCatalogSettings Set(GameCatalogSettings state,CatalogSource provider,bool enabled)
    {
        if(!IsSupported(provider))throw new ArgumentException("Unsupported store discovery provider.");
        var next=provider switch
        {
            CatalogSource.Steam=>state with{DiscoverSteam=enabled},
            CatalogSource.Epic=>state with{DiscoverEpic=enabled},
            CatalogSource.Gog=>state with{DiscoverGog=enabled},
            _=>state with{EnabledLaunchers=enabled?state.EnabledLaunchers.Remove(provider).Add(provider):state.EnabledLaunchers.Remove(provider)}
        };
        // Only the provider-wide key is affected. Custom folder/Steam-root grants
        // and their own exclusions remain exactly as configured.
        if(enabled)next=next with{DisabledSourceKeys=next.DisabledSourceKeys.Remove(new CatalogScope(provider).Key)};
        return next;
    }

    internal static GameCatalogSettings SetAll(GameCatalogSettings state,bool enabled)
    {
        foreach(var provider in Providers.Where(IsSupported))state=Set(state,provider,enabled);
        return state;
    }

    // The Games screen may browse retained provider rows even after discovery
    // is disabled. This projection is never used for capture matching, verified
    // executable selection, or mutating an active catalogue entry.
    internal static ImmutableArray<CatalogEntry> DisplayRows(GameCatalogSettings state)
    {
        var active=GameCatalogRuntime.Rows(state);
        var enabled=CatalogScope.Enabled(state).Where(s=>s.Root==null).Select(s=>s.Kind).ToHashSet();
        var disabled=Providers.Where(p=>IsSupported(p)&&!enabled.Contains(p)).ToHashSet();
        if(disabled.Count==0)return active;
        var display=CatalogClaims.Start(CatalogClaims.Reconfigure(state));
        foreach(var provider in disabled)display=Set(display,provider,true);
        // Do not project in-progress verification through an inactive provider.
        display=display with{ScanPreview=null};
        var identities=active.SelectMany(e=>e.AliasIds.Prepend(e.Id)).ToHashSet(StringComparer.Ordinal);
        var retained=CatalogClaims.Rows(display)
            .Where(e=>disabled.Contains(e.Source)&&!e.AliasIds.Prepend(e.Id).Any(identities.Contains))
            .Select(e=>e with{IsUnverified=true,UnverifiedExecutables=e.Executables});
        return [..active.Concat(retained).OrderBy(e=>e.DisplayName,StringComparer.OrdinalIgnoreCase)];
    }

    // Reconfigure once; save once; publish settings change only after persistence.
    // Stale snapshots and failed/throwing saves leave the prior state intact.
    internal static void Commit(GameCatalogSettings prior,GameCatalogSettings candidate,
        Func<GameCatalogSettings> read,Action<GameCatalogSettings> write,Func<bool> save,Action changed)
    {
        if(!ReferenceEquals(read(),prior))throw new InvalidOperationException("Discovery changed while editing. Refresh and try again.");
        var next=CatalogClaims.Reconfigure(candidate);
        write(next);
        try
        {
            if(!save())throw new IOException("Could not save game settings.");
        }
        catch{write(prior);throw;}
        changed();
    }
}
