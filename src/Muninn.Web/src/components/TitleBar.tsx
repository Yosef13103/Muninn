import type { RefObject } from 'react';
import { MAX_QUERY_LENGTH } from '../bridge/types';
import type { WindowMethod } from '../bridge/types';
import { captureStatus } from '../lib/presentation';
import { UNAVAILABLE } from '../lib/unavailable';
import type { AppState } from '../state/store';
import type { UiState } from '../state/ui';
import { Icon, UnavailableButton } from './common';
import type { Commands, UpdateUi } from './common';

interface TitleBarProps {
  app: AppState;
  ui: UiState;
  commands: Commands;
  update: UpdateUi;
  searchRef?: RefObject<HTMLInputElement>;
}

const WINDOW_BUTTONS: { method: WindowMethod; label: string; icon: string; className: string }[] = [
  { method: 'window.minimize', label: 'Minimize', icon: 'min', className: 'cap' },
  { method: 'window.toggleMaximize', label: 'Maximize', icon: 'max', className: 'cap' },
  { method: 'window.close', label: 'Close', icon: 'close', className: 'cap x' },
];

/** One search box whose meaning follows the current screen. */
function searchContext({ app, ui, commands, update }: TitleBarProps) {
  switch (ui.screen) {
    case 'games':
      return {
        placeholder: 'Search games',
        value: ui.gameQuery,
        change: (value: string) => update({ gameQuery: value }),
      };
    case 'settings':
      return {
        placeholder: 'Search settings',
        value: ui.settingsQuery,
        change: (value: string) => update({ settingsQuery: value }),
      };
    default:
      return {
        placeholder: 'Search clips',
        value: app.view.query,
        change: (value: string) => {
          if (ui.screen !== 'clips') update({ screen: 'clips' });
          commands.setQuery(value);
        },
      };
  }
}

export function TitleBar(props: TitleBarProps) {
  const { app, ui, commands, update, searchRef } = props;
  const search = searchContext(props);
  const capture = captureStatus(app.connection === 'ready' ? app.recording : null);
  const off = app.recording?.mode === 'off';

  return (
    <header className="tb">
      <div className="brand">
        <span className="logo">
          <Icon name="raven" className="ic-14" />
        </span>
        <span className="name">Muninn</span>
      </div>
      <label className="tsearch">
        <Icon name="search" className="ic-14" />
        <input
          type="text"
          placeholder={search.placeholder}
          value={search.value}
          maxLength={MAX_QUERY_LENGTH}
          onChange={(event) => search.change(event.target.value)}
          ref={searchRef}
          aria-label={search.placeholder}
        />
        <span className="kbd">Ctrl+K</span>
      </label>
      <div className="tb-r">
        <button
          type="button"
          className={capture.chip}
          onClick={() => update({ captureMenu: !ui.captureMenu })}
          aria-haspopup="dialog"
          aria-expanded={ui.captureMenu}
          aria-label={`Capture status: ${capture.label}`}
        >
          <span className={capture.dot} aria-hidden="true" />
          <span className="lab">{capture.label}</span>
        </button>
        <UnavailableButton className="btn pri" reason={off ? UNAVAILABLE.startReplay : UNAVAILABLE.save}>
          <Icon name={off ? 'bolt' : 'save'} />
          <span className="hide-900">{off ? 'Turn on replay' : 'Save clip'}</span>
        </UnavailableButton>
        <div className="caps">
          {WINDOW_BUTTONS.map((button) => {
            const supported = app.capabilities.includes(button.method);
            return (
              <button
                key={button.method}
                type="button"
                className={button.className}
                aria-label={button.label}
                title={supported ? button.label : `${button.label} is not available from this window.`}
                disabled={!supported}
                onClick={() => commands.windowCommand(button.method)}
              >
                <Icon name={button.icon} />
              </button>
            );
          })}
        </div>
      </div>
    </header>
  );
}
