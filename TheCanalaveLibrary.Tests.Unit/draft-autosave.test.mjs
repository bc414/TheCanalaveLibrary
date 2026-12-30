// When draft-autosave.js has a long form backed up, and when it has the browser ask before the page goes, on a stand-in page.
// DraftAutosaveScriptTests runs this file.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const script = readFileSync(new URL('../TheCanalaveLibrary.SharedUI/wwwroot/js/draft-autosave.js', import.meta.url), 'utf8');

/** A page with a form on it. `page.asked` holds Blazor's answers still owed, in the order it was asked for them. */
function open() {
  const page = { asked: [], sent: [], waiting: new Map() };
  const heard = {};
  const listen = (type, listener) => (heard[type] ??= new Set()).add(listener);
  const fire = (type, event) => heard[type]?.forEach((listener) => listener(event));
  const window = { addEventListener: listen };
  page.document = { activeElement: null, hidden: false, addEventListener: listen };
  let timers = 0;
  runInNewContext(script, {
    window,
    document: page.document,
    Event: class { constructor(type) { this.type = type; } },
    setTimeout: (work) => (page.waiting.set(++timers, work), timers),
    clearTimeout: (timer) => page.waiting.delete(timer),
  });
  const api = window.canalaveDraftAutosave;

  const element = (within, is = {}) => {
    const it = { ...is };
    it.fire = (type, more) => fire(type, { type, target: it, composedPath: () => [it, ...(within ? [within] : [])], ...more });
    it.closest = (selector) => (selector === is.name ? it : selector === '[data-save-hold]' ? within : null);
    it.dispatchEvent = (event) => {
      page.sent.push(`${event.type}: ${it.value}`); // as Blazor's own listener does, ahead of the script's
      it.fire(event.type);
    };
    return it;
  };
  page.show = () => {
    const fields = { name: 'the fields' };
    const host = { isConnected: true, closest: () => fields };
    const draft = { invokeMethodAsync: (method) => new Promise((yes, no) => page.asked.push(Object.assign(yes, { method, no }))) };
    const form = {
      host,
      start: () => api.start(host, draft),
      saved: () => api.saved(host),
      letGo: () => api.letGo(host),
      box: () => element(fields, { value: '' }),
      editor: element(fields),
      button: element(fields),
      link: element(fields, { name: 'a' }),
    };
    form.start();
    return form;
  };
  page.beside = element(null);
  page.inPoll = element({ name: 'the fields of a form within the form' });
  page.holds = api.holds;
  page.type = (box, text) => {
    if ('value' in box) box.value = text;
    page.document.activeElement = box;
    box.fire('input');
  };
  /** What a user does who goes on to something else. A text typed back to what it was ends in no change. */
  page.leave = (box, changed = true) => {
    if (changed) box.fire('change');
    page.document.activeElement = null;
    fire('focusout', {});
  };
  page.answer = async (kept) => {
    page.asked.shift()(kept);
    await new Promise(setImmediate);
  };
  page.pauses = () => {
    for (const [timer, work] of [...page.waiting]) {
      page.waiting.delete(timer);
      work();
    }
  };
  page.asksBeforeItGoes = () => {
    let asks = false;
    fire('beforeunload', { preventDefault: () => (asks = true) });
    return asks;
  };
  page.hide = () => {
    page.document.hidden = true;
    fire('visibilitychange', {});
  };
  return page;
}

test('what is typed is backed up once the typing pauses, and until then the browser asks', async () => {
  const page = open(), form = page.show();
  page.type(form.editor);
  page.type(form.editor);
  assert.equal(page.waiting.size, 1, 'the pause begins anew at each letter');
  assert.equal(page.asked.length, 0);

  page.pauses();
  assert.equal(page.asked[0].method, 'KeepAsync');
  assert.ok(page.asksBeforeItGoes(), 'the backup is on its way');
  page.asked.pop();
  await page.answer(true);
  assert.ok(!page.asksBeforeItGoes());
});

test('a page whose form nobody has touched goes without a question, and so does one without a form', () => {
  const page = open();
  assert.ok(!page.asksBeforeItGoes());
  page.beside.fire('click');
  const form = page.show();
  page.beside.fire('click');
  form.link.fire('click');
  form.button.fire('keydown', { key: 'Tab' });
  assert.ok(!page.asksBeforeItGoes());
  assert.equal(page.asked.length, 0);
});

test('a press in the form, a key that picks and a box that is left have it kept at once', async () => {
  for (const act of [(page, form) => form.button.fire('click'), (page, form) => form.box().fire('keydown', { key: 'Enter' }), (page, form) => page.leave(form.box())]) {
    const page = open(), form = page.show();
    act(page, form);
    assert.equal(page.asked.length, 1);
    await page.answer(true);
    assert.ok(!page.asksBeforeItGoes(), 'it is kept, or has changed nothing');
  }
});

test('a press beside the form, as on the menu with Log out, does not wait for the pause', async () => {
  const page = open(), form = page.show();
  page.type(form.editor);
  page.beside.fire('click');
  assert.equal(page.waiting.size, 0);
  await page.answer(true);
  assert.ok(!page.asksBeforeItGoes());
});

test('what could not be kept is asked about, whatever the reason', async () => {
  for (const refuse of [(page) => page.answer(false), async (page) => page.asked.shift().no(new Error('the circuit is gone'))]) {
    const page = open(), form = page.show();
    page.type(form.editor);
    page.pauses();
    await refuse(page);
    assert.ok(page.asksBeforeItGoes());
    assert.equal(page.asked.length, 1, 'and it is tried again for who stays');
  }
});

test('what is typed while a backup is on its way is not kept by it, and an older answer takes nothing back', async () => {
  const page = open(), form = page.show();
  form.button.fire('click');
  page.type(form.editor);
  const older = page.asked.shift();
  older(true);
  await new Promise(setImmediate);
  assert.ok(page.asksBeforeItGoes());

  page.asked.length = 0;
  form.button.fire('click');
  form.button.fire('click');
  const [first, last] = page.asked;
  last(true);
  await new Promise(setImmediate);
  first(true);
  await new Promise(setImmediate);
  assert.ok(!page.asksBeforeItGoes());
});

test('a box still being typed in, of which Blazor has not heard, is asked about, and Blazor hears of it then', async () => {
  const page = open(), form = page.show(), title = form.box();
  page.type(title, 'A title');
  page.pauses();
  await page.answer(true);
  assert.ok(page.asksBeforeItGoes(), 'the backup has the form without the title');
  assert.deepEqual(page.sent, ['change: A title']);
  await page.answer(true);
  assert.ok(!page.asksBeforeItGoes());

  page.type(title, 'A title');
  page.leave(title, false);
  page.pauses();
  await page.answer(true);
  page.document.activeElement = title;
  assert.ok(!page.asksBeforeItGoes(), 'nothing has been typed since it was entered again');

  const search = form.box();
  page.type(search, 'dra');
  search.value = ''; // the pick has Blazor empty the box, which keeps the focus, and the browser says nothing of either
  search.fire('keydown', { key: 'Enter' });
  await page.answer(true);
  assert.ok(!page.asksBeforeItGoes(), 'what was picked is kept, and nothing is being typed');
  page.type(search, 'dra');
  assert.ok(page.asksBeforeItGoes(), 'the next is typed in the same box');
});

test('a tab that is put away has the form kept, the box being typed in with it', async () => {
  const page = open(), form = page.show();
  page.type(form.box(), 'A title');
  page.hide();
  assert.deepEqual(page.sent, ['change: A title']);
  assert.equal(page.asked.length, 1);
  await page.answer(true);
  page.hide();
  assert.equal(page.asked.length, 0, 'there is nothing more to keep');
});

test('a page that Blazor has let go of asks nothing, and hears of the box being typed in', async () => {
  const page = open(), form = page.show();
  page.type(form.box(), 'A title');
  form.letGo();
  assert.deepEqual(page.sent, ['change: A title']);
  assert.ok(!page.asksBeforeItGoes());
  await page.answer(false);
  assert.ok(!page.asksBeforeItGoes());
});

test('a save has what was typed since looked at, and kept', async () => {
  const page = open(), form = page.show();
  page.type(form.editor);
  form.saved();
  await page.answer(true);
  assert.ok(!page.asksBeforeItGoes());
});

test('the draft holds what is typed in the form once it is kept, and nothing of a form beside or within it', async () => {
  const page = open();
  assert.ok(!page.holds(page.beside), 'there is no form');
  const form = page.show();
  page.type(form.editor);
  assert.ok(!page.holds(form.editor), 'not on the device yet');

  page.pauses();
  await page.answer(true);

  assert.deepEqual([form.editor, page.beside, page.inPoll].map(page.holds), [true, false, false]);

  const notes = form.box();
  page.type(notes, 'A note');
  assert.deepEqual([form.editor, notes].map(page.holds), [true, false], 'the pause is not over');
  page.pauses();
  await page.answer(true);
  assert.deepEqual([form.editor, notes].map(page.holds), [true, false], 'Blazor hears of it only once the box is left');
  page.leave(notes); // as for the dialog that says that the connection is away
  assert.deepEqual([form.editor, notes].map(page.holds), [true, false], 'its backup has no answer yet');
  await page.answer(true);
  assert.deepEqual([form.editor, notes].map(page.holds), [true, true]);
});

test('a start whose answer was lost forgets nothing when it is made again', () => {
  const page = open(), form = page.show();
  page.type(form.editor);
  form.start();
  assert.ok(page.asksBeforeItGoes());
});

test('a form that has left the page is not asked about, nor told of the next one', async () => {
  const page = open(), left = page.show();
  page.type(left.editor);
  left.host.isConnected = false;
  assert.ok(!page.asksBeforeItGoes());

  const next = page.show();
  page.type(next.editor);
  left.letGo();
  left.saved();
  assert.ok(page.asksBeforeItGoes());
});
