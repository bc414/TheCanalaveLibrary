// What rich-text-editor.js makes of an address typed in an editor's link box, what the page hears of the text, and when a
// text that is kept under a name is in its box again, on stand-ins for Quill and the tab.
// HtmlSanitizationServiceTests runs this file.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const script = readFileSync(new URL('../TheCanalaveLibrary.SharedUI/wwwroot/js/rich-text-editor.js', import.meta.url), 'utf8');

/** Makes an editor in the box. */
function edit(box, tooltip = { textbox: {} }) {
  const on = (event, listener) => (box.fire = { [event]: listener });
  const page = { Event, Quill: function () { return { root: {}, theme: { tooltip }, on }; } };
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
  root = { innerHTML: markup('') };
  text = '';
  on(_, listener) { this.listeners.push(listener); }
  getText() { return `${this.text}\n`; }
  getLength() { return this.text.length + 1; }
  setContents(text) {
    this.text = text;
    this.root.innerHTML = markup(text);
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

test('a box works in a tab that refuses its storage', () => {
  const refuse = () => { throw new Error('refused'); };
  const page = load({ get: refuse, set: refuse, delete: refuse }), box = page.open('reply:1:7');
  box.type('A reply');
  page.send('reply:1:7', 'A reply')(true);
  assert.equal(box.text(), 'A reply');
});
