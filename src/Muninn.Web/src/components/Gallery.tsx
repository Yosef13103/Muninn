import type { Clip } from '../bridge/types';
import { groupByDay } from '../lib/format';
import { gridColumns } from '../lib/presentation';
import { UNAVAILABLE } from '../lib/unavailable';
import { PAGE_SIZE } from '../state/store';
import type { AppState } from '../state/store';
import type { ThumbSize, UiState } from '../state/ui';
import { ClipCard } from './ClipCard';
import { Banner, Estate, Icon, UnavailableButton } from './common';
import type { Commands, UpdateUi } from './common';

interface GalleryProps {
  app: AppState;
  ui: UiState;
  commands: Commands;
  update: UpdateUi;
  width: number;
  sideShown: boolean;
  /** Injectable for deterministic day labels. */
  now?: Date;
}

const SIZES: { key: ThumbSize; label: string; aria: string }[] = [
  { key: 's', label: 'S', aria: 'Small thumbnails' },
  { key: 'm', label: 'M', aria: 'Medium thumbnails' },
  { key: 'l', label: 'L', aria: 'Large thumbnails' },
];

function RetryButton({ commands }: { commands: Commands }) {
  return (
    <button type="button" className="btn pri" onClick={() => commands.refresh()}>
      <Icon name="refresh" />
      Try again
    </button>
  );
}

function Skeletons({ grid }: { grid: string }) {
  return (
    <div role="status">
      <div className="day-h">
        <span className="t">Loading your clips…</span>
      </div>
      <div className={grid} aria-hidden="true">
        {Array.from({ length: 8 }, (_, index) => (
          <div key={index}>
            <div className="skel" />
            <div className="skel-l" />
            <div className="skel-l s" />
          </div>
        ))}
      </div>
    </div>
  );
}

function Results({ app, commands, update, grid, now }: GalleryProps & { grid: string }) {
  const { connection, page, view } = app;
  const clearFilters = () => {
    commands.setLibraryFilter('all', '', { favorite: false });
  };

  if (connection === 'connecting') return <Skeletons grid={grid} />;
  if (connection === 'unavailable') {
    return (
      <Estate icon="drive" error title="Not connected to Muninn" role="alert">
        {app.error?.message ?? 'Open this interface from the Muninn app.'}
      </Estate>
    );
  }
  if (connection === 'error') {
    return (
      <Estate icon="drive" error title="Muninn didn’t respond" role="alert" actions={<RetryButton commands={commands} />}>
        {app.error?.message} <span className="mono">({app.error?.code})</span>
      </Estate>
    );
  }
  if (page.status === 'unsupported') {
    return (
      <Estate icon="film" title="Library unavailable" role="status" actions={<RetryButton commands={commands} />}>
        {page.error?.message}
      </Estate>
    );
  }
  if (page.status === 'error') {
    return (
      <Estate
        icon="drive"
        error
        title="Your clips couldn’t be loaded"
        role="alert"
        actions={<RetryButton commands={commands} />}
      >
        {page.error?.message} <span className="mono">({page.error?.code})</span>
      </Estate>
    );
  }
  if (page.items.length === 0) {
    if (page.status !== 'ready') return <Skeletons grid={grid} />;
    if (view.query !== '' || view.favorite || view.filter !== 'all') {
      return (
        <Estate
          icon="search"
          title="No clips match"
          actions={
            <button type="button" className="btn" onClick={clearFilters}>
              Clear search and filters
            </button>
          }
        >
          Try a different search, or show all clips.
        </Estate>
      );
    }
    return (
      <Estate
        icon="film"
        title="No clips yet"
        actions={
          <>
            {app.capabilities.includes('library.import') && app.library?.available ?
              <button type="button" className="btn" disabled={app.importing} onClick={commands.importClip}>
                <Icon name="import" />{app.importing ? 'Choosing video...' : 'Import a video copy'}
              </button> : <UnavailableButton className="btn" reason={UNAVAILABLE.import}>
                <Icon name="import" />Import clips
              </UnavailableButton>}
            <button
              type="button"
              className="btn"
              onClick={() => update({ screen: 'settings', settingsSection: 'recording', settingsQuery: '' })}
            >
              Recording settings
            </button>
          </>
        }
      >
        Clips you save will appear here.
      </Estate>
    );
  }

  const open = (clip: Clip) => update({ screen: 'player', selectedClip: clip });
  const edit = (clip: Clip) => update({ screen: 'quick', selectedClip: clip });
  const last = view.offset + page.items.length;
  const busy = page.status === 'loading';

  return (
    <div aria-busy={busy} style={busy ? { opacity: 0.6 } : undefined}>
      {page.stale ? (
        <Banner icon="info" warn>
          <span>The library changed while loading. These results may be out of date.</span>
          <div className="grow" />
          <button type="button" className="btn sm" onClick={() => commands.refresh()}>
            Refresh
          </button>
        </Banner>
      ) : null}
      {groupByDay(page.items, now ?? new Date()).map((group) => (
        <section key={group.key} aria-label={group.label}>
          <div className="day-h">
            <span className="t">{group.label}</span>
            <span className="m">{group.meta}</span>
          </div>
          <div className={grid}>
            {group.clips.map((clip) => (
              <ClipCard key={clip.id} clip={clip} onOpen={open} onEdit={edit} {...(app.capabilities.includes('library.annotation')&&app.capabilities.includes('library.saveAnnotation')&&commands.readAnnotation&&commands.saveAnnotation?{onFavorite:async(item:Clip)=>{
                const current=await commands.readAnnotation!(item.id);
                await commands.saveAnnotation!(item.id,{...current,favorite:!item.favorite});
              }}:{})} />
            ))}
          </div>
        </section>
      ))}
      {page.total > PAGE_SIZE || view.offset > 0 ? (
        <nav
          aria-label="Clip pages"
          style={{ display: 'flex', gap: 10, alignItems: 'center', justifyContent: 'center', padding: '20px 0' }}
        >
          <button
            type="button"
            className="btn sm"
            disabled={busy || view.offset === 0}
            onClick={() => commands.setOffset(view.offset - PAGE_SIZE)}
          >
            <Icon name="back" />
            Previous
          </button>
          <span className="sub tnum">
            {view.offset + 1}–{last} of {page.total}
          </span>
          <button
            type="button"
            className="btn sm"
            disabled={busy || last >= page.total}
            onClick={() => commands.setOffset(view.offset + PAGE_SIZE)}
          >
            Next
            <Icon name="chevr" />
          </button>
        </nav>
      ) : null}
    </div>
  );
}

export function Gallery(props: GalleryProps) {
  const { app, ui, commands, update, width, sideShown } = props;
  const { view, page } = app;
  const grid = `grid cols-${gridColumns(width, ui.size, ui.dense, sideShown)}`;
  const title = view.query !== '' ? 'Search results' : view.filter === 'combined' ? 'Combined clips'
    : view.filter === 'folder' ? app.library?.folders.find(folder => folder.id === view.filterValue)?.name ?? 'Folder'
    : view.filter !== 'all' ? view.filterValue : view.favorite ? 'Favorites' : 'All clips';
  const ready = app.connection === 'ready';
  const subtitle = !ready
    ? ''
    : page.status === 'loading'
      ? 'Updating…'
      : page.status === 'ready'
        ? `${page.total} ${page.total === 1 ? 'clip' : 'clips'}`
        : '';
  const browsable = ready && page.status !== 'unsupported';

  return (
    <>
      <div className="hdr">
        <button
          type="button"
          className="btn ghost icon drawer-btn"
          onClick={() => update({ drawer: true })}
          aria-label="Show library"
        >
          <Icon name="menu" />
        </button>
        <span className="htitle">{title}</span>
        <span className="hsub" aria-live="polite">
          {subtitle}
        </span>
        {view.query !== '' ? (
          <button
            type="button"
            className="chip on"
            onClick={() => commands.setQuery('')}
            aria-label={`Remove search ${view.query}`}
          >
            “{view.query}”
            <Icon name="x" className="ic-12" />
          </button>
        ) : null}
        <div className="grow" />
        <button
          type="button"
          className={view.favorite ? 'btn ghost sm on' : 'btn ghost sm'}
          onClick={() => commands.setFavorite(!view.favorite)}
          aria-pressed={view.favorite}
          title="Favorites only"
          disabled={!browsable}
        >
          <Icon name="star" />
          <span className="hide-900">Favorites</span>
        </button>
        <button
          type="button"
          className="btn ghost sm"
          onClick={() => commands.setSort(view.sort === 'newest' ? 'oldest' : 'newest')}
          disabled={!browsable}
        >
          <Icon name="sort" />
          <span className="hide-900">{view.sort === 'newest' ? 'Newest first' : 'Oldest first'}</span>
        </button>
        <div className="seg" role="group" aria-label="Thumbnail size">
          {SIZES.map((size) => (
            <button
              key={size.key}
              type="button"
              className={ui.size === size.key ? 'on' : ''}
              onClick={() => update({ size: size.key })}
              aria-pressed={ui.size === size.key}
              aria-label={size.aria}
            >
              {size.label}
            </button>
          ))}
        </div>
        <UnavailableButton className="btn ghost sm" label="Select" reason={UNAVAILABLE.select}>
          <Icon name="select" />
          <span className="hide-900">Select</span>
        </UnavailableButton>
      </div>
      {/* Keyed by page so a new page or filter starts at the top. */}
      <div className="gscroll" key={`${view.offset}|${view.sort}|${view.favorite}|${view.filter}|${view.filterValue}|${view.query}`}>
        <Results {...props} grid={grid} />
      </div>
    </>
  );
}
