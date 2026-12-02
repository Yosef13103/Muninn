import { useCallback, useEffect, useReducer, useRef, useState, useSyncExternalStore } from 'react';
import { Shell } from './components/Shell';
import { resolveShortcut, resolveTransportShortcut } from './lib/shortcuts';
import { PLAYBACK_COMMAND_CAPABILITY } from './bridge/types';
import type { AppStore } from './state/store';
import { initialUi, uiReducer } from './state/ui';
import type { UiPatch } from './state/ui';

function useViewportWidth(): number {
  const [width, setWidth] = useState(() => window.innerWidth);
  useEffect(() => {
    const onResize = () => setWidth(window.innerWidth);
    window.addEventListener('resize', onResize);
    onResize();
    return () => window.removeEventListener('resize', onResize);
  }, []);
  return width;
}

export function App({ store }: { store: AppStore }) {
  const app = useSyncExternalStore(store.subscribe, store.getState, store.getState);
  const [ui, dispatch] = useReducer(uiReducer, initialUi);
  const uiRef=useRef(ui);uiRef.current=ui;
  const navigating=useRef(false);
  const update=useCallback((patch:UiPatch)=>{
    const current=uiRef.current;
    const editing=current.screen==='quick'||current.screen==='adv';
    const next=uiReducer(current,patch);
    const leaves=editing&&((next.screen!=='quick'&&next.screen!=='adv')||next.selectedClip?.id!==current.selectedClip?.id);
    if(!leaves||!store.editor){dispatch(patch);return;}
    if(navigating.current)return;
    navigating.current=true;
    void store.editor.prepareLeave().then(ok=>{if(ok)dispatch(patch);}).finally(()=>{navigating.current=false;});
  },[store]);
  const width = useViewportWidth();
  const searchRef = useRef<HTMLInputElement>(null);

  useEffect(()=>{
    if(!app.capabilities.includes('window.fullscreen')||!store.editor)return;
    let current=true;
    void store.editor.fullscreen(ui.fullscreen).then(enabled=>{if(current&&enabled!==ui.fullscreen)update({fullscreen:enabled})},()=>{if(current&&ui.fullscreen)update({fullscreen:false})});
    return()=>{current=false};
  },[store,ui.fullscreen,app.capabilities]);

  useEffect(() => {
    store.start();
  }, [store]);

  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.defaultPrevented || event.isComposing) return;
      const action = resolveShortcut(event, ui);
      if (!action) {
        // Let focused inputs, buttons, sliders, and other interactive controls own their keys.
        if (event.target instanceof Element && event.target.closest('input, textarea, select, button, a, [contenteditable], [role="slider"], [role="textbox"]')) return;
        const player = store.playback;
        const state = store.getState();
        const view = player?.getState();
        if (!player || state.connection !== 'ready' || state.windowError || state.error || state.protocolIssue || !state.capabilities.includes(PLAYBACK_COMMAND_CAPABILITY) || !view?.media || view.phase !== 'active' || view.id !== ui.selectedClip?.id || !view.id) return;
        const commands = resolveTransportShortcut(event, ui, view.media, event.repeat);
        if (!commands) return;
        event.preventDefault();
        for (const command of commands) player.command(view.id, command.action, command.value);
        return;
      }
      event.preventDefault();
      if (action.type === 'focusSearch') {
        searchRef.current?.focus();
        searchRef.current?.select();
      } else {
        update(action.patch);
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [ui, store]);

  return (
    <Shell
      app={app}
      ui={ui}
      commands={store}
      update={update}
      width={width}
      searchRef={searchRef}
      {...(store.playback ? { playback: store.playback } : {})}
      {...(store.editor ? { editor: store.editor } : {})}
    />
  );
}
