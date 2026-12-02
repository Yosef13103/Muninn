import { formatSize } from '../lib/format';
import { UNAVAILABLE } from '../lib/unavailable';
import type { AppState } from '../state/store';
import type { GameFilter, UiState } from '../state/ui';
import { Icon, UnavailableButton } from './common';
import type { Commands, UpdateUi } from './common';
import { gameFilterCounts } from './Games';
import { SETTINGS_NAV, SETTINGS_SECTIONS } from './settingsCatalog';

interface SidebarProps {
  app: AppState;
  ui: UiState;
  commands: Commands;
  update: UpdateUi;
  narrow: boolean;
}

function LibrarySidebar({ app, commands, update }: SidebarProps) {
  const { favorite, query, filter, filterValue } = app.view;
  const summary = app.connection === 'ready' && app.library?.available ? app.library : null;
  const total = app.connection === 'ready' && app.library?.available ? String(app.library.total) : '';
  const showAll = () => {
    commands.setLibraryFilter('all', '', { favorite: false });
    update({ drawer: false });
  };
  const allOn = !favorite && query === '' && filter === 'all';
  const browse = (kind: 'combined' | 'game' | 'tag' | 'folder', value = '') => {
    commands.setLibraryFilter(kind, value, { favorite: false });
    update({ drawer: false });
  };
  return (
    <>
      <div className="side-top">
        <span className="t">Library</span>
        {app.capabilities.includes('library.import') && summary ?
          <button type="button" className="btn ghost sm icon" aria-label="Import a video copy"
            disabled={app.importing} onClick={commands.importClip}><Icon name="plus" /></button>
          : <UnavailableButton className="btn ghost sm icon" label="Import or add" reason={UNAVAILABLE.import}>
            <Icon name="plus" />
          </UnavailableButton>}
      </div>
      <div className="side-scroll">
        <button type="button" className={allOn ? 'si on' : 'si'} onClick={showAll} aria-pressed={allOn}>
          <Icon name="grid" />
          All clips<span className="n">{total}</span>
        </button>
        <button
          type="button"
          className={favorite && filter === 'all' ? 'si on' : 'si'}
          onClick={() => {
            commands.setLibraryFilter('all', '', { favorite: true });
            update({ drawer: false });
          }}
          aria-pressed={favorite && filter === 'all'}
        >
          <Icon name="star" />
          Favorites<span className="n">{summary?.favorites}</span>
        </button>
        <button type="button" className={filter === 'combined' ? 'si on' : 'si'}
          disabled={!summary} aria-pressed={filter === 'combined'} onClick={() => browse('combined')}>
          <Icon name="layers" />Combined<span className="n">{summary?.combined}</span>
        </button>
        {(['game', 'tag'] as const).map(kind => {
          const facets = kind === 'game' ? summary?.games : summary?.tags;
          return <div key={kind}>
            <div className="sec-t"><Icon name={kind === 'game' ? 'pad' : 'tag'} />{kind === 'game' ? 'Games' : 'Tags'}</div>
            {facets?.map(facet => <button type="button" key={facet.name}
              className={filter === kind && filterValue === facet.name ? 'si on' : 'si'}
              aria-pressed={filter === kind && filterValue === facet.name} onClick={() => browse(kind, facet.name)}>
              <span title={facet.name} style={{overflow:'hidden', textOverflow:'ellipsis', whiteSpace:'nowrap'}}>{facet.name}</span>
              <span className="n">{facet.count}</span>
            </button>)}
            {facets?.length === 200 && <div className="si">Top 200 shown</div>}
          </div>;
        })}
        <div>
          <div className="sec-t"><Icon name="folder" />Folders</div>
          {summary?.folders.map(folder => <button type="button" key={folder.id}
            className={filter === 'folder' && filterValue === folder.id ? 'si on' : 'si'}
            aria-pressed={filter === 'folder' && filterValue === folder.id}
            onClick={() => browse('folder', folder.id)}>
            <span title={folder.game ? folder.name + ' - ' + folder.game : folder.name}
              style={{overflow:'hidden', textOverflow:'ellipsis', whiteSpace:'nowrap'}}>
              {folder.name}{folder.game ? ' - ' + folder.game : ''}
            </span>
            <span className="n">{folder.count}</span>
          </button>)}
          {summary?.folders.length === 200 && <div className="si">Top 200 shown</div>}
        </div>
        <UnavailableButton className="sec-t" reason={UNAVAILABLE.libraryFilter}><Icon name="project" />Projects</UnavailableButton>
        <div style={{ height: 8 }} />
        <UnavailableButton className="si" reason={UNAVAILABLE.libraryFilter}>
          <Icon name="trash" />
          Recently deleted<span className="n" />
        </UnavailableButton>
      </div>
      <div className="side-foot">
        <span>
          {app.library === null
            ? 'Library status unknown'
            : app.library.available
              ? `${app.library.total} ${app.library.total === 1 ? 'clip' : 'clips'}`
              : 'Library unavailable'}
        </span>
        <span title="Sum of indexed clip file sizes; excludes pooled media, retained originals and other files.">{summary ? ` | ${formatSize(summary.indexedBytes)} indexed` : ' | Storage usage not reported'}</span>
      </div>
    </>
  );
}

const GAME_FILTERS: { key: GameFilter; label: string; icon: string }[] = [
  { key: 'all', label: 'All games', icon: 'pad' },
  { key: 'on', label: 'Recording on', icon: 'check' },
  { key: 'off', label: 'Recording off', icon: 'x' },
  { key: 'unknown', label: 'Not reported', icon: 'info' },
];

function GamesSidebar({ app, ui, update }: SidebarProps) {
  const games = app.connection === 'ready' ? app.games : null;
  const counts = gameFilterCounts(games?.items ?? []);
  return (
    <>
      <div className="side-top">
        <span className="t">Games &amp; apps</span>
      </div>
      <div className="side-scroll">
        {GAME_FILTERS.map((filter) => {
          const on = ui.gameFilter === filter.key;
          return (
            <button
              key={filter.key}
              type="button"
              className={on ? 'si on' : 'si'}
              onClick={() => update({ gameFilter: filter.key, drawer: false })}
              aria-pressed={on}
            >
              <Icon name={filter.icon} />
              {filter.label}
              {/* Counts of an incomplete list would read as totals, so they are omitted. */}
              <span className="n">{games?.complete ? counts[filter.key] : ''}</span>
            </button>
          );
        })}
        <div className="sec-t" style={{ cursor: 'default' }}>
          Game stores
        </div>
        <div className="si" style={{ cursor: 'default' }}>
          <Icon name="store" />
          Store scanning not reported
        </div>
        <div className="sec-t" style={{ cursor: 'default' }}>
          Folders and collections
        </div>
        <UnavailableButton className="si" reason={UNAVAILABLE.games}>
          <Icon name="folderplus" />
          Add folder or collection…
        </UnavailableButton>
      </div>
    </>
  );
}

function SettingsSidebar({ ui, update }: SidebarProps) {
  return (
    <>
      <div className="side-top">
        <span className="t">Settings</span>
      </div>
      <div className="side-scroll">
        {SETTINGS_NAV.map((group) => (
          <div key={group.head} style={{ display: 'contents' }}>
            <div className="sec-t" style={{ cursor: 'default' }}>
              {group.head}
            </div>
            {group.entries.map((key) => {
              if (key === 'games') {
                return (
                  <button key={key} type="button" className="si" onClick={() => update({ screen: 'games' })}>
                    <Icon name="pad" />
                    Games &amp; apps
                    <Icon name="open" className="ic-12" style={{ marginLeft: 'auto' }} />
                  </button>
                );
              }
              const section = SETTINGS_SECTIONS[key];
              const on = ui.settingsSection === key && ui.settingsQuery.trim() === '';
              return (
                <button
                  key={key}
                  type="button"
                  className={on ? 'si on' : 'si'}
                  onClick={() => update({ settingsSection: key, settingsQuery: '', drawer: false })}
                  aria-current={on ? 'page' : undefined}
                >
                  <Icon name={section.icon} />
                  {section.title}
                  {section.planned ? (
                    <span className="ann planned" style={{ marginLeft: 'auto' }}>
                      Planned
                    </span>
                  ) : null}
                </button>
              );
            })}
          </div>
        ))}
      </div>
    </>
  );
}

const SIDE_LABELS = { clips: 'Library', games: 'Game filters', settings: 'Settings categories' } as const;

export function Sidebar(props: SidebarProps) {
  const { screen } = props.ui;
  if (screen !== 'clips' && screen !== 'games' && screen !== 'settings') return null;
  return (
    <aside className={props.narrow ? 'side drawer' : 'side'} aria-label={SIDE_LABELS[screen]}>
      {screen === 'clips' ? <LibrarySidebar {...props} /> : null}
      {screen === 'games' ? <GamesSidebar {...props} /> : null}
      {screen === 'settings' ? <SettingsSidebar {...props} /> : null}
    </aside>
  );
}
