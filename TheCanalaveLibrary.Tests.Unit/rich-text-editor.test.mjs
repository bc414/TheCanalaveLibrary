// What rich-text-editor.js makes of an address typed in an editor's link box, on a stand-in for Quill.
// HtmlSanitizationServiceTests runs this file.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const script = readFileSync(new URL('../TheCanalaveLibrary.SharedUI/wwwroot/js/rich-text-editor.js', import.meta.url), 'utf8');

/** What Quill's own save, which makes the link, finds in the box. */
function linked(typed) {
  let address;
  const tooltip = {
    textbox: { value: typed },
    save() {
      address = this.textbox.value;
    },
  };
  const QuillFunctions = { createQuill: (box) => (box.__quill = { root: {}, theme: { tooltip } }) };
  runInNewContext(script, { window: {}, QuillFunctions });
  QuillFunctions.createQuill({});
  tooltip.save();
  return address;
}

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
