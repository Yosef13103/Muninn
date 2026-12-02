import { OVERLAP_LABELS } from '../lib/format';
import { captureStatus } from '../lib/presentation';
import { UNAVAILABLE } from '../lib/unavailable';
import type { AppState } from '../state/store';
import { UnavailableButton } from './common';
import type { Commands, UpdateUi } from './common';

export function CaptureMenu({ app, commands, update }: { app: AppState; commands: Commands; update: UpdateUi }) {
  const recording = app.connection === 'ready' ? app.recording : null;
  const settings = app.connection === 'ready' ? app.settings : null;
  const capture = captureStatus(recording);
  return (
    <>
      <div className="catch" onClick={() => update({ captureMenu: false })} />
      <div className="pop cap-pop" role="dialog" aria-label="Capture status">
        <div className="pop-h">
          <span className={capture.dot} aria-hidden="true" />
          {capture.title}
        </div>
        <p className="pop-d">
          {recording ? recording.summary : (app.error?.message ?? 'Waiting for the Muninn host.')}
          {recording?.error ? (
            <>
              <br />
              <span role="alert">{recording.error}</span>
            </>
          ) : null}
          {app.error && recording ? (
            <>
              <br />
              The last refresh failed, so this status may be out of date.
            </>
          ) : null}
        </p>
        <div className="pop-a">
          <UnavailableButton className="btn pri" reason={UNAVAILABLE.startReplay}>
            {recording?.mode === 'off' ? 'Turn on instant replay' : 'Turn off'}
          </UnavailableButton>
          <button
            type="button"
            className="btn ghost"
            onClick={() => update({ screen: 'settings', settingsSection: 'recording', settingsQuery: '', captureMenu: false })}
          >
            Recording settings
          </button>
          <button type="button" className="btn ghost" onClick={() => commands.refresh()} disabled={app.refreshing}>
            Refresh
          </button>
        </div>
        <dl className="kvs">
          <dt>Replay</dt>
          <dd>{settings ? (settings.recordingEnabled ? 'Enabled' : 'Disabled') : 'Unknown'}</dd>
          <dt>Frame rate</dt>
          <dd>{settings ? `${settings.recordFps} fps` : 'Unknown'}</dd>
          <dt>Overlaps</dt>
          <dd>{settings ? OVERLAP_LABELS[settings.overlapMode] : 'Unknown'}</dd>
          <dt>Source</dt>
          <dd>Not reported</dd>
          <dt>Display</dt>
          <dd>Not reported</dd>
        </dl>
      </div>
    </>
  );
}
