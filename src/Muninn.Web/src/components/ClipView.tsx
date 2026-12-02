// Watch / Quick edit / Advanced. Shows real clip metadata. Playback is live only when the
// host advertises a native player; editing has no service, so it stays disabled and explained.
import { useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore } from 'react';
import { PLAYBACK_COMMAND_CAPABILITY } from '../bridge/types';
import type { Clip, PlaybackAction } from '../bridge/types';
import { formatDateTime, formatDuration, formatSize, formatTime } from '../lib/format';
import { bindSurface } from '../lib/surface';
import { UNAVAILABLE } from '../lib/unavailable';
import { IDLE_PLAYBACK, playbackSupported } from '../state/playback';
import type { PlaybackController, PlaybackView } from '../state/playback';
import type { AppState } from '../state/store';
import type { Screen, UiState } from '../state/ui';
import { Estate, Icon, Thumbnail, UnavailableButton } from './common';
import { EDIT_EXPORT_FORM, EditorPanel } from './EditorPanel';
import type { EditorApi } from '../state/editor';
import type { Commands, UpdateUi } from './common';
import { AnnotationPanel } from './AnnotationPanel';

interface ClipViewProps {
  app: AppState;
  ui: UiState;
  update: UpdateUi;
  playback?: PlaybackController;
  editor?: EditorApi; commands?: Commands;
  /** Something is layered over the page, so native video must be hidden. */
  overlay?: boolean;
}

/** The live player for the selected clip; null when this host offers none. */
interface PlaybackBinding {
  controller: PlaybackController;
  view: PlaybackView;
  blocked: boolean;
  canCommand: boolean;
  previous: (() => void) | null;
  next: (() => void) | null;
  fullscreen?: boolean;
  toggleFullscreen?: ()=>void;
}

const noSubscription = (): (() => void) => () => undefined;
const idleView = (): PlaybackView => IDLE_PLAYBACK;

/** Prefer the freshest copy of the selected clip from the current page. */
export function resolveClip(app: AppState, ui: UiState): { clip: Clip | null; listed: boolean } {
  const selected = ui.selectedClip;
  if (!selected) return { clip: null, listed: false };
  const fresh = app.page.items.find((item) => item.id === selected.id);
  return { clip: fresh ?? selected, listed: fresh !== undefined };
}

/** Navigate only among current, confirmed library results; never guess across unloaded pages. */
export function adjacentClip(items: readonly Clip[], id: string, direction: -1 | 1): Clip | null {
  const index = items.findIndex((item) => item.id === id);
  return index < 0 ? null : items[index + direction] ?? null;
}

const WORKSPACES: { screen: Screen; label: string; icon: string }[] = [
  { screen: 'player', label: 'Watch', icon: 'play' },
  { screen: 'quick', label: 'Quick edit', icon: 'scissors' },
  { screen: 'adv', label: 'Advanced', icon: 'sliders' },
];

/**
 * Save and share actions in design order: Export as new (accent), Share (secondary),
 * Replace original (secondary, destructive). Swap in real buttons as services land.
 */
export function ClipActions({ editing = false, enabled = false, ready = false, openEditor, replaceEnabled = false }: {
  editing?: boolean; enabled?: boolean; ready?: boolean; openEditor?: () => void; replaceEnabled?: boolean;
} = {}) {
  return (
    <>
      {enabled ? editing ? <button type="submit" form={EDIT_EXPORT_FORM} className="btn pri" disabled={!ready}><Icon name="export" /> Export as new</button>
        : <button type="button" className="btn pri" onClick={openEditor}><Icon name="export" /> Export as new</button>
        : <UnavailableButton className="btn pri" label="Export as new" reason={UNAVAILABLE.exportClip}>
          <Icon name="export" /> Export as new
        </UnavailableButton>}
      {enabled ? editing ? <button type="submit" form={EDIT_EXPORT_FORM} data-share="true" className="btn" disabled={!ready}><Icon name="share" /> Share</button>
        : <button type="button" className="btn" onClick={openEditor}><Icon name="share" /> Prepare share</button>
        : <UnavailableButton className="btn" label="Share" reason={UNAVAILABLE.share}><Icon name="share" /><span className="hide-900">Share</span></UnavailableButton>}
      {replaceEnabled && editing ? <button type="submit" form={EDIT_EXPORT_FORM} data-replace="true" className="btn danger" disabled={!ready}><Icon name="save" /> Replace original</button> : <UnavailableButton className="btn danger" label="Replace original" reason={UNAVAILABLE.replace}>
        <Icon name="save" />
        <span className="hide-900">Replace original</span>
      </UnavailableButton>}
    </>
  );
}

const FRAME = { width: 'min(100cqw, calc(100cqh * 16 / 9))', aspectRatio: '16 / 9' } as const;

/** What shows in the frame whenever the native window is not covering it. */
function viewerStatus({ view, blocked }: PlaybackBinding): string | null {
  if (view.phase === 'failed') return 'Playback is unavailable.';
  if (blocked) return 'Video is hidden while another layer is open.';
  if (!view.media) return 'Opening video…';
  if (view.media.status === 'loading') return 'Loading video…';
  return view.media.status === 'ended' ? 'Playback ended.' : null;
}

function Viewer({ clip, reason, playback }: { clip: Clip; reason: string; playback: PlaybackBinding | null }) {
  // Dedicated geometry element: the host places its window exactly over this box.
  const surface = useRef<HTMLDivElement>(null);
  const controller = playback?.controller;
  const blocked = playback?.blocked ?? false;
  const clipId = clip.id;

  useLayoutEffect(() => {
    const element = surface.current;
    if (!controller || !element) return undefined;
    return bindSurface(element, (layout) => controller.layout(clipId, layout), blocked);
  }, [controller, clipId, blocked]);

  const label = playback ? viewerStatus(playback) : reason;
  return (
    <div className="stagev" style={{ containerType: 'size' }}>
      <div ref={surface} className="frame" style={{ ...FRAME, position: 'relative', background: '#000', overflow: 'hidden' }}>
        {!(playback && !blocked && (playback.view.media?.status === 'ready' || playback.view.media?.status === 'ended')) && <Thumbnail key={clip.id} url={clip.thumbnailUrl} />}
        {label ? (
          <span className="crop-lab" role="status" style={{ bottom: '50%', transform: 'translate(-50%, 50%)' }}>
            {label}
          </span>
        ) : null}
      </div>
    </div>
  );
}

/** Live controls. Every value shown is the player's last report. */
function LiveTransport({ clip, playback }: { clip: Clip; playback: PlaybackBinding }) {
  const { controller, view, canCommand } = playback;
  // A drag shows the requested value until the pointer or key is released.
  const [seekDraft, setSeekDraft] = useState<number | null>(null);
  const [volumeDraft, setVolumeDraft] = useState<number | null>(null);
  const media = view.media;
  const usable =
    canCommand && view.phase === 'active' && (media?.status === 'ready' || media?.status === 'ended');
  const reason = !canCommand ? UNAVAILABLE.playbackControls : usable ? null : 'The player is not ready.';
  const duration = media?.durationSeconds ?? null;
  const position = media?.positionSeconds ?? null;
  const seekable = usable && duration !== null && duration > 0 && position !== null;
  const playing = media?.status === 'ready' && !media.paused;
  const muted = media?.muted ?? false;
  const shown = seekDraft ?? position;
  const problem = view.error
    ? `Playback unavailable: ${view.error.message}`
    : view.commandError
      ? `That control failed: ${view.commandError.message}`
      : !canCommand
        ? UNAVAILABLE.playbackControls
        : null;

  const run = (action: PlaybackAction, value?: number): void => controller.command(clip.id, action, value);
  const toggle = (): void => {
    if (playing) {
      run('pause');
      return;
    }
    if (media?.status === 'ended') run('seek', 0);
    run('play');
  };
  const endSeek = (): void => setSeekDraft(null);
  const endVolume = (): void => setVolumeDraft(null);

  return (
    <div className="pctl">
      <input
        type="range"
        style={{ width: '100%' }}
        min={0}
        max={duration ?? 0}
        step="any"
        value={shown ?? 0}
        disabled={!seekable}
        aria-label="Playback position"
        aria-valuetext={`${formatDuration(shown)} of ${formatDuration(duration)}`}
        title={reason ?? 'Playback position'}
        onChange={(event) => {
          const next = Number(event.target.value);
          setSeekDraft(next);
          run('seek', next);
        }}
        onPointerUp={endSeek}
        onKeyUp={endSeek}
        onBlur={endSeek}
      />
      <div className="prow">
        <button type="button" className="btn ghost icon" aria-label="Previous clip" title={playback.previous ? "Previous clip" : "Beginning of current results"} disabled={!playback.previous || playback.blocked} onClick={playback.previous ?? undefined}>
          <Icon name="skipstart" />
        </button>
        <button
          type="button"
          className="btn ghost sm"
          aria-label="Previous frame"
          title={reason ?? 'Previous frame'}
          disabled={!usable}
          onClick={() => run('stepBackward')}
        >
          −1f
        </button>
        <button
          type="button"
          className={playing ? 'btn sm' : 'btn icon'}
          aria-label={playing ? 'Pause' : 'Play'}
          title={reason ?? (playing ? 'Pause' : 'Play')}
          disabled={!usable}
          onClick={toggle}
        >
          {playing ? 'Pause' : <Icon name="play" />}
        </button>
        <button
          type="button"
          className="btn ghost sm"
          aria-label="Next frame"
          title={reason ?? 'Next frame'}
          disabled={!usable}
          onClick={() => run('stepForward')}
        >
          +1f
        </button>
        <button type="button" className="btn ghost icon" aria-label="Next clip" title={playback.next ? "Next clip" : "End of current results"} disabled={!playback.next || playback.blocked} onClick={playback.next ?? undefined}>
          <Icon name="skipend" />
        </button>
        <span className="tc" style={{ padding: '0 8px', fontSize: 13 }}>
          {formatDuration(shown)} <span className="sub">/ {formatDuration(duration)}</span>
        </span>
        {problem ? (
          <span className="sub" role="status">
            {problem}
          </span>
        ) : null}
        {view.phase === 'failed' ? (
          <button type="button" className="btn sm" onClick={() => controller.open(clip.id)}>
            Retry playback
          </button>
        ) : null}
        <div className="grow" />
        <button
          type="button"
          className={muted ? 'btn sm' : 'btn ghost icon'}
          aria-label="Mute"
          aria-pressed={muted}
          title={reason ?? (muted ? 'Unmute' : 'Mute')}
          disabled={!usable}
          onClick={() => run(muted ? 'unmute' : 'mute')}
        >
          <Icon name="volume" />
          {muted ? 'Muted' : null}
        </button>
        <input
          style={{ width: 90 }}
          type="range"
          min={0}
          max={100}
          step={1}
          value={volumeDraft ?? media?.volume ?? 0}
          disabled={!usable}
          aria-label="Volume"
          title={reason ?? 'Volume'}
          onChange={(event) => {
            const next = Number(event.target.value);
            setVolumeDraft(next);
            run('volume', next);
          }}
          onPointerUp={endVolume}
          onKeyUp={endVolume}
          onBlur={endVolume}
        />
        {playback.toggleFullscreen ? <button type="button" className="btn ghost icon" aria-label={playback.fullscreen?'Exit full screen':'Full screen'} aria-pressed={!!playback.fullscreen}
          disabled={!usable} onClick={playback.toggleFullscreen}><Icon name="expand"/></button> :
          <UnavailableButton className="btn ghost icon" label="Full screen" reason={UNAVAILABLE.fullscreen}><Icon name="expand"/></UnavailableButton>}
      </div>
    </div>
  );
}

function Transport({ clip, playback }: { clip: Clip; playback: PlaybackBinding | null }) {
  if (playback) return <LiveTransport key={clip.id} clip={clip} playback={playback} />;
  return (
    <div className="pctl">
      <div
        className="scrub"
        role="slider"
        aria-label="Playback position"
        aria-disabled="true"
        aria-valuemin={0}
        aria-valuemax={clip.durationSeconds ?? 0}
        aria-valuenow={0}
        title={UNAVAILABLE.playback}
      >
        <span className="trk" />
      </div>
      <div className="prow">
        <UnavailableButton className="btn ghost icon" label="Previous clip" reason={UNAVAILABLE.playback}>
          <Icon name="skipstart" />
        </UnavailableButton>
        <UnavailableButton className="btn icon" label="Play" reason={UNAVAILABLE.playback}>
          <Icon name="play" />
        </UnavailableButton>
        <UnavailableButton className="btn ghost icon" label="Next clip" reason={UNAVAILABLE.playback}>
          <Icon name="skipend" />
        </UnavailableButton>
        <span className="tc" style={{ padding: '0 8px', fontSize: 13 }}>
          — <span className="sub">/ {formatDuration(clip.durationSeconds)}</span>
        </span>
        <div className="grow" />
        <Icon name="volume" style={{ color: 'var(--fg2)' }} />
        <input style={{ width: 90 }} type="range" disabled aria-label="Volume" title={UNAVAILABLE.playback} />
        <UnavailableButton className="btn ghost icon" label="Full screen" reason={UNAVAILABLE.playback}>
          <Icon name="expand" />
        </UnavailableButton>
      </div>
    </div>
  );
}

function Watch({
  clip,
  app,
  update,
  playback,
  commands,
}: {
  clip: Clip;
  app: AppState;
  update: UpdateUi;
  playback: PlaybackBinding | null;
  commands?: Commands;
}) {
  return (
    <div className="pl-body">
      <div className="pl-main">
        <Viewer clip={clip} reason={UNAVAILABLE.playback} playback={playback} />
        <Transport clip={clip} playback={playback} />
      </div>
      <div className="side-r">
        <div className="panel-c" style={{ marginBottom: 10 }}>
          <div className="panel-h">Details</div>
          <dl className="dl">
            <dt>Game</dt>
            <dd>{clip.game}</dd>
            <dt>Captured</dt>
            <dd>{formatDateTime(clip.capturedAt)}</dd>
            <dt>Length</dt>
            <dd>{formatDuration(clip.durationSeconds)}</dd>
            <dt>Tags</dt>
            <dd>{clip.tags.length > 0 ? clip.tags.join(', ') : 'None'}</dd>
            <dt>File</dt>
            <dd>{formatSize(clip.sizeBytes)}</dd>
          </dl>
          {commands && app.capabilities.includes('library.annotation') && app.capabilities.includes('library.saveAnnotation') && <AnnotationPanel key={clip.id} clip={clip} commands={commands} position={playback?.view.media?.positionSeconds??null}/>}
        </div>
        <div className="panel-c" style={{ flex: 1 }}>
          <div className="panel-h">Up next</div>
          <div className="qlist">
            {app.page.items.map((item) => {
              const on = item.id === clip.id;
              return (
                <button
                  key={item.id}
                  type="button"
                  className={on ? 'qi on' : 'qi'}
                  onClick={() => update({ selectedClip: item })}
                  aria-current={on ? 'true' : undefined}
                >
                  <span className="scn" style={{ position: 'relative', background: 'var(--raised)' }}>
                    <Thumbnail url={item.thumbnailUrl} />
                    <span className="dur">{formatDuration(item.durationSeconds)}</span>
                  </span>
                  <span style={{ minWidth: 0 }}>
                    <span className="ct" style={{ display: 'block' }}>
                      {item.title}
                    </span>
                    <span className="sub">
                      {item.game} · {formatTime(item.capturedAt)}
                    </span>
                  </span>
                </button>
              );
            })}
          </div>
        </div>
      </div>
    </div>
  );
}

function QuickEdit({ clip, playback }: { clip: Clip; playback: PlaybackBinding | null }) {
  return (
    <>
      <Viewer clip={clip} reason={UNAVAILABLE.edit} playback={playback} />
      <div className="qe-bottom">
        <div className="trim" aria-label="Trim" aria-disabled="true" title={UNAVAILABLE.edit}>
          <div className="film" aria-hidden="true" />
        </div>
        {playback ? <span className="sub">{UNAVAILABLE.edit}</span> : null}
        <Transport clip={clip} playback={playback} />
      </div>
    </>
  );
}

function Advanced({ clip, playback }: { clip: Clip; playback: PlaybackBinding | null }) {
  return (
    <>
      <Viewer clip={clip} reason={UNAVAILABLE.edit} playback={playback} />
      <div className="qe-bottom">
        <div style={{ display: 'flex', gap: 6, alignItems: 'center' }}>
          <UnavailableButton className="btn ghost sm" label="Set start" reason={UNAVAILABLE.edit}>
            In<span className="kbd">I</span>
          </UnavailableButton>
          <UnavailableButton className="btn ghost sm" label="Set end" reason={UNAVAILABLE.edit}>
            Out<span className="kbd">O</span>
          </UnavailableButton>
          <UnavailableButton className="btn ghost sm" label="Snapping" reason={UNAVAILABLE.edit}>
            <Icon name="magnet" />
          </UnavailableButton>
          <span className="sub">The timeline and audio tracks are not available yet.</span>
        </div>
        <Transport clip={clip} playback={playback} />
      </div>
    </>
  );
}

export function ClipView({ app, ui, update, playback: controller, editor, commands, overlay = false }: ClipViewProps) {
  const { clip, listed } = resolveClip(app, ui);
  const editing = ui.screen === 'quick' || ui.screen === 'adv';
  const [editReady, setEditReady] = useState(false);
  const getView = controller?.getState ?? idleView;
  const view = useSyncExternalStore(controller?.subscribe ?? noSubscription, getView, getView);
  const sessionId =
    controller && clip && app.connection === 'ready' && playbackSupported(app.capabilities) ? clip.id : null;

  // The session follows the clip, not the workspace: switching tabs keeps the same player.
  useEffect(() => {
    if (!controller || sessionId === null) return undefined;
    controller.open(sessionId);
    return () => controller.close(sessionId);
  }, [controller, sessionId]);

  const editPreview=!!editor&&app.capabilities.includes('playback.edit')&&view.id===sessionId&&view.media?.status==='ready';
  useEffect(()=>{
    if(!editPreview||!editor||!clip||editing)return;
    void editor.preview(clip.id,null).catch(()=>undefined);
  },[editPreview,editor,clip?.id,editing]);
  useEffect(()=>{
    if(!editor||!clip||!app.capabilities.includes('playback.resetViewport'))return;
    const key=(event:KeyboardEvent)=>{
      if(event.ctrlKey&&event.key==='0'&&!event.defaultPrevented){
        event.preventDefault();
        void editor.resetViewport(clip.id).catch(()=>undefined);
      }
    };
    window.addEventListener('keydown',key);
    return()=>window.removeEventListener('keydown',key);
  },[editor,clip?.id,app.capabilities]);

  const navigationItems = app.page.status === 'ready' && !app.page.stale ? app.page.items : [];
  const previous = clip ? adjacentClip(navigationItems, clip.id, -1) : null;
  const next = clip ? adjacentClip(navigationItems, clip.id, 1) : null;
  const playback: PlaybackBinding | null =
    controller && sessionId !== null
      ? {
          controller,
          // Never show another clip's state while the new session is starting.
          view: view.id === sessionId ? view : IDLE_PLAYBACK,
          blocked: overlay,
          canCommand: app.capabilities.includes(PLAYBACK_COMMAND_CAPABILITY),
          previous: previous ? () => update({ selectedClip: previous }) : null,
          next: next ? () => update({ selectedClip: next }) : null,
          ...(app.capabilities.includes('window.fullscreen')?{fullscreen:ui.fullscreen,toggleFullscreen:()=>update({fullscreen:!ui.fullscreen})}:{}),
        }
      : null;

  return (
    <>
      <div className="cv-h">
        <button
          type="button"
          className="btn ghost"
          onClick={() => update({ screen: 'clips' })}
          title="Back to clips (Esc)"
        >
          <Icon name="back" />
          <span className="hide-900">Clips</span>
        </button>
        {clip ? (
          <UnavailableButton className="titlebtn" label={clip.title} reason={UNAVAILABLE.rename}>
            {clip.title}
            <Icon name="edit" className="ic-12" />
          </UnavailableButton>
        ) : (
          <span className="htitle">No clip selected</span>
        )}
        {clip ? <span className="hsub hide-1100 hide-900">{clip.game}</span> : null}
        <div className="seg ws" role="tablist" aria-label="Workspace">
          {WORKSPACES.map((workspace) => {
            const on = ui.screen === workspace.screen;
            return (
              <button
                key={workspace.screen}
                type="button"
                role="tab"
                className={on ? 'on' : ''}
                onClick={() => update({ screen: workspace.screen })}
                aria-selected={on}
              >
                <Icon name={workspace.icon} className="ic-14" />
                <span className="wl">{workspace.label}</span>
              </button>
            );
          })}
        </div>
        {clip && editing ? (
          <UnavailableButton className="btn ghost icon" label="Undo" reason={UNAVAILABLE.edit}>
            <Icon name="undo" />
          </UnavailableButton>
        ) : null}
        {clip && !editing ? (
          <>
            <UnavailableButton className="btn ghost icon" label="Favorite" reason={UNAVAILABLE.favorite} pressed={clip.favorite}>
              <Icon name={clip.favorite ? 'starf' : 'star'} />
            </UnavailableButton>
            <UnavailableButton className="btn ghost icon" label="More" reason={UNAVAILABLE.more}>
              <Icon name="more" />
            </UnavailableButton>
          </>
        ) : null}
        {clip ? <ClipActions replaceEnabled={app.capabilities.includes('editor.replace')} enabled={!!editor} editing={editing} ready={editReady && !overlay} openEditor={() => update({ screen: 'quick' })} /> : null}
      </div>
      {clip && !listed ? (
        <div className="callout info" role="status">
          <Icon name="info" />
          <span>This clip is not in the current library results. Its details may be out of date.</span>
        </div>
      ) : null}
      {!clip || app.connection !== 'ready' ? (
        <Estate
          icon="film"
          title={app.connection === 'ready' ? 'Choose a clip' : 'Not connected to Muninn'}
          actions={
            <button type="button" className="btn" onClick={() => update({ screen: 'clips' })}>
              Go to clips
            </button>
          }
        >
          {app.connection === 'ready' ? 'Open a clip from your library to see it here.' : app.error?.message}
        </Estate>
      ) : editing && editor ? (
        <>
          <Viewer clip={clip} reason={UNAVAILABLE.playback} playback={playback} />
          <Transport clip={clip} playback={playback} />
          <EditorPanel key={clip.id} clip={clip} api={editor} advanced={ui.screen === 'adv'} onReady={setEditReady} onReplaced={() => update({ screen: 'clips', selectedClip: null })}
            drafts={app.capabilities.includes('editor.readDraft') && app.capabilities.includes('editor.saveDraft')}
            filmstrip={app.capabilities.includes('media.filmstrip')} waveforms={app.capabilities.includes('editor.waveform')} preview={editPreview} blocked={overlay}
            position={playback?.view.media?.positionSeconds ?? null} seek={seconds => controller?.command(clip.id, 'seek', seconds)} />
        </>
      ) : ui.screen === 'quick' ? (
        <QuickEdit clip={clip} playback={playback} />
      ) : ui.screen === 'adv' ? (
        <Advanced clip={clip} playback={playback} />
      ) : (
        <Watch clip={clip} app={app} update={update} playback={playback} {...(commands?{commands}:{})} />
      )}
    </>
  );
}
