// What rich-text-editor.js makes of an address typed in an editor's link box, what the page hears of the text, and when a
// text that is kept under a name is in its box again, an editor's or a plain one, on stand-ins for Quill and the tab.
// HtmlSanitizationServiceTests runs this file.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const script = readFileSync(new URL('../TheCanalaveLibrary.SharedUI/wwwroot/js/rich-text-editor.js', import.meta.url), 'utf8');

/** What an editor holds, with no list in it. */
const holding = (...paragraphs) => ({ children: paragraphs.map((outerHTML) => ({ outerHTML })), querySelector: () => null });

/** Makes an editor in the box. */
function edit(box, tooltip = { textbox: {} }) {
  const on = (event, listener) => (box.fire = { [event]: listener });
  const page = { Event, Quill: function () { return { root: holding(), theme: { tooltip }, on }; } };
  page.window = page;
  runInNewContext(script, page);
  page.canalaveEditor.start({ children: [{}, box] }, '', 'id');
}

/** What Quill's own save, which makes the link, finds in the box. */
function linked(typed) {
  let address;
  const tooltip = {
    textbox: { value: typed },
    save() {
      address = this.textbox.value;
    },
  };
  edit({}, tooltip);
  tooltip.save();
  return address;
}

test('the box that a link is typed in has a name to hear', () => {
  const textbox = {};
  edit({}, { textbox });
  assert.equal(textbox.ariaLabel, 'Link address');
});

test('the page hears of any change to the text, as of a paste, which the browser says nothing of', () => {
  const heard = [];
  const box = { dispatchEvent: (event) => heard.push([event.type, event.bubbles]) };
  edit(box);
  assert.deepEqual(heard, []);
  box.fire['text-change']();
  assert.deepEqual(heard, [['input', true]]);
});

test('a circuit that makes the call again, where its answer was lost, finds the editor there is', () => {
  const box = load(new Map()).open(null);
  box.type('Typed');
  box.start();
  assert.equal(box.text(), 'Typed');
});

for (const typed of [
  'example.com/page', 'www.example.com', 'example.com:8080/x', 'example.com?a=1', 'example.com/chapter2.html', 'example.com/@name',
  'my_site.tumblr.com', 'some_author.livejournal.com/1.html', 'html.example.com', 'münchen.de',
  'எடுத்துக்காட்டு.சிங்கப்பூர்', 'example.com.', 'example.com./x', '192.168.0.1:8080/page',
])
  test(`${typed} is a site`, () => assert.equal(linked(` ${typed} `), `https://${typed}`));

for (const typed of ['some_name@example.com', 'name@example.com?subject=x'])
  test(`${typed} is an email address`, () => assert.equal(linked(typed), `mailto:${typed}`));

for (const typed of [
  'https://example.com/page', 'HTTP://example.com', 'https:\\\\example.com', '//example.com/page', 'mailto:name@example.com', '/story/1',
  '#_ftn1', 'chapter2.html', 'chapter2.html.', 'chapter_2.xhtml#part', 'chapter.2', '',
])
  test(`${typed || 'nothing'} stays as it is`, () => assert.equal(linked(typed), typed));

const markup = (text) => `<p>${text || '<br>'}</p>`;

/** An editor with a text in it, as far as keeping that text goes. */
class Editor {
  listeners = [];
  theme = { tooltip: { textbox: {} } };
  clipboard = { convert: ({ html }) => html.replace(/<[^>]*>/g, '') };
  root = holding(markup(''));
  text = '';
  on(_, listener) { this.listeners.push(listener); }
  getText() { return `${this.text}\n`; }
  getLength() { return this.text.length + 1; }
  setContents(text) {
    this.text = text;
    this.root = holding(markup(text));
    this.listeners.forEach((listener) => listener());
  }
}

/** A page the tab has loaded. `storage` is the tab's own, which outlives the page. */
function load(storage) {
  const boxes = [];
  const page = {
    Event,
    document: { querySelectorAll: () => boxes },
    Quill: class extends Editor {
      static find = (box) => box.__quill;
      constructor(box) { super(); this.setContents(box.stored); }
    },
    sessionStorage: {
      getItem: (name) => storage.get(name) ?? null,
      setItem: (name, html) => storage.set(name, html),
      removeItem: (name) => storage.delete(name),
    },
  };
  page.window = page;
  runInNewContext(script, page);
  const { canalaveEditor } = page;
  return {
    canalaveEditor,
    /** @param stored what the site has of the text, for an edit. */
    open(name, { closest, stored = '' } = {}) {
      const box = { dispatchEvent() { }, stored }, host = { children: [{}, box], querySelector: () => box, closest };
      boxes.push(box);
      const start = (as = name) => canalaveEditor.start(host, '', 'id', as);
      const opened = start();
      return {
        opened, mayBeSent: !!opened?.sent, keptAs: box.keptAs, start,
        type: (text) => box.__quill.setContents(text), text: () => box.__quill.text, load: (text) => canalaveEditor.loadHtml(host, text),
        beside: (value, of = null) => canalaveEditor.beside('id', value, of),
      };
    },
    /** A plain box, which shows `stored` or, where its page still holds what was `typed` in the one before it, that. */
    openPlain(name, { stored = null, typed = stored ?? '' } = {}) {
      const listeners = [], heard = [];
      const box = {
        value: typed,
        addEventListener: (_, listener) => listeners.push(listener),
        dispatchEvent: ({ type, bubbles }) => {
          heard.push([type, bubbles, box.value]);
          if (type === 'input') listeners.forEach((listener) => listener());
        },
      };
      boxes.push(box);
      const host = { querySelector: () => box };
      const start = () => canalaveEditor.startPlain(host, name, stored);
      return {
        opened: start(), start, box, heard,
        type: (text) => {
          box.value = text;
          box.dispatchEvent(new Event('input', { bubbles: true }));
        },
        putBack: () => canalaveEditor.putBack(host),
      };
    },
    send(name, text, html = markup(text)) {
      canalaveEditor.sending(name, html);
      return (sent) => canalaveEditor.answered(name, html, sent);
    },
  };
}

test('a kept text is in its own box again, after another conversation and after a full load, until it is emptied', () => {
  const tab = new Map(), page = load(tab);
  page.open('reply:1:7').type('Half a reply');

  assert.equal(page.open('reply:1:8').text(), '', 'another conversation');
  assert.equal(page.open('reply:2:7').text(), '', 'another member');
  assert.equal(page.open(null).text(), '', 'a box whose text is not kept');
  const again = load(tab).open('reply:1:7');
  assert.equal(again.text(), 'Half a reply');
  assert.equal(again.keptAs, 'reply:1:7', 'by which lost-changes.js knows that the text is not lost with the page');

  again.type('Half a reply, and more');
  again.start(); // a circuit makes the call again where its answer was lost
  assert.equal(again.text(), 'Half a reply, and more');
  assert.equal(page.open('reply:1:7').text(), 'Half a reply, and more');

  again.type(' \u00a0');
  assert.equal(tab.size, 0, 'the tab keeps nothing of a text that is gone');
});

test('a sent text is not in its box again, whether the box was still there or not', () => {
  for (const stays of [true, false]) {
    const tab = new Map(), page = load(tab), box = page.open('reply:1:7');
    box.type('A reply');
    const answer = page.send('reply:1:7', 'A reply\ufeff'); // with the mark that a style picked since leaves, which is no change of the text
    if (stays) box.load('');
    answer(true);
    answer(true); // made again
    assert.equal(page.open('reply:1:7').text(), '');
    assert.equal(tab.size, 0);
  }
});

test('a text on its way is not put in a box opened meanwhile, and is there again once it is refused', () => {
  const page = load(new Map());
  page.open('reply:1:7').type('A reply');
  const answer = page.send('reply:1:7', 'A reply');

  assert.equal(page.open('reply:1:7').text(), '');
  answer(false);
  const again = page.open('reply:1:7');
  assert.equal(again.text(), 'A reply');
  assert.equal(again.mayBeSent, false);
});

// It came back as if it had never been sent, and was sent twice (2026-12-30).
test('a text whose answer never came is in its box again, which says that it may have been sent until it is changed', () => {
  for (const unanswered of [
    (tab, page) => page.send('reply:1:7', 'A reply') && load(tab), // the page goes while the text is on its way
    (_, page) => (page.send('reply:1:7', 'A reply')(null), page),
  ]) {
    const tab = new Map(), first = load(tab);
    first.open('reply:1:7').type('A reply');
    const page = unanswered(tab, first);

    for (const box of [page.open('reply:1:7'), load(tab).open('reply:1:7')]) {
      assert.equal(box.text(), 'A reply');
      assert.equal(box.mayBeSent, true);
      assert.equal(box.start().sent, true, 'made again');
    }
    page.open('reply:1:7').type('Another');
    assert.equal(page.open('reply:1:7').mayBeSent, false);
    page.open('reply:1:7').type('');
    assert.equal(tab.size, 0);
  }
});

// The refusal took the word with it, and the text could be sent twice (2026-12-30).
test('a refusal leaves the word that an earlier send of the same text may have stored it', () => {
  const tab = new Map(), page = load(tab), box = page.open('reply:1:7');
  box.type('A reply');
  page.send('reply:1:7', 'A reply')(null);

  const answer = page.send('reply:1:7', 'A reply\ufeff'); // no change of the text, as above
  answer(false);
  answer(false); // made again
  assert.equal(load(tab).open('reply:1:7').mayBeSent, true);

  box.type('Another');
  page.send('reply:1:7', 'Another')(false);
  assert.equal(load(tab).open('reply:1:7').mayBeSent, false);
});

test('what is typed while the text before it is on its way stays once that one is sent', () => {
  const page = load(new Map());
  page.open('reply:1:7').type('A reply');
  const answer = page.send('reply:1:7', 'A reply');
  page.open('reply:1:7').type('The next one');

  answer(true);

  assert.equal(page.open('reply:1:7').text(), 'The next one');
});

// A new reply that was refused could come back with the word that an earlier visit's text had left (2026-12-30).
test('what a box holds already as its text comes to be kept takes the place of what an earlier visit left there', () => {
  const tab = new Map(), page = load(tab);
  page.open('reply:1:7').type('Earlier');
  page.send('reply:1:7', 'Earlier')(null);

  const box = page.open(null);
  box.type('A new reply');
  assert.equal(box.start('reply:1:7'), undefined);

  assert.equal(box.text(), 'A new reply');
  page.send('reply:1:7', 'A new reply')(false);
  const again = load(tab).open('reply:1:7');
  assert.equal(again.text(), 'A new reply');
  assert.equal(again.mayBeSent, false);
});

test('the refusal of a box that holds nothing to keep, as an empty one or an edit that changed nothing, leaves nothing in the tab', () => {
  for (const stored of ['', 'Stored']) {
    const tab = new Map(), page = load(tab);
    page.open('about-me:1', { stored });
    page.send('about-me:1', stored)(false);
    assert.equal(tab.size, 0);
  }
});

test('a text that an earlier version of the script kept is let go, and its box works', () => {
  const box = load(new Map([['reply:1:7', '<p>A reply</p>']])).open('reply:1:7');
  assert.equal(box.text(), '');
  box.type('Another');
  assert.equal(box.text(), 'Another');
});

// It was gone once another page was opened (2026-12-30).
test('an unsaved edit is in its box again, with whether the site has another text by then than it was begun on', () => {
  const tab = new Map(), page = load(tab), name = 'comment-edit:1:5';
  page.open(name, { stored: 'Stored' }).type('Stored, and more');

  assert.equal(page.open('comment-edit:1:6', { stored: 'Other' }).opened, undefined);
  const again = load(tab).open(name, { stored: 'Stored' });
  assert.equal(again.text(), 'Stored, and more');
  assert.deepEqual({ ...again.opened }, { sent: false, newer: false, beside: undefined, besideOf: undefined });

  for (const more of ['', '!']) {
    const later = load(tab).open(name, { stored: 'Newer' });
    assert.equal(later.text(), 'Stored, and more', 'as it was left');
    assert.equal(later.opened.newer, true, 'also at a visit after the one that was told of it');
    later.start(); // made again
    later.type(`Stored, and more${more}`);
  }

  again.type('Stored');
  assert.equal(tab.size, 0, 'the tab keeps nothing of an edit that was taken back by hand');
});

test('an edit is not in its box again once the site has it, whether its answer came or not', () => {
  for (const answered of [true, null]) {
    const tab = new Map(), page = load(tab);
    page.open('about-me:1', { stored: 'Stored' }).type('Edited');
    page.send('about-me:1', 'Edited')(answered);

    const again = load(tab).open('about-me:1', { stored: 'Edited' });
    assert.equal(again.opened, undefined);
    assert.equal(tab.size, 0);
  }
});

test('what is typed on in a box that stays once its edit is saved, or while it is, is a change of what was saved', () => {
  for (const meanwhile of [false, true]) {
    const tab = new Map(), page = load(tab), box = page.open('about-me:1', { stored: '' });
    box.type('Saved');
    const answer = page.send('about-me:1', 'Saved');
    if (meanwhile) box.type('Saved, and more');
    answer(true);
    if (!meanwhile) box.type('Saved, and more');

    const again = load(tab).open('about-me:1', { stored: 'Saved' });
    assert.equal(again.text(), 'Saved, and more');
    assert.equal(again.opened.newer, false);
    box.type('Saved');
    assert.equal(tab.size, 0);

    box.type('Saved, and more');
    page.send('about-me:1', 'Saved, and more')(true);
    answer(true); // made again
    box.beside('A tagline', '');
    assert.equal(tab.size, 0, 'the later save is what the site has');
  }
});

test('a box that is given its saved text back has nothing unsaved, and one that was emptied after a send keeps the same text anew', () => {
  const tab = new Map(), page = load(tab);
  page.open('about-me:1', { stored: 'Stored' }).type('Edited');
  page.open('about-me:1', { stored: 'Stored' }).load('Stored');
  assert.equal(tab.size, 0);

  const composer = page.open('comment:1:Group:3');
  composer.type('Thanks!');
  page.send('comment:1:Group:3', 'Thanks!')(true);
  composer.load('');
  composer.type('Thanks!');
  assert.equal(load(tab).open('comment:1:Group:3').text(), 'Thanks!');
});

test('what stands beside a text is kept with it, whichever was changed last, and never alone', () => {
  const tab = new Map(), page = load(tab), box = page.open('comment:1:Chapter:3');
  box.beside('True', 'False');
  assert.equal(tab.size, 0);
  box.type('He dies.');
  assert.equal(load(tab).open('comment:1:Chapter:3').opened.beside, 'True');
  box.beside(null);
  assert.equal(load(tab).open('comment:1:Chapter:3').opened.beside, null);
  box.beside('True', 'False');

  page.send('comment:1:Chapter:3', 'He dies.')(null);
  const again = load(tab).open('comment:1:Chapter:3');
  assert.deepEqual({ ...again.opened }, { sent: true, newer: false, beside: 'True', besideOf: 'False' });
  again.beside(null);
  assert.equal(load(tab).open('comment:1:Chapter:3').mayBeSent, true, 'the text is still the one that was sent');
  again.beside('True', 'False');
  again.type('He dies!');
  const later = load(tab).open('comment:1:Chapter:3');
  later.type('He dies?');
  const { beside, besideOf } = load(tab).open('comment:1:Chapter:3').opened;
  assert.deepEqual([beside, besideOf], ['True', 'False'], 'what the box opened with stays beside it');

  box.start();
  page.canalaveEditor.forget('id');
  page.canalaveEditor.beside('id', 'False'); // it has left the page
});

// A group's description, a report's notes and every other such text were gone once another page was opened (2026-12-30).
test('what is typed in a plain box is in it again, of which its page hears as of typing, until it is emptied', () => {
  const tab = new Map(), page = load(tab);
  page.openPlain('box:1:group:').type('Two\nlines');

  assert.equal(page.openPlain('box:1:group:7', { stored: '' }).box.value, '', 'another box');
  const again = load(tab).openPlain('box:1:group:');
  assert.equal(again.box.value, 'Two\nlines');
  assert.deepEqual(again.heard, [['input', true, 'Two\nlines'], ['change', true, 'Two\nlines']]);
  assert.equal(again.opened.sent, false);

  again.type('Two\nlines, and more');
  again.start(); // a circuit makes the call again where its answer was lost
  assert.equal(again.box.value, 'Two\nlines, and more');
  again.type(' \n');
  assert.equal(tab.size, 0);
  assert.equal(page.canalaveEditor.startPlain(null, 'box:1:group:', null), undefined, 'a box that has left the page');
});

test('an unsaved edit of a plain text is in its box again, says whether the site has another by then, and can be given up for it', () => {
  const tab = new Map(), name = 'box:1:series:5';
  load(tab).openPlain(name, { stored: 'Stored' }).type('Stored, and more');

  for (const stored of ['Stored', 'Newer']) {
    const again = load(tab).openPlain(name, { stored });
    assert.equal(again.box.value, 'Stored, and more');
    assert.equal(again.opened.newer, stored === 'Newer');
  }
  const again = load(tab).openPlain(name, { stored: 'Newer' });
  again.putBack();
  assert.deepEqual(again.heard.at(-1), ['change', true, 'Newer']);
  assert.equal(tab.size, 0);
});

test('a plain text is not in its box again once it was sent, is once it was refused, and may have been sent where no answer came', () => {
  for (const [sent, text, mayBeSent] of [[true, ''], [false, 'Notes', false], [null, 'Notes', true]]) {
    const page = load(new Map());
    page.openPlain('box:1:report:Story:7').type('Notes');
    page.send('box:1:report:Story:7', 'Notes', 'Notes')(sent);
    const again = page.openPlain('box:1:report:Story:7');
    assert.equal(again.box.value, text);
    assert.equal(again.opened?.sent, mayBeSent);
  }
});

test('what is typed in a plain box after its edit was saved is a change of what was saved', () => {
  const tab = new Map(), page = load(tab), series = page.openPlain('box:1:series:5', { stored: 'Stored' });
  series.type('Edited');
  page.send('box:1:series:5', 'Edited', 'Edited')(true);
  assert.equal(tab.size, 0);

  series.type('Edited again');
  assert.equal(load(tab).openPlain('box:1:series:5', { stored: 'Edited' }).opened.newer, false);
  series.type('Edited');
  assert.equal(tab.size, 0);
});

test('what a page still holds of a plain text stays in the box, and takes the place of what an earlier visit left', () => {
  const tab = new Map(), page = load(tab);
  page.openPlain('box:1:reject-link:5').type('Earlier');

  const held = page.openPlain('box:1:reject-link:5', { typed: 'Held' });
  assert.equal(held.opened, undefined);
  assert.deepEqual(held.heard, []);
  assert.equal(load(tab).openPlain('box:1:reject-link:5').box.value, 'Held');
});

// A reply pressed as another conversation was opened was never sent, and nobody was told (2026-12-30).
test('the text of an editor that has left is handed over where the press that sends it was not heard, until it is let go', () => {
  const send = {}, archive = {}, fields = { parentElement: { contains: (button) => button === send } };
  const page = load(new Map()), box = page.open(null, { closest: () => fields });
  box.type('A reply');

  for (const unheard of [undefined, null, archive]) {
    fields.unheard = unheard;
    assert.equal(page.canalaveEditor.pressedLate('id'), null);
  }
  fields.unheard = send;
  assert.equal(page.canalaveEditor.pressedLate('id'), markup('A reply'));
  assert.equal(page.canalaveEditor.pressedLate('id'), markup('A reply'), 'made again where its answer was lost');
  page.canalaveEditor.forget('id');
  assert.equal(page.canalaveEditor.pressedLate('id'), null);
  assert.equal(box.text(), 'A reply');
});

/** The start of a line below for each kind of line that Quill has; no other line is of any. */
const kinds = { '1. ': 'ordered', '- ': 'bullet', '[] ': 'unchecked', '[x] ': 'checked' };

/** What the script makes of an editor with these lines in it, as `1. fruit` and `  - apple` in the level below: it opens with them, or they are `typed`. */
function lists(written, typed = false) {
  let fire, modules, lines = [];
  const write = () => (lines = written.map((line) => {
    const [, spaces, mark = '', text] = line.match(/^( *)(1\. |- |\[x?\] )?(.*)$/);
    return { list: kinds[mark], indent: spaces.length / 2 || undefined, text };
  }));
  if (!typed) write();
  const item = ({ list, indent, text }) => ({ dataset: { list }, className: indent ? `ql-indent-${indent}` : '', innerHTML: text });
  const quill = {
    theme: { tooltip: { textbox: {} } },
    on: (_, listener) => (fire = listener),
    root: {
      get children() {
        return lines.reduce((blocks, line, i) => {
          if (!line.list) blocks.push({ localName: 'p', outerHTML: `<p>${line.text}</p>` });
          else if (lines[i - 1]?.list) blocks.at(-1).children.push(item(line));
          else blocks.push({ localName: 'ol', children: [item(line)] });
          return blocks;
        }, []);
      },
      querySelector: () => lines.find(({ list, indent }) => indent || /checked/.test(list)),
    },
    getLines: () => lines.map(({ list, indent, text }) => ({ length: () => text.length + 1, formats: () => ({ list, indent }) })),
    updateContents({ ops }) {
      let at = 0;
      for (const { retain, attributes } of ops) {
        at += retain;
        let end = 0;
        const line = lines.find(({ text }) => (end += text.length + 1) === at);
        if (attributes) Object.assign(line, { list: attributes.list ?? undefined, indent: attributes.indent ?? undefined });
      }
    },
  };
  class Delta {
    ops = [];
    retain(retain, attributes) { return this.ops.push({ retain, attributes }), this; }
    chop() {
      while (this.ops.length && !this.ops.at(-1).attributes) this.ops.pop();
      return this;
    }
  }
  const page = { Event, Quill: Object.assign(function (_, options) { modules = options.modules; return quill; }, { import: () => Delta, find: () => quill }) };
  page.window = page;
  runInNewContext(script, page);
  const box = { dispatchEvent() { } }, host = { children: [{}, box], querySelector: () => box };
  page.canalaveEditor.start(host, '', 'id');
  if (typed) write(), fire();
  const shown = () => lines.map(({ list, indent = 0, text }) =>
    '  '.repeat(indent) + (Object.keys(kinds).find((mark) => kinds[mark] === list) ?? '') + text);
  const itemAt = (i) => (lines[i]?.list ? { formats: () => lines[i], prev: itemAt(i - 1) } : null);
  return {
    html: page.canalaveEditor.getHtml(host),
    shown: shown(),
    modules,
    /** What it shows once Tab was pressed at the start of the item. */
    tab(text) {
      const i = lines.findIndex((line) => line.text === text);
      quill.format = () => { lines[i].indent = (lines[i].indent ?? 0) + 1; fire(); };
      modules.keyboard.bindings.indent.handler(null, { collapsed: true, offset: 0, line: itemAt(i) });
      return shown();
    },
  };
}

// A list within a list was stored flat, and a numbered item after a bulleted one counted on in the editor alone (2026-12-30).
for (const [what, written, html] of [
  ['a level is a list within the item above it',
    ['A', '1. fruit', '  - apple', '  - pear', '    1. green', '1. bread', 'B'],
    '<p>A</p><ol><li>fruit<ul><li>apple</li><li>pear<ol><li>green</li></ol></li></ul></li><li>bread</li></ol><p>B</p>'],
  ['each run of items of a kind is a list of its own',
    ['1. a', '- b', '- c', '1. d'],
    '<ol><li>a</li></ol><ul><li>b</li><li>c</li></ul><ol><li>d</li></ol>'],
  ['within an item too, where the item goes on below it',
    ['- a', '  1. b', '  - c', '  1. d', '- e'],
    '<ul><li>a<ol><li>b</li></ol><ul><li>c</li></ul><ol><li>d</li></ol></li><li>e</li></ul>'],
  ['a way back over two levels ends both',
    ['- a', '  - b', '    - c', '1. d'],
    '<ul><li>a<ul><li>b<ul><li>c</li></ul></li></ul></li></ul><ol><li>d</li></ol>'],
])
  test(`the lists of a text are as its readers get them: ${what}`, () => {
    const editor = lists(written);
    assert.equal(editor.html, html);
    assert.deepEqual(editor.shown, written);
  });

for (const [what, written, shown] of [
  ['a level that is left out', ['1. a', '    1. b', '      1. c'], ['1. a', '  1. b', '    1. c']],
  ['a level under no item', ['A', '  - a', '    - b', 'B', '    - c'], ['A', '- a', '  - b', 'B', '- c']],
  // The others became items of the first (2026-12-31).
  ['a level under no item, of items that are equal', ['A', '  1. a', '  1. b', '    - c', '    - d', '  1. e'], ['A', '1. a', '1. b', '  - c', '  - d', '1. e']],
  ['a level that is left out, of items that are equal', ['1. a', '    1. b', '    1. c', '  1. d', '1. e'], ['1. a', '  1. b', '  1. c', '  1. d', '1. e']],
  ['the level of what is no list', ['  A quote', '- a'], ['A quote', '- a']],
  ['the boxes of a checklist', ['[] a', '  [x] b', '1. c'], ['- a', '  - b', '1. c']],
])
  test(`the editor takes away what no reader gets: ${what}`, () => {
    assert.deepEqual(lists(written).shown, shown, 'in the text it opens with');
    assert.deepEqual(lists(written, true).shown, shown, 'once it is typed');
  });

test('a Tab takes an item one level below the item above it, and leaves it there with the items within it', () => {
  const written = ['- a', '  - b', '- c', '  - d', '    - e'];
  assert.deepEqual(lists(written).tab('c'), ['- a', '  - b', '  - c', '  - d', '    - e']);
  assert.deepEqual(lists(written).tab('a'), written, 'the first item');
  assert.deepEqual(lists(written).tab('d'), written, 'the deepest it can be');
});

test('an item below the nine levels Quill has is put in the ninth', () => {
  const [[selector, atMost]] = lists([]).modules.clipboard.matchers;
  assert.equal(selector, 'li');
  assert.deepEqual(atMost(null, { ops: [{ insert: 'a' }, { insert: '\n', attributes: { indent: 8 } }, { insert: '\n', attributes: { indent: 11 } }] }).ops,
    [{ insert: 'a' }, { insert: '\n', attributes: { indent: 8 } }, { insert: '\n', attributes: { indent: 8 } }]);
});

test('a box works in a tab that refuses its storage', () => {
  const refuse = () => { throw new Error('refused'); };
  const page = load({ get: refuse, set: refuse, delete: refuse }), box = page.open('reply:1:7');
  box.type('A reply');
  page.send('reply:1:7', 'A reply')(true);
  assert.equal(box.text(), 'A reply');
});
