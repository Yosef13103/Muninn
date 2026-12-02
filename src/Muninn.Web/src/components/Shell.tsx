// Pure presentation of the whole window: all data and actions arrive through props.
import type { RefObject } from 'react';
import { appClass, widthClass } from '../lib/presentation';
import type { PlaybackController } from '../state/playback';
import type { AppState } from '../state/store';
import type { UiState } from '../state/ui';
import { CaptureMenu } from './CaptureMenu';
import { ClipView } from './ClipView';
import { EditorJobs } from './EditorPanel';
import type { EditorApi } from '../state/editor';
import { Icon } from './common';
import type { Commands, UpdateUi } from './common';
import { Gallery } from './Gallery';
import { Games } from './Games';
import { Rail } from './Rail';
import { Settings } from './Settings';
import { Sidebar } from './Sidebar';
import { TitleBar } from './TitleBar';

export interface ShellProps {
  app: AppState;
  ui: UiState;
  commands: Commands;
  update: UpdateUi;
  width: number;
  searchRef?: RefObject<HTMLInputElement>;
  playback?: PlaybackController;
  editor?: EditorApi;
  now?: Date;
}

function noticeMessage(app: AppState): string | null {
  return app.windowError
    ? `Window command failed: ${app.windowError.message}`
    : app.connection === 'ready' && app.error
      ? 'Couldn’t refresh. Showing the last information received.'
      : app.protocolIssue
        ? 'Muninn sent a message this window couldn’t read.'
        : null;
}

/** Problems that must stay visible while older data remains on screen. */
function Notice({ app, commands }: { app: AppState; commands: Commands }) {
  const message = noticeMessage(app);
  if (!message) return null;
  return (
    <div className="toast" role="status" aria-live="polite">
      <Icon name="alert" />
      <span>{message}{app.protocolIssue && <small className="protocol-detail">{app.protocolIssue}</small>}</span>
      <button type="button" className="btn sm" onClick={() => commands.refresh()}>
        Refresh
      </button>
      <button type="button" className="btn ghost sm icon" onClick={() => commands.dismissNotices()} aria-label="Dismiss">
        <Icon name="x" />
      </button>
    </div>
  );
}

export function Shell({ app, ui, commands, update, width, searchRef, playback, editor, now }: ShellProps) {
  const narrow = widthClass(width) === 'w-900';
  const hasSide = ui.screen === 'clips' || ui.screen === 'games' || ui.screen === 'settings';
  const sideShown = hasSide && (!narrow || ui.drawer);
  const theme = app.settings?.theme;

  return (
    <div className="stage">
      <div className={appClass(width, theme, ui)+(ui.fullscreen?' web-fullscreen':'')}>
        <TitleBar
          app={app}
          ui={ui}
          commands={commands}
          update={update}
          {...(searchRef ? { searchRef } : {})}
        />
        <div className="body">
          <Rail ui={ui} update={update} />
          {sideShown ? <Sidebar app={app} ui={ui} commands={commands} update={update} narrow={narrow} /> : null}
          {narrow && sideShown ? (
            <div className="catch" style={{ zIndex: 24 }} onClick={() => update({ drawer: false })} />
          ) : null}
          <main className={sideShown && !narrow ? 'content' : 'content round'}>
            {ui.screen === 'clips' ? (
              <Gallery
                app={app}
                ui={ui}
                commands={commands}
                update={update}
                width={width}
                sideShown={sideShown}
                {...(now ? { now } : {})}
              />
            ) : ui.screen === 'games' ? (
              <Games app={app} ui={ui} commands={commands} update={update} />
            ) : ui.screen === 'settings' ? (
              <Settings app={app} ui={ui} commands={commands} update={update} />
            ) : (
              <ClipView
                app={app}
                ui={ui}
                update={update}
                commands={commands} overlay={ui.captureMenu || ui.drawer || noticeMessage(app) !== null}
                {...(playback ? { playback } : {})}
                {...(editor && app.capabilities.includes('editor.inspect') && app.capabilities.includes('editor.export') ? { editor } : {})}
              />
            )}
            {editor && app.connection === 'ready' && app.capabilities.includes('editor.jobs') && app.capabilities.includes('editor.cancel') ? <EditorJobs api={editor} replacements={app.capabilities.includes('editor.replacements')} /> : null}
            <Notice app={app} commands={commands} />
          </main>
        </div>
        {ui.captureMenu ? <CaptureMenu app={app} commands={commands} update={update} /> : null}
      </div>
    </div>
  );
}
