// What single-click.js lets through, on a stand-in page. SingleClickTests runs this file.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const script = readFileSync(new URL('../TheCanalaveLibrary.SharedUI/wwwroot/js/single-click.js', import.meta.url), 'utf8');

class Element {
  constructor(tag, { parent, control, marked } = {}) {
    Object.assign(this, { tag, parent, control, marked });
  }
  closest(selectors) {
    const own = this.marked ? [this.tag, '[data-single-click]'] : [this.tag];
    return selectors.split(', ').some((s) => own.includes(s)) ? this : (this.parent?.closest(selectors) ?? null);
  }
}

/** A page that shows one element wherever it is clicked, but for those `at` a place of their own, by x. */
function page(shown, { storage = new Map(), opened = 0 } = {}) {
  const hear = {};
  const found = (x) => self.at[x] ?? self.shown;
  const self = {
    shown,
    at: {},
    location: { pathname: '/story/1' },
    storage,
    /** Whether a click at `time` goes through. */
    click(time, { x = 100, detail = 1, pointerType = 'mouse', on = found(x) } = {}) {
      let through = true;
      const drop = () => (through = false);
      hear.click({ target: on, timeStamp: time - opened, clientX: x, clientY: 100, detail, pointerType, preventDefault: drop, stopPropagation: drop });
      return through;
    },
    /** Whether Enter's press at `time` goes through; one held down presses again and again. */
    enter(time, repeat = false) {
      hear.keydown({ key: 'Enter', repeat });
      const through = self.click(time, { x: 0, detail: 0 });
      if (!repeat) hear.keyup({ key: 'Enter', repeat });
      return through;
    },
    /** Whether Space's press, held down before it is let go at `time`, goes through. */
    space(time) {
      hear.keydown({ key: ' ', repeat: true });
      hear.keyup({ key: ' ', repeat: false });
      return self.click(time, { x: 0, detail: 0 });
    },
  };
  runInNewContext(script, {
    window: { addEventListener: (type, listener) => (hear[type] = listener) },
    document: { elementFromPoint: found },
    location: self.location,
    performance: { timeOrigin: opened },
    sessionStorage: { getItem: (key) => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value) },
  });
  return self;
}

const button = (options) => new Element('button', options);

test('a second click on the same control goes through, also on another part of it', () => {
  const next = button();
  const p = page(new Element('span', { parent: next }));
  assert.ok(p.click(0));
  assert.ok(p.click(200, { detail: 2 }));
  assert.ok(p.click(400, { detail: 3, on: next }));
});

for (const [how, second] of Object.entries({
  'that the browser counts': { detail: 2 },
  'that it counts anew, being a few pixels off,': { x: 106 },
  'of a finger, further off,': { x: 118, pointerType: 'touch' },
}))
  test(`a second click ${how} is dropped on what the first one brought under the pointer`, () => {
    const p = page(button());
    assert.ok(p.click(0));
    p.shown = button();
    assert.ok(!p.click(300, second));
    assert.ok(!p.click(450, { ...second, detail: second.detail && 3 }), 'and so is the third');
    assert.ok(p.click(1500), 'a later one is meant');
  });

test('one who clicks on and on is heard again after a moment, but on a marked button only after a pause', () => {
  for (const marked of [false, true]) {
    const p = page(button({ marked }));
    assert.ok(p.click(0));
    p.shown = button({ marked });
    for (const time of [300, 600, 900]) assert.ok(!p.click(time, { detail: 2 }));
    assert.equal(p.click(1200, { detail: 2 }), !marked);
    assert.ok(p.click(2500));
  }
});

test('a click beside a dialog closes it and presses nothing below', () => {
  const p = page(new Element('div'));
  assert.ok(p.click(0));
  p.shown = button();
  assert.ok(!p.click(150, { detail: 2 }));
});

test('a quick click on a control beside the first one goes through while the first one still stands', () => {
  const p = page(button());
  p.at[106] = button();
  assert.ok(p.click(0));
  assert.ok(p.click(300, { x: 106 }));
});

test('a marked button takes one click of a double click, wherever the other lands', () => {
  const p = page(button({ marked: true }));
  assert.ok(p.click(0));
  assert.ok(!p.click(200, { detail: 2 }));
  p.at[106] = button();
  assert.ok(p.click(2000, { x: 106 }));
  assert.ok(!p.click(2200));
});

test('each click on a label reaches its box, to which the browser hands it on', () => {
  const box = new Element('input');
  const p = page(new Element('span', { parent: new Element('label', { control: box }) }));
  for (const [time, detail] of [[0, 1], [200, 2]]) {
    assert.ok(p.click(time, { detail }));
    assert.ok(p.click(time, { detail, on: box }));
  }
});

test('a second click on another page is dropped, though the same button stands there', () => {
  const p = page(button());
  assert.ok(p.click(0));
  p.location.pathname = '/story/2';
  assert.ok(!p.click(200, { detail: 2 }));
  assert.ok(p.click(1500));
});

test('a second click on a page loaded anew is dropped', () => {
  const { storage, click } = page(button());
  assert.ok(click(0));
  const loaded = page(button(), { storage, opened: 100 });
  assert.ok(!loaded.click(300, { x: 104 }));
  assert.ok(loaded.click(1500));
});

test('Enter held down, or a key pressed twice, counts once on a marked button, and as often as it is pressed on another', () => {
  for (const marked of [false, true]) {
    const p = page(button({ marked }));
    assert.ok(p.enter(0));
    for (const time of [600, 630, 660]) assert.equal(p.enter(time, true), !marked, 'held down');
    assert.ok(p.enter(2000));
    assert.equal(p.enter(2300), !marked, 'twice');
    assert.ok(p.enter(2600), 'who presses on and on is heard again after a moment');
    assert.ok(p.space(4000), 'Space presses once, however long it is held');
    p.shown = button({ marked });
    assert.ok(p.enter(4200), 'the next button');
  }
});

test("a key's press goes through, and so does a second click whose first the page never heard", () => {
  const p = page(button());
  assert.ok(p.click(0));
  p.shown = button();
  assert.ok(p.click(200, { detail: 0 }));
  assert.ok(p.click(800, { x: 300, detail: 2 }), 'the last one heard being elsewhere');
  p.shown = button();
  assert.ok(p.click(5000, { x: 300, detail: 2 }), 'or long ago');
});
