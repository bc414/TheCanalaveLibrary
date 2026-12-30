// When an open page renews its session: only once somebody uses it, whatever its connection does by itself.
// LostChangesTests runs this file.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const script = readFileSync(new URL('../TheCanalaveLibrary.Server/Components/ReconnectModal.razor.js', import.meta.url), 'utf8');
const used = '/Account/SessionStamp?used';

/** A page that was opened, and then left for `minutes`. `did` has what it did that renews the session. */
function leftFor(minutes) {
  const page = { did: [], now: 0, up: true };
  const heard = {};
  let stateChanged;
  const document = {
    visibilityState: 'visible',
    addEventListener: () => {},
    getElementById: () => ({
      addEventListener: (type, listener) => type === 'components-reconnect-state-changed' && (stateChanged = listener),
      showModal: () => {},
      close: () => {},
    }),
  };
  runInNewContext(script, {
    document,
    window: { addEventListener: (type, listener) => (heard[type] = listener) },
    location: { reload: () => page.did.push('reload') },
    fetch: async (path) => {
      page.did.push(path);
      if (!page.up) throw new TypeError('Failed to fetch');
    },
    Date: { now: () => page.now },
  });
  page.passes = (more) => (page.now += more * 60_000);
  page.passes(minutes);
  page.settled = () => new Promise(setImmediate);
  page.connection = (state) => {
    stateChanged({ detail: { state } });
    return page.settled();
  };
  page.sign = (type, more = {}, visibility = 'visible') => {
    document.visibilityState = visibility;
    heard[type]({ type, ...more });
  };
  return page;
}

for (const [state, minutes, renewal] of [['hide', 31, used], ['rejected', 5, 'reload']]) {
  test(`${state}: a page that nobody uses waits for somebody, and then renews once`, async () => {
    const page = leftFor(minutes);
    await page.connection(state);
    page.sign('pointermove', { movementX: 0, movementY: 0 });
    page.sign('visibilitychange', {}, 'hidden');
    assert.deepEqual(page.did, []);

    page.sign('visibilitychange');
    page.sign('keydown');
    assert.deepEqual(page.did, [renewal]);
  });
}

test('a page in use is loaded anew at once', async () => {
  const page = leftFor(5);
  page.sign('pointermove', { movementX: 3, movementY: 0 });
  await page.connection('rejected');
  assert.deepEqual(page.did, ['reload']);
});

test('a page whose connection never drops renews every half hour that it is used', () => {
  const page = leftFor(29);
  page.sign('keydown');
  assert.deepEqual(page.did, []);
  page.passes(2);
  page.sign('keydown');
  page.passes(29);
  page.sign('keydown');
  assert.deepEqual(page.did, [used]);
  page.passes(2);
  page.sign('keydown');
  assert.deepEqual(page.did, [used, used]);
});

test('a renewal that the connection lost is asked for again soon, and not at every sign', async () => {
  const page = leftFor(31);
  page.up = false;
  page.sign('keydown');
  await page.settled();
  page.sign('keydown');
  assert.deepEqual(page.did, [used]);
  page.up = true;
  page.passes(1);
  page.sign('keydown');
  await page.settled();
  page.passes(1);
  page.sign('keydown');
  assert.deepEqual(page.did, [used, used]);
});
