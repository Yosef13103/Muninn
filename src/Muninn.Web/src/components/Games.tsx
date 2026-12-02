import type { Game } from '../bridge/types';
import { initial, swatch } from '../lib/format';
import { UNAVAILABLE } from '../lib/unavailable';
import type { AppState } from '../state/store';
import type { GameFilter, UiState } from '../state/ui';
import { Banner, Estate, Icon, UnavailableButton } from './common';
import type { Commands, UpdateUi } from './common';

interface GamesProps {
  app: AppState;
  ui: UiState;
  commands: Commands;
  update: UpdateUi;
}

const matchesFilter = (game: Game, filter: GameFilter): boolean =>
  filter === 'all' ||
  (filter === 'on' && game.enabled === true) ||
  (filter === 'off' && game.enabled === false) ||
  (filter === 'unknown' && game.enabled === null);

export function filterGames(items: readonly Game[], filter: GameFilter, query: string): Game[] {
  const needle = query.trim().toLowerCase();
  return items.filter(
    (game) => matchesFilter(game, filter) && (needle === '' || game.name.toLowerCase().includes(needle)),
  );
}

export function gameFilterCounts(items: readonly Game[]): Record<GameFilter, number> {
  return {
    all: items.length,
    on: items.filter((game) => game.enabled === true).length,
    off: items.filter((game) => game.enabled === false).length,
    unknown: items.filter((game) => game.enabled === null).length,
  };
}

/** Rows rendered at once; search narrows larger lists. */
export const MAX_GAME_ROWS = 200;

const recordingLabel = (enabled: boolean | null): string =>
  enabled === null ? 'Not reported' : enabled ? 'On' : 'Off';

const pillClass = (readiness: string | null): string =>
  readiness?.trim().toLowerCase() === 'ready' ? 'pill ok' : 'pill mute';

function GameDetail({ game, commands, update }: { game: Game; commands: Commands; update: UpdateUi }) {
  return (
    <aside className="gm-detail panel-c" aria-label="Game details">
      <div style={{ display: 'flex', gap: 12, alignItems: 'center', padding: '16px 16px 8px' }}>
        <span
          className="gsw"
          style={{ width: 40, height: 40, borderRadius: 11, fontSize: 16, background: swatch(game.name) }}
        >
          {initial(game.name)}
        </span>
        <div style={{ flex: 1, minWidth: 0 }}>
          <div style={{ fontWeight: 600, fontSize: 15 }}>{game.name}</div>
          <div className="sub">{game.provider ?? 'Source not reported'}</div>
        </div>
        <button
          type="button"
          className="btn ghost sm icon"
          onClick={() => update({ selectedGameId: null })}
          aria-label="Close details"
        >
          <Icon name="x" />
        </button>
      </div>
      <div style={{ padding: '0 16px 16px', display: 'flex', flexDirection: 'column', gap: 12 }}>
        <span className={pillClass(game.readiness)} style={{ alignSelf: 'flex-start' }}>
          {game.readiness ?? 'Readiness unknown'}
        </span>
        <div className="frow">
          <span style={{ color: 'var(--fg1)' }}>Record this game</span>
          {game.enabled === null ? (
            <span className="sub">Not reported</span>
          ) : (
            <UnavailableButton
              className={game.enabled ? 'sw on' : 'sw'}
              label={`Record ${game.name}: ${recordingLabel(game.enabled)}`}
              reason={UNAVAILABLE.games}
              pressed={game.enabled}
            />
          )}
        </div>
        <div style={{ display: 'flex', gap: 6 }}>
          <button
            type="button"
            className="btn sm"
            onClick={() => {
              commands.setFavorite(false);
              commands.setQuery(game.name);
              update({ screen: 'clips' });
            }}
          >
            Search clips for this name
          </button>
          <div className="grow" />
          <UnavailableButton className="btn sm ghost danger" reason={UNAVAILABLE.games}>
            Remove
          </UnavailableButton>
        </div>
      </div>
    </aside>
  );
}

export function Games({ app, ui, commands, update }: GamesProps) {
  const ready = app.connection === 'ready';
  const games = ready ? app.games : null;
  const rows = games ? filterGames(games.items, ui.gameFilter, ui.gameQuery) : [];
  const selected = games?.items.find((game) => game.id === ui.selectedGameId) ?? null;
  const subtitle = !games
    ? ''
    : games.complete
      ? `${games.items.length} ${games.items.length === 1 ? 'game' : 'games'}`
      : 'List incomplete';

  const retry = (
    <button type="button" className="btn pri" onClick={() => commands.refresh()}>
      <Icon name="refresh" />
      Try again
    </button>
  );

  let body;
  if (app.connection === 'connecting') {
    body = <Estate icon="pad" title="Loading games…" role="status" />;
  } else if (!games) {
    body = (
      <Estate
        icon="pad"
        error
        title="Games unavailable"
        role="alert"
        actions={app.connection === 'error' ? retry : undefined}
      >
        {app.error?.message}
      </Estate>
    );
  } else if (games.items.length === 0) {
    body = games.complete ? (
      <Estate icon="pad" title="No games yet">
        The host reports no games.
      </Estate>
    ) : (
      <Estate icon="pad" title="Game list unavailable" role="status" actions={retry}>
        This host can’t provide the game list yet. That doesn’t mean no games are set up.
      </Estate>
    );
  } else {
    body = (
      <>
        <div className="gtable" role="table" aria-label="Games">
          <div className="gtr head" role="row">
            <span />
            <span>Name</span>
            <span className="c3">Found via</span>
            <span className="c4">Recording</span>
            <span>Status</span>
            <span />
          </div>
          {rows.slice(0, MAX_GAME_ROWS).map((game) => {
            const on = selected?.id === game.id;
            return (
              <button
                key={game.id}
                type="button"
                className={on ? 'gtr on' : 'gtr'}
                role="row"
                onClick={() => update({ selectedGameId: game.id })}
                aria-pressed={on}
              >
                <span className="gsw" style={{ background: swatch(game.name) }}>
                  {initial(game.name)}
                </span>
                <span style={{ minWidth: 0 }}>
                  <span
                    style={{
                      display: 'block',
                      fontWeight: 500,
                      overflow: 'hidden',
                      textOverflow: 'ellipsis',
                      whiteSpace: 'nowrap',
                    }}
                  >
                    {game.name}
                  </span>
                </span>
                <span className="c3 sub">{game.provider ?? '—'}</span>
                <span className="c4 sub">{recordingLabel(game.enabled)}</span>
                <span>
                  <span className={pillClass(game.readiness)}>{game.readiness ?? 'Unknown'}</span>
                </span>
                <Icon name="chevr" className="ic-14" style={{ color: 'var(--fg3)' }} />
              </button>
            );
          })}
        </div>
        {rows.length > MAX_GAME_ROWS ? (
          <p className="sub">
            Showing {MAX_GAME_ROWS} of {rows.length}. Search to narrow the list.
          </p>
        ) : null}
        {rows.length === 0 ? (
          <Estate title="No games match">Try another name or filter.</Estate>
        ) : null}
      </>
    );
  }

  return (
    <>
      <div className="hdr">
        <button
          type="button"
          className="btn ghost icon drawer-btn"
          onClick={() => update({ drawer: true })}
          aria-label="Show filters"
        >
          <Icon name="menu" />
        </button>
        <span className="htitle">Games &amp; apps</span>
        <span className="hsub">{subtitle}</span>
        <div className="grow" />
        <UnavailableButton className="btn sm" reason={UNAVAILABLE.scan}>
          <Icon name="refresh" />
          Scan now
        </UnavailableButton>
        <UnavailableButton className="btn sm pri" reason={UNAVAILABLE.games}>
          <Icon name="plus" />
          Add game…
        </UnavailableButton>
      </div>
      <div className="gm-wrap">
        <div className="gm-list">
          {games && !games.complete && games.items.length > 0 ? (
            <Banner icon="info" warn>
              <span>This list is incomplete. Some games may be missing.</span>
            </Banner>
          ) : null}
          <div className="gm-sec">Games</div>
          <div className="disc-row">
            <span style={{ flex: 1, minWidth: 240 }}>
              <b style={{ fontWeight: 600 }}>Discover installed games automatically</b>
              <br />
              <span className="sub">Discovery settings are not reported to this window.</span>
            </span>
            <label className="tsearch" style={{ flex: '0 1 240px', background: 'var(--panel)' }}>
              <Icon name="search" className="ic-14" />
              <input
                type="text"
                placeholder="Search games"
                value={ui.gameQuery}
                onChange={(event) => update({ gameQuery: event.target.value })}
                aria-label="Search games"
              />
            </label>
          </div>
          <div style={{ height: 10 }} />
          {body}
        </div>
        {selected ? <GameDetail game={selected} commands={commands} update={update} /> : null}
      </div>
    </>
  );
}
