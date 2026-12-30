// What lost-changes.js sends again or puts back once a dropped connection is back, and when ReconnectModal lets go of the page.
// LostChangesTests runs this file.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const read = (path) => readFileSync(new URL(`../${path}`, import.meta.url), 'utf8');
const script = read('TheCanalaveLibrary.SharedUI/wwwroot/js/lost-changes.js');
const dialog = read('TheCanalaveLibrary.Server/Components/ReconnectModal.razor.js');

/** A page on a circuit, whose browser hands it the changes and the questions in `page.sent` while `page.up`. */
function open(onCircuit = true) {
  const page = { sent: [], said: [], up: true, answering: true, waiting: [], modalOpen: false };
  let stateChanged;
  const heard = {};
  const window = { addEventListener: (type, listener) => (heard[type] = listener) };
  const document = {
    getElementById: () => ({
      addEventListener: (type, listener) => type === 'components-reconnect-state-changed' && (stateChanged = listener),
      showModal: () => (page.modalOpen = true),
      close: () => (page.modalOpen = false),
    }),
    addEventListener: () => {},
  };
  const context = { window, document, Event: class { constructor(type) { this.type = type; } } };
  runInNewContext(script, context);
  runInNewContext(dialog, context);

  page.circuit = {
    invokeMethodAsync: (method) => {
      if (!page.up) return new Promise(() => {}); // lost, and so never answered
      if (page.gone) return Promise.reject(new Error('gone'));
      if (method !== 'Answer') page.said.push(method);
      return page.answering ? Promise.resolve() : new Promise((answer) => page.waiting.push(answer));
    },
  };
  if (onCircuit) window.canalaveLostChanges.start(page.circuit);
  /** `is` may have `mark`, the field's data-stores-at-once. */
  page.field = (name, is = {}) => {
    const field = { name, value: '', isConnected: true, ...is };
    field.getAttribute = () => field.mark;
    field.hasAttribute = () => field.mark !== undefined;
    field.dispatchEvent = (event) => {
      if (page.up) page.sent.push(`${name} ${event.type}: ${field.value}`); // as Blazor's own listener does, ahead of the script's
      heard[event.type]({ target: field });
    };
    field.write = (value) => {
      field.value = value;
      field.dispatchEvent({ type: 'input' });
    };
    /** What a user does: types, and leaves the field. */
    field.fill = (value) => {
      field.write(value);
      field.dispatchEvent({ type: 'change' });
    };
    return field;
  };
  page.drops = () => {
    page.up = false;
    stateChanged({ detail: { state: 'show' } });
  };
  page.comesBack = () => {
    page.up = true;
    stateChanged({ detail: { state: 'hide' } });
  };
  page.settled = () => new Promise(setImmediate);
  return page;
}

test('a change that arrived is not sent again', async () => {
  const page = open();
  page.field('title').fill('Heard');
  await page.settled();
  page.drops();
  page.comesBack();
  await page.settled();
  assert.deepEqual(page.sent, ['title input: Heard', 'title change: Heard']);
  assert.ok(!page.modalOpen);
});

test('a text typed back to what it was, which ends in no change, is sent again too', async () => {
  const page = open();
  const name = page.field('name');
  name.write('Abcdx');
  await page.settled();
  page.up = false;
  name.write('Abcd');
  page.drops();
  page.comesBack();
  await page.settled();
  assert.deepEqual(page.sent, ['name input: Abcdx', 'name input: Abcd', 'name change: Abcd']);
});

test('an editor, which has no value, is left alone', async () => {
  const page = open();
  const editor = page.field('editor');
  delete editor.value;
  page.up = false;
  for (const type of ['input', 'change']) editor.dispatchEvent({ type });
  page.drops();
  page.comesBack();
  await page.settled();
  assert.deepEqual(page.sent, []);
  assert.ok(!page.modalOpen);
});

const tick = (box) => {
  box.checked = !box.checked;
  box.dispatchEvent({ type: 'change' });
};

test('a control whose change is itself the save is not pressed again: it shows what is stored, and the user is told once', async () => {
  const page = open();
  const on = page.field('on', { type: 'checkbox', checked: true, mark: 'True' });
  const off = page.field('off', { type: 'checkbox', checked: false, mark: 'False' });
  const folder = page.field('folder', { type: 'select-one', value: '7', mark: '7' });
  const picture = page.field('picture', { type: 'file', mark: '' });
  page.up = false;
  tick(on);
  tick(off);
  folder.fill('');
  picture.fill('cat.png');
  page.drops();
  page.comesBack();
  await page.settled();
  assert.deepEqual([on.checked, off.checked, folder.value, picture.value], [true, false, '7', '']);
  assert.deepEqual(page.sent, []);
  assert.deepEqual(page.said, ['SayNotSaved']);
  assert.ok(!page.modalOpen);
});

test('a control whose change arrived, though the answer did not, goes on showing it, and nobody is told that it was lost', async () => {
  const page = open();
  const box = page.field('box', { type: 'checkbox', checked: false, mark: 'False' });
  const picture = page.field('picture', { type: 'file', mark: '' });
  page.up = false;
  tick(box);
  picture.fill('cat.png');
  page.drops();
  box.mark = 'True'; // what the circuit had still to show
  picture.disabled = true;
  page.comesBack();
  await page.settled();
  assert.deepEqual([box.checked, picture.value], [true, 'cat.png']);
  assert.deepEqual(page.said, []);
});

test('what was typed as the connection dropped is sent again as it stands, before the page can be used', async () => {
  const page = open();
  const title = page.field('title'), hook = page.field('hook');
  page.up = false; // and nobody knows yet
  title.fill('Lost');
  hook.fill('Lost too');
  title.fill('Lost, and typed on');
  page.drops();

  page.answering = false;
  page.comesBack();
  await page.settled();
  assert.deepEqual(page.sent, [], 'the circuit may have more to show first, such as an emptied box');
  assert.ok(page.modalOpen, 'a save pressed now would go out ahead of what was typed');

  page.answering = true;
  page.waiting.shift()();
  await page.settled();
  assert.deepEqual(page.sent, [
    'hook input: Lost too', 'hook change: Lost too',
    'title input: Lost, and typed on', 'title change: Lost, and typed on',
  ]);
  assert.ok(!page.modalOpen);

  page.drops();
  page.comesBack();
  await page.settled();
  assert.equal(page.sent.length, 4, 'it has arrived now');
});

test('a connection that drops again before the change was sent sends it the next time', async () => {
  const page = open();
  page.up = false;
  page.field('title').fill('Lost');
  page.drops();
  page.answering = false;
  page.comesBack();
  page.drops();
  page.answering = true;
  page.comesBack();
  await page.settled();
  assert.deepEqual(page.sent, ['title input: Lost', 'title change: Lost']);
  assert.ok(!page.modalOpen);
});

test('nothing is sent for a field that has left the page, or to another circuit than the one that drew it', async () => {
  for (const change of [(page, field) => (field.isConnected = false), (page) => (page.gone = true)]) {
    const page = open();
    const title = page.field('title');
    page.up = false;
    title.fill('Lost');
    page.drops();
    change(page, title);
    page.comesBack();
    await page.settled();
    assert.deepEqual(page.sent, []);
    assert.ok(!page.modalOpen);
  }
});

test('a page in WebAssembly, where nothing is lost, is left alone', async () => {
  const page = open(false);
  page.field('title').fill('Heard');
  page.comesBack();
  await page.settled();
  assert.deepEqual(page.sent, ['title input: Heard', 'title change: Heard']);
});
