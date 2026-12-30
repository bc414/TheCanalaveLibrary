// What save-hold.js holds and gives back, on a stand-in page. SaveHoldTests runs this file.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const script = readFileSync(new URL('../TheCanalaveLibrary.SharedUI/wwwroot/js/save-hold.js', import.meta.url), 'utf8');

/** A page whose elements are a tree of names, such as `form` or `[data-saves]`. */
class Element {
  constructor(page, name, ...children) {
    Object.assign(this, { page, name, children, watchers: [] });
    for (const child of children) child.parentElement = this;
  }
  matches(selector) {
    return this.name === selector;
  }
  closest(selector) {
    return this.matches(selector) ? this : (this.parentElement?.closest(selector) ?? null);
  }
  querySelector(selector) {
    for (const child of this.children) {
      const found = child.matches(selector) ? child : child.querySelector(selector);
      if (found) return found;
    }
    return null;
  }
  contains(other) {
    return other === this || this.children.some((child) => child.contains(other));
  }
  focus() {
    if (!this.closest('[data-save-hold]')?.inert) this.page.document.activeElement = this;
  }
  blur() {
    this.page.seen.push('typed text sent');
    this.page.document.activeElement = this.page.document.body;
  }
  get inert() {
    return this.isInert ?? false;
  }
  set inert(value) {
    this.isInert = value;
    this.page.seen.push(value ? 'held' : 'given back');
    for (const watcher of this.watchers) watcher();
  }
}

function open() {
  const hear = {}, body = {};
  const page = { seen: [], document: { body, activeElement: body }, waiting: [] };
  page.element = (name, ...children) => new Element(page, name, ...children);
  const window = { addEventListener: (type, listener) => (hear[type] = listener) };
  runInNewContext(script, {
    window,
    document: page.document,
    setTimeout: (work) => page.waiting.push(work),
    setInterval: (work) => (page.later = work),
    clearInterval: () => delete page.later,
    MutationObserver: class {
      constructor(changed) {
        this.changed = changed;
      }
      observe(host) {
        host.watchers.push(() => this.gone || this.changed());
      }
      disconnect() {
        this.gone = true;
      }
    },
  });
  /** Fields that Blazor answers for: `held` is what the component says behind the press. */
  page.fields = (held, ...children) => {
    const host = page.element('[data-save-hold]', ...children);
    window.canalaveSaveHold.start(host, { invokeMethodAsync: async () => (page.seen.push('asked'), held()) });
    return host;
  };
  page.click = (target, defaultPrevented = false) => hear.click({ target, defaultPrevented });
  page.submit = (target) => hear.submit({ target });
  page.behindThePress = async () => {
    for (const work of page.waiting.splice(0)) await work();
  };
  return page;
}

test('the fields are held at the press, once what was typed in them is on its way, and until Blazor gives them back', async () => {
  const page = open();
  const box = page.element('textarea'), save = page.element('[data-saves]');
  const host = page.fields(() => true, box);
  page.element('div', host, page.element('div', save));
  box.focus();

  page.click(save);
  assert.deepEqual(page.seen, ['typed text sent', 'held']);
  box.focus();
  assert.notEqual(page.document.activeElement, box, 'nothing more can be typed');
  await page.behindThePress();
  assert.ok(host.inert, 'its save is on its way');

  host.inert = false; // as Blazor's render does once it is refused
  assert.equal(page.document.activeElement, box, 'the typist goes on where they were');
});

test('what the form says of an accepted save, in its fields or beside them, is brought into view as they are given back', () => {
  for (const beside of [false, true]) {
    const page = open();
    const said = page.element('[data-saved]'), form = page.element('form'), save = page.element('[data-saves]');
    said.scrollIntoView = (how) => page.seen.push(`in view: ${how.block}`);
    const host = page.fields(() => true, form), panel = page.fields(() => true), save2 = page.element('[data-saves]');
    const card = page.element('div', host, save);
    page.element('div', card, page.element('div', panel, save2));
    const place = beside ? card : form;
    for (const accepted of [true, false]) {
      page.click(save);
      if (accepted) place.children.push(said);
      page.seen.length = 0;
      host.inert = false;
      assert.deepEqual(page.seen, accepted ? ['given back', 'in view: nearest'] : ['given back']);

      page.click(save2);
      page.seen.length = 0;
      panel.inert = false;
      assert.deepEqual(page.seen, ['given back'], 'the panel beside the form says nothing of the form');

      page.click(save);
      page.seen.length = 0;
      host.inert = false;
      assert.deepEqual(page.seen, ['given back'], 'it says nothing new, as where a draft was restored after a save');
      if (accepted) place.children.pop(); // the next press takes it away, and is refused
    }
  }
});

test('fields given back once their form has left the page are no error', async () => {
  const page = open();
  const save = page.element('[data-saves]'), host = page.fields(() => Promise.reject(new Error('gone')));
  page.element('div', host, save);
  page.click(save);
  host.parentElement = null;
  await page.behindThePress();
  assert.ok(!host.inert);
});

test('a press that saves nothing gives the fields back, and so does one whose circuit is gone', async () => {
  for (const held of [() => false, () => Promise.reject(new Error('gone'))]) {
    const page = open();
    const save = page.element('[data-saves]'), host = page.fields(held);
    page.element('div', host, save);
    page.click(save);
    assert.ok(host.inert);
    await page.behindThePress();
    assert.ok(!host.inert);
  }
});

test('a question lost with the connection is asked again until it is answered', async () => {
  for (const held of [true, false]) {
    const page = open();
    const answers = [new Promise(() => {}), new Promise(() => {}), held];
    const save = page.element('[data-saves]'), host = page.fields(() => answers.shift());
    page.element('div', host, save);
    page.click(save);
    page.waiting.shift()();
    page.later();
    assert.ok(host.inert, 'nobody has said that nothing is being saved');
    await page.later();
    assert.equal(host.inert, held);
    assert.equal(page.later, undefined, 'it was answered');
  }
});

test('an answer that comes once the fields were given back leaves them to the next press', async () => {
  const page = open();
  let answer;
  const save = page.element('[data-saves]');
  const host = page.fields(() => new Promise((resolve) => (answer = resolve)));
  page.element('div', host, save);
  page.click(save);
  const asked = page.waiting.shift()();
  host.inert = false; // as Blazor's render does once it is refused
  assert.equal(page.later, undefined, 'there is nothing left to ask');
  page.click(save);
  answer(false);
  await asked;
  assert.ok(host.inert);
});

// A reply pressed as another conversation was opened was never sent, and nobody was told (2026-12-30).
test('a press is known to be unheard where Blazor has let the form go before it came', async () => {
  const gone = () => Promise.reject(new Error('gone'));
  for (const [held, unheard] of [[() => true, null], [() => false, null], [gone, 'the button']]) {
    const page = open();
    const save = page.element('[data-saves]'), host = page.fields(held);
    page.element('div', host, save);
    assert.ok(!host.unheard, 'nothing was pressed');
    page.click(save);
    assert.equal(host.unheard, save);
    await page.behindThePress();
    assert.equal(host.unheard, unheard && save);
  }
});

test('a press that Blazor has answered was heard, whatever became of the question behind it, whose answer says nothing of the next', async () => {
  const page = open();
  let answer;
  const save = page.element('[data-saves]');
  const host = page.fields(() => new Promise((resolve) => (answer = resolve)));
  page.element('div', host, save);
  page.click(save);
  const asked = page.waiting.shift()();
  host.inert = false; // as Blazor's render does once it is refused
  assert.ok(!host.unheard);
  page.click(save);
  answer(false);
  await asked;
  assert.ok(host.unheard);
});

test('the focus stays where it went meanwhile', async () => {
  const page = open();
  const box = page.element('textarea'), save = page.element('[data-saves]'), elsewhere = page.element('input');
  const host = page.fields(() => false, box);
  page.element('div', host, save, elsewhere);
  box.focus();
  page.click(save);
  elsewhere.focus();
  await page.behindThePress();
  assert.equal(page.document.activeElement, elsewhere);
});

test('a form is held by its submit, whether the fields are inside it or around it', () => {
  const page = open();
  const inside = page.fields(() => true), form = page.element('form', inside);
  page.submit(form);
  assert.ok(inside.inert);
  const inner = page.element('form'), around = page.fields(() => true, inner);
  page.submit(inner);
  assert.ok(around.inert);
});

test('only the fields nearest to the button are held, and none outside its dialog', () => {
  const page = open();
  const own = page.element('[data-saves]'), inDialog = page.element('[data-saves]');
  const near = page.fields(() => true);
  const whole = page.fields(() => true, page.element('div', near, own), page.element('[role=dialog]', inDialog));
  page.click(inDialog);
  assert.deepEqual(page.seen, []);
  page.click(own);
  assert.ok(near.inert && !whole.inert);
});

test('a dropped click, another button and fields not yet Blazor\'s hold nothing', () => {
  const page = open();
  const save = page.element('[data-saves]'), cancel = page.element('button');
  page.element('div', page.fields(() => true), save, cancel);
  page.click(save, true);
  page.click(cancel);
  const early = page.element('[data-saves]');
  page.element('div', page.element('[data-save-hold]'), early);
  page.click(early);
  assert.deepEqual(page.seen, []);
});
