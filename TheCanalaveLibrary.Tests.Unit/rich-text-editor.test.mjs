// What rich-text-editor.js makes of an address typed in an editor's link box, what the page hears of the text, and when a
// text that is kept under a name is in its box again, on stand-ins for Quill and the tab.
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
  const page = {
    Event,
    Quill: class extends Editor { static find = (box) => box.__quill; },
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
    open(name, closest) {
      const box = { dispatchEvent() { } }, host = { children: [{}, box], querySelector: () => box, closest };
      const start = () => canalaveEditor.start(host, '', 'id', name);
      return { mayBeSent: start(), keptAs: box.__quill.keptAs, start, type: (text) => box.__quill.setContents(text), text: () => box.__quill.text, empty: () => canalaveEditor.loadHtml(host, '') };
    },
    send(name, text) {
      canalaveEditor.sending(name, markup(text));
      return (sent) => canalaveEditor.answered(name, markup(text), sent);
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
    if (stays) box.empty();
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
      assert.equal(box.start(), true, 'made again');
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

// A reply pressed as another conversation was opened was never sent, and nobody was told (2026-12-30).
test('the text of an editor that has left is handed over where the press that sends it was not heard, until it is let go', () => {
  const send = {}, archive = {}, fields = { parentElement: { contains: (button) => button === send } };
  const page = load(new Map()), box = page.open(null, () => fields);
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
