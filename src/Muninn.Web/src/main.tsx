import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './App';
import { createBridgeClient, hostPort } from './bridge/client';
import { createAppStore } from './state/store';
// Canonical design CSS first, then the desktop envelope that overrides only the stage.
import './muninn-v2.css';
import './desktop.css';

const container = document.getElementById('root');
if (!container) throw new Error('Missing #root element.');

// Without a host the store reports "unavailable"; there is no fixture or fallback data.
const client = createBridgeClient(hostPort());
const store = createAppStore(client);
let presented = false;
let frame = 0;
const unsubscribePresented = store.subscribe(() => {
  const state = store.getState();
  if (presented || state.connection !== 'ready' || !state.capabilities.includes('ui.presented')) return;
  presented = true;
  unsubscribePresented();
  frame = requestAnimationFrame(() => {
    frame = requestAnimationFrame(() => {
      frame = 0;
      void client.request('ui.presented', {}).catch(() => undefined);
    });
  });
});
const root = createRoot(container);

window.addEventListener(
  'pagehide',
  () => {
    unsubscribePresented();
    if (frame) cancelAnimationFrame(frame);
    store.dispose();
    root.unmount();
  },
  { once: true },
);

root.render(
  <StrictMode>
    <App store={store} />
  </StrictMode>,
);
