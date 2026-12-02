import { useState } from 'react';
import type { SettingChange } from '../bridge/types';
import { OVERLAP_LABELS } from '../lib/format';
import { toErrorInfo } from '../bridge/errors';
import type { SettingsState } from '../bridge/types';
import { captureStatus, themeName } from '../lib/presentation';
import type { ThemeName } from '../lib/presentation';
import { UNAVAILABLE } from '../lib/unavailable';
import type { AppState } from '../state/store';
import type { ThumbSize, UiState } from '../state/ui';
import { Estate, Icon, UnavailableButton } from './common';
import type { Commands, UpdateUi } from './common';
import { SETTINGS_SECTIONS, searchSettings } from './settingsCatalog';
import type { SettingsRow } from './settingsCatalog';

interface SettingsProps {
  app: AppState;
  ui: UiState;
  commands: Commands;
  update: UpdateUi;
}

const SIZE_LABELS: [ThumbSize, string][] = [
  ['s', 'Small'],
  ['m', 'Medium'],
  ['l', 'Large'],
];

function Segmented({
  label,
  options,
  selected,
  pick,
}: {
  label: string;
  options: string[];
  selected: string | null;
  /** Absent for read-only values. */
  pick?: (option: string) => void;
}) {
  return (
    <div className="seg" role="group" aria-label={label}>
      {options.map((option) => {
        const on = option === selected;
        return (
          <button
            key={option}
            type="button"
            className={on ? 'on' : ''}
            aria-pressed={on}
            disabled={!pick}
            title={pick ? undefined : UNAVAILABLE.settings}
            onClick={pick ? () => pick(option) : undefined}
          >
            {option}
          </button>
        );
      })}
    </div>
  );
}

function LocalControl({ row, ui, update }: { row: SettingsRow; ui: UiState; update: UpdateUi }) {
  if (row.local === 'density') {
    return (
      <Segmented
        label={row.label}
        options={['Default', 'Compact']}
        selected={ui.dense ? 'Compact' : 'Default'}
        pick={(option) => update({ dense: option === 'Compact' })}
      />
    );
  }
  if (row.local === 'size') {
    return (
      <Segmented
        label={row.label}
        options={SIZE_LABELS.map(([, label]) => label)}
        selected={SIZE_LABELS.find(([key]) => key === ui.size)?.[1] ?? null}
        pick={(option) => {
          const match = SIZE_LABELS.find(([, label]) => label === option);
          if (match) update({ size: match[0] });
        }}
      />
    );
  }
  return (
    <>
      <span className="swl">{ui.reduceMotion ? 'On' : 'Off'}</span>
      <button
        type="button"
        className={ui.reduceMotion ? 'sw on' : 'sw'}
        role="switch"
        aria-checked={ui.reduceMotion}
        aria-label={row.label}
        onClick={() => update({ reduceMotion: !ui.reduceMotion })}
      />
    </>
  );
}

function RowControl({
  row,
  settings,
  ui,
  update,
  change,
}: {
  row: SettingsRow;
  settings: SettingsState | null; change?: (change: SettingChange)=>void;
  ui: UiState;
  update: UpdateUi;
}) {
  if (row.local) return <LocalControl row={row} ui={ui} update={update} />;
  if (row.live) {
    if (!settings) return <span className="sub">Unknown</span>;
    const value = row.live(settings);
    if (value.kind === 'toggle') {
      return (
        <>
          <span className="swl">{value.on ? 'On' : 'Off'}</span>
          <button
            type="button"
            className={value.on ? 'sw on' : 'sw'}
            role="switch"
            aria-checked={value.on}
            aria-label={row.label}
            disabled={!change || row.label !== "Instant replay"}
            onClick={()=>change?.({name:"recordingEnabled",value:!value.on})}
            title={!change ? UNAVAILABLE.settings : undefined}
          />
        </>
      );
    }
    return <Segmented label={row.label} options={value.options} selected={value.selected} {...(change && (row.label === 'Frame rate' || row.label === 'Overlapping saves') ? {pick:(option:string)=>{
      if(row.label==='Frame rate')change({name:'recordFps',value:Number(option)});
      else {const entry=Object.entries(OVERLAP_LABELS).find(([,label])=>label===option);if(entry)change({name:'overlapMode',value:entry[0] as SettingsState['overlapMode']});}
    }}:{})} />;
  }
  // No value from the host: show the affordance without implying a current state.
  if (row.kind === 'seg' && row.options) {
    return (
      <>
        <span className="sub">Not reported</span>
        <Segmented label={row.label} options={row.options} selected={null} />
      </>
    );
  }
  if (row.kind === 'action') {
    return (
      <UnavailableButton className="btn sm" label={row.label} reason={UNAVAILABLE.settings}>
        Unavailable
      </UnavailableButton>
    );
  }
  return (
    <span className="pill mute" title={UNAVAILABLE.settings}>
      Not reported
    </span>
  );
}

function Rows({ rows, app, ui, update, change }: { rows: SettingsRow[];change?: (change:SettingChange)=>void } & Omit<SettingsProps, 'commands'>) {
  const settings = app.connection === 'ready' ? app.settings : null;
  return (
    <div className="cardset">
      {rows.map((row) => (
        <div key={row.label} className="srow">
          <div className="tx">
            <div className="lb">{row.label}</div>
            {row.desc ? <div className="ds">{row.desc}</div> : null}
          </div>
          <div className="ctl">
            <RowControl row={row} settings={settings} ui={ui} update={update} {...(change?{change}:{})} />
          </div>
        </div>
      ))}
    </div>
  );
}

const THEMES: { key: ThemeName; label: string; frame: string; side: string; panel: string }[] = [
  { key: 'light', label: 'Light', frame: '#e9e9ec', side: '#f2f2f4', panel: '#ffffff' },
  { key: 'dark', label: 'Dark', frame: '#0e0e10', side: '#131315', panel: '#19191c' },
  { key: 'onyx', label: 'Onyx', frame: '#000', side: '#08080a', panel: '#0f0f11' },
];

function ThemeBlock({ app, change }: { app: AppState;change?: (change:SettingChange)=>void }) {
  const current = app.connection === 'ready' && app.settings ? themeName(app.settings.theme) : null;
  return (
    <div className="cardset">
      <div className="cblock">
        <div className="thm">
          {THEMES.map((theme) => (
            <button type="button" disabled={!change} onClick={()=>change?.({name:"theme",value:theme.key==="onyx"?"Amoled":theme.key==="light"?"Light":"Dark"})}
              key={theme.key}
              className={current === theme.key ? 'thm-t on' : 'thm-t'}
              title={!change?UNAVAILABLE.settings:undefined}
              aria-pressed={current === theme.key}
            >
              <span className="pv" style={{ background: theme.frame }}>
                <i style={{ left: 8, top: 8, bottom: 8, width: 14, background: theme.frame }} />
                <i style={{ left: 26, top: 8, bottom: 8, width: 34, background: theme.side }} />
                <i style={{ left: 64, top: 8, right: 8, bottom: 8, background: theme.panel }} />
                <i style={{ left: 72, top: 16, width: 30, height: 8, background: '#7c3aed' }} />
              </span>
              {theme.label}
            </button>
          ))}
        </div>
      </div>
    </div>
  );
}

function DiagnosticsBlock({ app, commands }: { app: AppState; commands: Commands }) {
  const facts: [string, string][] = [
    ['Connection', app.connection],
    ['Capture', app.recording ? app.recording.summary : captureStatus(null).label],
    ['Capabilities', app.capabilities.length > 0 ? app.capabilities.join(', ') : 'None reported'],
    ['Last problem', app.error ? `${app.error.message} (${app.error.code})` : 'None'],
    ['Protocol', app.protocolIssue ?? 'No problems seen'],
  ];
  return (
    <div className="cardset">
      {facts.map(([label, value]) => (
        <div key={label} className="srow">
          <div className="tx">
            <div className="lb">{label}</div>
            <div className="ds">{value}</div>
          </div>
        </div>
      ))}
      <div className="srow">
        <div className="tx">
          <div className="lb">Refresh from Muninn</div>
        </div>
        <div className="ctl">
          <button type="button" className="btn sm" onClick={() => commands.refresh()} disabled={app.refreshing}>
            Refresh
          </button>
        </div>
      </div>
    </div>
  );
}

export function Settings({ app, ui, commands, update }: SettingsProps) {
  const [saving,setSaving]=useState(false);
  const [saveError,setSaveError]=useState<string|null>(null);
  const writable=app.connection==='ready'&&app.capabilities.includes('settings.update')&&!!commands.updateSetting;
  const change = writable&&!saving ? (request:SettingChange)=>{
    setSaving(true);setSaveError(null);
    void commands.updateSetting!(request).catch(e=>setSaveError(toErrorInfo(e).message)).finally(()=>setSaving(false));
  }:undefined;
  const query = ui.settingsQuery.trim();
  const section = SETTINGS_SECTIONS[ui.settingsSection];
  const matches = searchSettings(query);
  const found = matches.reduce((sum, match) => sum + match.rows.length, 0);
  return (
    <div className="set-scroll" key={ui.settingsSection}>
      <div className="set-inner">
        <button
          type="button"
          className="btn ghost sm drawer-btn"
          onClick={() => update({ drawer: true })}
          style={{ marginBottom: 8 }}
        >
          <Icon name="menu" />
          Categories
        </button>
        {query ? (
          <>
            <div className="crumbs">Search</div>
            <h1 className="ptitle disp">Results for “{query}”</h1>
            <p className="searchres">
              {found} {found === 1 ? 'setting' : 'settings'}
            </p>
          </>
        ) : (
          <>
            <div className="crumbs">
              Settings
              <Icon name="chevr" className="ic-12" />
            </div>
            <h1 className="ptitle disp">
              {section.title}
              {section.planned ? <span className="ann planned">Planned</span> : null}
            </h1>
            <p className="pdesc">{section.desc}</p>
          </>
        )}
        <div className="callout info" role="status">
          <Icon name="info" />
          <span>
            {app.connection === 'ready'
              ? (saving?'Saving setting...':writable?'Connected settings are editable. Other controls are not connected yet.':'Settings are read-only in this window. Use the Muninn app to change them.')
              : (app.error?.message ?? 'Loading settings…')}
          </span>
        </div>
        {saveError && <div role='alert'>{saveError}</div>}
        {app.connection === 'error' ? (
          <button type="button" className="btn sm pri" onClick={() => commands.refresh()}>
            Try again
          </button>
        ) : null}
        {query ? (
          matches.map((match) => (
            <div key={match.section.key}>
              <div className="glabel">{match.section.title}</div>
              <Rows rows={match.rows} app={app} ui={ui} update={update} {...(change?{change}:{})} />
            </div>
          ))
        ) : (
          section.groups.map((group) => (
            <div key={group.label}>
              <div className="glabel">{group.label}</div>
              {group.block === 'themes' ? <ThemeBlock app={app} {...(change?{change}:{})} /> : null}
              {group.block === 'diagnostics' ? <DiagnosticsBlock app={app} commands={commands} /> : null}
              {group.rows.length > 0 ? <Rows rows={group.rows} app={app} ui={ui} update={update} {...(change?{change}:{})} /> : null}
            </div>
          ))
        )}
        {query && found === 0 ? (
          <Estate title={`No settings match “${query}”`}>Try “frame”, “audio”, “display” or “storage”.</Estate>
        ) : null}
      </div>
    </div>
  );
}
