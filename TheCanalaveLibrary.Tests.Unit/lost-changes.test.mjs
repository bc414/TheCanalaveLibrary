// What lost-changes.js sends again or puts back once a dropped connection is back, what it gives back of a page whose circuit
// was gone by then or that the browser threw out while it was hidden, and when ReconnectModal lets go of the page.
// LostChangesTests runs this file.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const read = (path) => readFileSync(new URL(`../${path}`, import.meta.url), 'utf8');
const script = read('TheCanalaveLibrary.SharedUI/wwwroot/js/lost-changes.js');
const dialog = read('TheCanalaveLibrary.Server/Components/ReconnectModal.razor.js');

/** A page on a circuit, whose browser hands it the changes and the questions in `page.sent` while `page.up`. `tab` is what the
 * browser tab has kept of the pages before it. */
function open(onCircuit = true, tab = new Map()) {
  const page = { sent: [], said: [], given: [], up: true, answering: true, waiting: [], modalOpen: false, fields: [], editors: [], notices: [], timers: [], tab };
  let stateChanged;
  const heard = {}, heardOfTab = {};
  const window = { addEventListener: (type, listener) => (heard[type] = listener) };
  const document = {
    getElementById: () => ({
      addEventListener: (type, listener) => type === 'components-reconnect-state-changed' && (stateChanged = listener),
      showModal: () => (page.modalOpen = true),
      close: () => (page.modalOpen = false),
      get open() { return page.modalOpen; },
    }),
    querySelectorAll: (selector) =>
      selector === '.ql-container' ? page.editors : selector === '[data-only-here]' ? page.notices : page.fields.filter((field) => field.isConnected),
    hidden: false,
    addEventListener: (type, listener) => (heardOfTab[type] = listener),
  };
  const context = {
    window,
    document,
    Event: class { constructor(type) { this.type = type; } },
    canalaveDraftAutosave: { holds: (box) => !!box.inDraft },
    canalaveEditor: {
      htmlOf: (quill) => quill.html,
      kept: (name) => tab.get(name) ?? null,
      store: (name, text) => (text ? tab.set(name, text) : tab.delete(name)),
      read: (name) => JSON.parse(tab.get(name) ?? null),
      write: (name, text) => (text ? tab.set(name, JSON.stringify(text)) : tab.delete(name)),
    },
    setTimeout: (work) => page.timers.push(work),
    Blob: class { constructor(parts) { this.text = parts.join(''); } },
    DotNet: { createJSStreamReference: (blob) => ({ stream: blob.text }) },
  };
  runInNewContext(script, context);
  runInNewContext(dialog, context);

  page.circuit = {
    invokeMethodAsync: (method, lost) => {
      if (!page.up) return new Promise(() => {}); // lost, and so never answered
      if (page.gone) return Promise.reject(new Error('gone'));
      if (method === 'GiveBack') page.given.push(JSON.parse(lost.stream));
      else if (method !== 'Answer') page.said.push(method);
      return page.answering ? Promise.resolve() : new Promise((answer) => page.waiting.push(answer));
    },
  };
  /** The page is drawn on a circuit or in WebAssembly, for the first time or anew. */
  page.start = (member = 'lost:1', circuit = onCircuit) => {
    page.gone = false;
    window.canalaveLostChanges.start(page.circuit, member, circuit);
    return page.settled();
  };
  const turn = (hidden) => {
    document.hidden = hidden;
    heardOfTab.visibilitychange();
  };
  /** The page goes for another in its tab. The browser calls it hidden only after it has said that. */
  page.leaves = () => {
    heard.pagehide();
    turn(true);
    page.waits();
  };
  page.isPutAway = () => turn(true);
  page.isShown = () => turn(false);
  page.stepsBack = () => {
    turn(false);
    heard.pageshow();
  };
  page.waits = () => page.timers.splice(0).forEach((work) => work());
  page.closes = window.canalaveLostChanges.closed;
  /** `is` may have `mark`, the field's data-stores-at-once, and `inDraft`. */
  page.field = (name, is = {}) => {
    const field = { name, value: '', isConnected: true, ...is };
    page.fields.push(field);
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
  /** An editor that opened with `loaded`. */
  page.editor = (loaded, html, is = {}) => page.editors.push({ loadedHtml: loaded, ...is, __quill: { html } });
  if (onCircuit !== null) page.start(); // else nothing on it is interactive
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

test('a page in WebAssembly, where no change is lost, is left alone', async () => {
  const page = open(false);
  page.field('title').fill('Heard');
  page.comesBack();
  await page.settled();
  assert.deepEqual(page.sent, ['title input: Heard', 'title change: Heard']);
});

/** The connection comes back once the circuit has gone, and the page is drawn anew without what was on it. */
async function outlives(page) {
  page.drops();
  page.gone = true;
  page.comesBack();
  await page.settled();
  assert.ok(!page.modalOpen);
  page.fields.length = page.editors.length = page.notices.length = 0;
}

test('a page whose circuit has gone gives back the texts that nothing else keeps, and to its member alone', async () => {
  const page = open();
  page.field('title').fill('Mine');
  page.field('description', { localName: 'textarea' }).fill('Two\nlines');
  page.field('note', { localName: 'textarea', inDraft: true }).fill('In the draft');
  page.field('reason', { localName: 'textarea', keptAs: 'box:1:report:Story:7' }).fill('In the tab');
  page.field('notes', { localName: 'textarea', keptAs: 'box:1:report:Story:8' }).fill('Refused by the tab');
  page.tab.set('box:1:report:Story:7', 'kept');
  page.editor('<p>Stored</p>', '<p>Stored, and more</p>');
  page.editor('<p>Stored</p>', '<p>Stored</p>');
  page.editor('', '<p>In the draft</p>', { inDraft: true });
  page.editor('', '<p>A reply</p>', { keptAs: 'reply:1:7' });
  page.editor('', '<p>A reply the tab refused to keep</p>', { keptAs: 'reply:1:8' });
  page.tab.set('reply:1:7', '<p>A reply</p>');
  await page.settled();

  await outlives(page);
  await page.start('lost:2');
  assert.deepEqual(page.given, [], 'somebody else has signed in');
  page.up = false;
  await page.start();
  page.up = true;
  await page.start('lost:1', false); // loaded anew, in WebAssembly

  assert.deepEqual(page.given, [{ html: ['<p>Stored, and more</p>', '<p>A reply the tab refused to keep</p>'], text: ['Two\nlines', 'Refused by the tab'] }]);
});

test('what was given back is given back again on the next page, with what was lost since, until its member has closed it', async () => {
  const page = open();
  page.field('note', { localName: 'textarea' }).fill('First');
  await outlives(page);
  await page.start();
  await outlives(page); // with nobody there, so nothing more was typed
  await page.start();
  page.editor('', '<p>Second</p>');
  await outlives(page);
  await page.start();
  assert.deepEqual(page.given, [{ html: [], text: ['First'] }, { html: [], text: ['First'] }, { html: ['<p>Second</p>'], text: ['First'] }]);

  page.closes();
  await page.start();
  assert.equal(page.given.length, 3);
});

test('a text that a refused save had given back, and that is nowhere else, is given back again', async () => {
  const page = open();
  page.notices.push({ localName: 'div', firstElementChild: { innerHTML: '<p>A comment</p>' } }, { localName: 'p', textContent: 'A reason\nof two lines' });
  await outlives(page);
  await page.start();
  assert.deepEqual(page.given, [{ html: ['<p>A comment</p>'], text: ['A reason\nof two lines'] }]);
});

test('a page loaded anew while its connection is down gives them back, and one that is left with its connection does not', async () => {
  const page = open();
  page.field('description', { localName: 'textarea' }).fill('Typed');
  await page.settled();
  page.leaves();
  assert.equal(page.tab.size, 0);

  page.drops();
  page.leaves();
  page.leaves(); // the browser had kept it for a step back
  page.up = true;
  await page.start('lost:1', false);
  assert.deepEqual(page.given, [{ html: [], text: ['Typed'] }]);

  page.closes();
  page.leaves();
  assert.equal(page.tab.size, 0, 'in WebAssembly there is no connection to lose');
});

test('a page thrown out while it was hidden gives back what neither its draft nor its tab keeps, on a circuit and in WebAssembly', async () => {
  for (const onCircuit of [true, false]) {
    const page = open(onCircuit);
    page.field('description', { localName: 'textarea' }).fill('Two\nlines');
    page.field('reason', { localName: 'textarea', keptAs: 'box:1:report:Story:7' }).fill('In the tab');
    page.tab.set('box:1:report:Story:7', 'kept');
    page.editor('', '<p>A chapter</p>');
    await page.settled();

    page.isPutAway();
    assert.deepEqual(open(onCircuit, new Map(page.tab)).given, [{ html: ['<p>A chapter</p>'], text: ['Two\nlines'] }], 'thrown out at once');

    page.editors[0].inDraft = true; // its backup has been answered
    page.waits();
    const next = open(false, page.tab);
    assert.deepEqual(next.given, [{ html: [], text: ['Two\nlines'] }]);
    assert.deepEqual(open(true, page.tab).given, next.given, 'nobody has closed it yet');
    next.closes();
    assert.deepEqual(open(true, page.tab).given, []);
  }
});

test('a hidden page has lost nothing where nothing was typed, or a save that was on its way has emptied the box since', () => {
  const page = open(false);
  page.field('untouched', { value: 'Stored' });
  page.isPutAway();
  assert.equal(page.tab.size, 0);

  const box = page.field('box');
  box.fill('Sent');
  page.isPutAway();
  box.value = '';
  page.waits();
  assert.equal(page.tab.size, 0);
});

test('a page that is shown again, or left, has not been thrown out', () => {
  const page = open(false);
  page.field('description', { localName: 'textarea' }).fill('Typed');
  for (const goes of [page.isShown, page.leaves]) {
    page.isPutAway();
    assert.equal(page.tab.size, 1);
    goes();
    page.waits();
    assert.equal(page.tab.size, 0);
  }

  page.stepsBack();
  page.isPutAway();
  assert.equal(page.tab.size, 1, 'the browser had kept it for a step back');
});

test('what a page thrown out has lost waits for its member, where the next one has them sign in first', () => {
  const page = open(false);
  page.field('description', { localName: 'textarea' }).fill('Typed');
  page.isPutAway();

  const signIn = open(null, page.tab);
  signIn.field('email').fill('me@example.com');
  signIn.isPutAway();
  assert.equal(page.tab.size, 1, 'an account page puts nothing by');
  signIn.isShown();
  signIn.leaves();
  const other = open(null, page.tab);
  other.start('lost:2');
  assert.deepEqual(other.given, []);

  assert.deepEqual(open(true, page.tab).given, [{ html: [], text: ['Typed'] }]);
});

test('a hidden page does not take what it put by itself for lost, where its circuit makes the start again', async () => {
  const page = open();
  page.field('description', { localName: 'textarea' }).fill('Typed');
  page.isPutAway();
  await page.start();
  assert.deepEqual(page.given, []);
});

test('the user is told of what was only a line, a pick or kept in a draft or the tab, and not of what the page has let go of or stored', async () => {
  const told = async (work) => {
    const page = open();
    work(page);
    await outlives(page);
    await page.start();
    return page.given;
  };

  for (const work of [
    (page) => page.field('title').fill('Mine'),
    (page) => tick(page.field('box', { type: 'checkbox', checked: true })),
    (page) => page.editor('', '<p>In the draft</p>', { inDraft: true }),
    (page) => {
      page.editor('', '<p>In the tab, for a box that is closed on the next page</p>', { keptAs: 'comment-reply:1:7' });
      page.tab.set('comment-reply:1:7', 'kept');
    },
    (page) => {
      page.up = false; // not stored
      tick(page.field('box', { type: 'checkbox', checked: false, mark: 'False' }));
    },
  ]) assert.deepEqual(await told(work), [{ html: [], text: [] }]);

  for (const work of [
    () => {},
    (page) => {
      page.editor('', '<p>In the tab since an earlier page, and in its box here</p>',
        { keptAs: 'comment:1:Group:7', openedHtml: '<p>In the tab since an earlier page, and in its box here</p>' });
      page.tab.set('comment:1:Group:7', 'kept');
    },
    (page) => page.field('untouched', { value: 'Stored' }),
    (page) => page.field('in the tab since an earlier page', { keptAs: 'box:1:group:', loadedHtml: '', openedHtml: 'Kept' }).fill('Kept'),
    (page) => page.field('taken back', { keptAs: 'box:1:series:5', loadedHtml: 'Stored' }).fill('Stored'),
    (page) => {
      const box = page.field('box');
      box.fill('Sent');
      box.value = '';
    },
    (page) => (page.field('left').fill('Typed on the page before'), (page.fields[0].isConnected = false)),
  ]) assert.deepEqual(await told(work), []);

  const page = open();
  tick(page.field('box', { type: 'checkbox', checked: false, mark: 'False' }));
  await page.settled();
  await outlives(page);
  await page.start();
  assert.deepEqual(page.given, [], 'its change was itself the save, and has arrived');
});
