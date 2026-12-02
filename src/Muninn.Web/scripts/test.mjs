// Runs the focused frontend tests with Node's built-in runner: `node scripts/test.mjs`.
import './tests/bridge.test.mjs';
import './tests/store.test.mjs';
import './tests/ui.test.mjs';
import '../tests/playback.check.mjs';
import './tests/editor.test.mjs';
