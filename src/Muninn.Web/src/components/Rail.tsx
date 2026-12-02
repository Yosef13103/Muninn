import { UNAVAILABLE } from '../lib/unavailable';
import type { Screen, UiState } from '../state/ui';
import { Icon, UnavailableButton } from './common';
import type { UpdateUi } from './common';

export interface RailItem {
  screen: Screen;
  label: string;
  icon: string;
  key: string;
}

/** Order defines the Ctrl+1..5 shortcuts. The editor slot reopens the last workspace. */
export function railItems(lastEdit: UiState['lastEdit']): RailItem[] {
  return [
    { screen: 'clips', label: 'Clips', icon: 'grid', key: '1' },
    { screen: 'player', label: 'Player', icon: 'play', key: '2' },
    { screen: lastEdit, label: 'Editor', icon: 'scissors', key: '3' },
    { screen: 'games', label: 'Games', icon: 'pad', key: '4' },
    { screen: 'settings', label: 'Settings', icon: 'gear', key: '5' },
  ];
}

export function Rail({ ui, update }: { ui: UiState; update: UpdateUi }) {
  return (
    <nav className="rail" aria-label="Main">
      {railItems(ui.lastEdit).map((item) => {
        const on =
          item.label === 'Editor' ? ui.screen === 'quick' || ui.screen === 'adv' : ui.screen === item.screen;
        return (
          <button
            key={item.label}
            type="button"
            className={on ? 'rail-i on' : 'rail-i'}
            onClick={() => update({ screen: item.screen })}
            aria-current={on ? 'page' : undefined}
            title={`${item.label} (Ctrl+${item.key})`}
          >
            <Icon name={item.icon} />
            <span className="lab">{item.label}</span>
          </button>
        );
      })}
      <div className="rail-sp" />
      <UnavailableButton className="rail-i" reason={UNAVAILABLE.jobs}>
        <Icon name="export" />
        <span className="lab">Jobs</span>
      </UnavailableButton>
      <UnavailableButton className="rail-i" reason={UNAVAILABLE.keys}>
        <Icon name="kbd" />
        <span className="lab">Keys</span>
      </UnavailableButton>
    </nav>
  );
}
