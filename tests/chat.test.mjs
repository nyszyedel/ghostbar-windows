// Tests the parts of the chat page that need no browser. Run: node --test tests/chat.test.mjs
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';

const page = readFileSync(new URL('../Resources/chat.html', import.meta.url), 'utf8').replace(/\r\n/g, '\n');
const start = page.indexOf('// ── Markdown');
const end = page.indexOf('// ── Copy icon SVGs');
const { renderMarkdown, pickModel } = new Function(
  page.slice(start, end) + '; return { renderMarkdown, pickModel };')();
const recentMessages = new Function(
  page.match(/const CTX_WINDOW.*/)[0] + page.match(/function recentMessages[\s\S]*?\n}/)[0] + '; return recentMessages;')();

test('formats text', () => {
  assert.equal(renderMarkdown('a **b** *c* ~~d~~'), 'a <strong>b</strong> <em>c</em> <del>d</del><br>');
  assert.equal(renderMarkdown('#### Title'), '<h3>Title</h3>');
  assert.equal(renderMarkdown('2 * 3 * 4'), '2 * 3 * 4<br>');
});

test('leaves code alone', () => {
  assert.equal(renderMarkdown('`a*b*c` and `**x**`'), '<code>a*b*c</code> and <code>**x**</code><br>');
  assert.equal(renderMarkdown('```c++\nint* a; // **b**\n```'), '<pre><code>int* a; // **b**</code></pre>');
  assert.equal(renderMarkdown('```\n# no title\n\n- no list\n```'), '<pre><code># no title\n\n- no list</code></pre>');
});

test('shows code of an answer that was stopped', () => {
  assert.equal(renderMarkdown('```js\nlet a = 1;\nlet b'), '<pre><code>let a = 1;\nlet b</code></pre>');
});

test('escapes HTML everywhere', () => {
  const attack = '<img src=x onerror=alert(1)>';
  for (const text of [attack, '`' + attack + '`', '# ' + attack, '- ' + attack, '> ' + attack, '```\n' + attack + '\n```',
    '| a |b|\n|---|---|\n|' + attack + '|x|', '[' + attack + '](https://example.com)']) {
    assert.ok(!renderMarkdown(text).includes('<img'), text);
  }
  assert.ok(!renderMarkdown('[a](https://e.com/"onclick="alert(1))').includes('"onclick'));
});

test('links only to websites', () => {
  assert.equal(renderMarkdown('[docs](https://example.com/a*b*c)'),
    '<a href="https://example.com/a*b*c" title="https://example.com/a*b*c" target="_blank">docs</a><br>');
  assert.match(renderMarkdown('see https://example.com/x.'), /href="https:\/\/example\.com\/x".*<\/a>\.<br>$/);
  assert.ok(!renderMarkdown('[a](javascript:alert(1)) [b](file:///c:/x)').includes('<a'));
});

test('keeps lists together', () => {
  assert.equal(renderMarkdown('- a\n  - b\n  - c\n- d'), '<ul><li>a<ul><li>b</li><li>c</li></ul></li><li>d</li></ul>');
  assert.equal(renderMarkdown('1. a\n\n2. b'), '<ol start="1"><li>a</li><li>b</li></ol>');
  assert.equal(renderMarkdown('- a\n  more'), '<ul><li>a<br>more</li></ul>');
});

test('goes on counting after a code block', () => {
  assert.match(renderMarkdown('1. a\n```\nx\n```\n2. b'), /<ol start="2"><li>b<\/li><\/ol>$/);
});

test('shows tables and quotes', () => {
  assert.equal(renderMarkdown('| a | b |\n|---|:-:|\n| 1 | **2** |\nend'),
    '<table><tr><th>a</th><th>b</th></tr><tr><td>1</td><td><strong>2</strong></td></tr></table>end<br>');
  assert.equal(renderMarkdown('> a\n> b'), '<blockquote>a<br>b</blockquote>');
});

test('picks the saved model, not another size of it', () => {
  assert.equal(pickModel(['llama3:8b', 'llama3:70b'], 'llama3:70b'), 'llama3:70b');
  assert.equal(pickModel(['llama3:8b', 'qwen:7b'], 'llama3:70b'), 'llama3:8b');
  assert.equal(pickModel(['gpt-4o-mini', 'gpt-4o'], 'gpt-4'), undefined);
  assert.equal(pickModel(['a'], ''), undefined);
});

test('sends recent messages starting with a question', () => {
  const all = Array.from({ length: 25 }, (_, i) => ({ role: i % 2 ? 'assistant' : 'user', content: String(i) }));
  const recent = recentMessages(all);
  assert.equal(recent[0].role, 'user');
  assert.equal(recent.at(-1).content, '24');
  assert.equal(recent.length, 19);
  assert.deepEqual(recentMessages(all.slice(0, 3)), all.slice(0, 3));
});
