'use strict';
// node --test tests/browser-translation.test.cjs
const test = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');
const chrome = code => code.replace('/*codes*/{}', '{"zh-Hans":"zh","nb":"no"}')
  .replace('/*browser*/""', '"Chrome"').replace('/*engine*/""', '"chrome"');
const script = fs.readFileSync(path.join(__dirname, '../csharp/TinyHonyakuRouter/web/browser-translation.js'), 'utf8');

test('scan only probes, preparation creates one selected translator and refreshes shared directions', async () => {
  class Element {
    addEventListener() {}
    append() {}
    add(option) { this.value ??= option.value; }
    replaceChildren(first) { this.value = first?.value; }
  }
  const elements = {};
  const calls = [];
  const created = [];
  const ctx = vm.createContext({
    location: {hash: '#managed', pathname: '/chrome-translation'}, crypto: {randomUUID: () => 'worker'}, addEventListener() {},
    Option: class { constructor(_, value) { this.value = value; } },
    document: {getElementById: id => elements[id] ??= new Element(), createElement: () => new Element()},
    setTimeout, clearTimeout, AbortController, fetch: () => new Promise(() => {}),
    Translator: {
      async availability({sourceLanguage: s, targetLanguage: t}) {
        calls.push(s + '-' + t);
        if (s === 'no') throw Error();
        if (s === 'zh') return 'unavailable';
        if (s === 'zh-Hant' && created.length) return 'available';
        return 'downloadable';
      },
      async create({sourceLanguage: s, targetLanguage: t}) {
        created.push(s + '-' + t);
        return {destroy() {}};
      }
    }
  });
  const run = code => vm.runInContext(code, ctx);
  run(chrome(script).replace('/*sources*/[]', '["en","ja","zh-Hans","zh-Hant","nb"]'));
  await new Promise(resolve => setImmediate(resolve));
  assert.deepEqual(calls, ['en-ja','ja-en','zh-ja','zh-en','zh-Hant-ja','zh-Hant-en','no-ja','no-en']);
  assert.deepEqual(created, []);
  for (const [code, text] of [['zh-Hans', '非対応'], ['nb', '確認できません']]) {
    elements.source.value = code;
    run('changeSource()');
    assert.equal(elements.prepare.disabled, true);
    assert.ok(elements.state.textContent.includes(text));
    await run('prepare()');
  }
  elements.source.value = 'zh-Hant';
  run('changeSource()');
  assert.equal(elements.prepare.disabled, false);
  await run('prepare()');
  assert.deepEqual(created, ['zh-Hant-ja']);
  assert.deepEqual([...run('ready()')], ['zh-Hant-ja','zh-Hant-en']);
  assert.equal(elements.prepare.disabled, true);
});

test('Edge page passes its own language codes and polls its own address with its own header', async () => {
  class Element {
    addEventListener() {}
    append() {}
    add(option) { this.value ??= option.value; }
    replaceChildren(first) { this.value = first?.value; }
  }
  const elements = {};
  const calls = [];
  const polls = [];
  const ctx = vm.createContext({
    location: {hash: '#background', pathname: '/edge-translation'}, crypto: {randomUUID: () => 'worker'}, addEventListener() {},
    Option: class { constructor(_, value) { this.value = value; } },
    document: {getElementById: id => elements[id] ??= new Element(), createElement: () => new Element()},
    setTimeout, clearTimeout, AbortController,
    fetch: (url, init) => { polls.push([url, init.headers['X-TinyHonyakuRouter-Browser'], JSON.parse(init.body)]); return new Promise(() => {}); },
    Translator: {
      async availability({sourceLanguage: s, targetLanguage: t}) { calls.push(s + '-' + t); return s === 'sw' ? 'available' : 'downloadable'; },
    }
  });
  vm.runInContext(script.replace('/*sources*/[]', '["en","ja","zh-Hans","nb","sw"]').replace('/*codes*/{}', '{}')
    .replace('/*browser*/""', '"Edge"').replace('/*engine*/""', '"edge"'), ctx);
  await new Promise(resolve => setImmediate(resolve));
  assert.ok(calls.includes('zh-Hans-ja') && calls.includes('nb-en'), 'Edge receives Router codes unchanged');
  assert.deepEqual(polls[0].slice(0, 2), ['/edge-translation/poll', 'edge']);
  assert.deepEqual(polls[0][2].pairs, ['sw-ja', 'sw-en']);
  assert.equal(polls[0][2].background, true);
  assert.equal(polls[0][2].acquisition, null);
  const run = code => vm.runInContext(code, ctx);
  const created = [];
  ctx.Translator.create = async ({sourceLanguage, targetLanguage, signal, monitor}) => {
    created.push([sourceLanguage, targetLanguage]);
    monitor({addEventListener: (_, report) => report({loaded: 0.42})});
    await new Promise((_, reject) => signal.addEventListener('abort', () => reject(signal.reason)));
  };
  run("acquireModel('en','ja','first')");
  assert.equal(run('acquisition.percent'), 42);
  assert.throws(() => run("acquireModel('ja','en','duplicate')"));
  run('activeDownload.abort()');
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(run('acquisition.state'), 'Aborted');
  assert.deepEqual(created, [['en','ja']]);
  ctx.Translator.create = async () => { throw {name: 'NotSupportedError'}; };
  run("acquireModel('en','ja','retry')");
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(run('acquisition.state'), 'NotSupportedError');
  assert.equal(run('acquisition.token'), 'retry');
  assert.equal(run('acquisition.percent'), undefined);
});

function runJob(engineName, text) {
  class Element {
    addEventListener() {}
    append() {}
    add(option) { this.value ??= option.value; }
    replaceChildren(first) { this.value = first?.value; }
  }
  const elements = {};
  const translated = [];
  const keepalives = [];
  const keepaliveBodies = [];
  let answered;
  let jobSent = false;
  const ctx = vm.createContext({
    location: {hash: '#background', pathname: '/' + engineName + '-translation'}, crypto: {randomUUID: () => 'worker'}, addEventListener() {},
    Option: class { constructor(_, value) { this.value = value; } },
    document: {getElementById: id => elements[id] ??= new Element(), createElement: () => new Element()},
    setTimeout, clearTimeout, AbortController,
    setInterval: (callback, ms) => { keepalives.push(ms); callback(); return 1; }, clearInterval() {},
    fetch: async (url, init) => {
      const body = JSON.parse(init.body);
      if (body.keepalive) { keepaliveBodies.push(body); return {ok: true, json: async () => ({})}; }
      if (body.job) { answered = body; return new Promise(() => {}); }
      if (jobSent) return new Promise(() => {});
      jobSent = true;
      return {ok: true, status: 200, json: async () => ({id: 'j1', source: 'en', target: 'ja', text})};
    },
    Translator: {
      async availability() { return 'available'; },
      async create() { return {translate: async t => { translated.push(t); return '<' + t + '>'; }, destroy() {}}; }
    }
  });
  const code = script.replace('/*sources*/[]', '["en"]').replace('/*codes*/{}', '{}')
    .replace('/*browser*/""', JSON.stringify(engineName)).replace('/*engine*/""', JSON.stringify(engineName));
  vm.runInContext(code, ctx);
  return (async () => {
    for (let i = 0; i < 50 && !answered; i++) await new Promise(resolve => setImmediate(resolve));
    return {translated, answered, keepalives, keepaliveBodies};
  })();
}

test('Chrome translates a job line by line and keeps line breaks, blank lines and surrounding spaces', async () => {
  const {translated, answered, keepalives, keepaliveBodies} = await runJob('chrome', 'first line\nsecond\r\n\n  \n  - third  ');
  assert.deepEqual(translated, ['first line', 'second', '- third']);
  assert.equal(answered.answer, '<first line>\n<second>\r\n\n  \n  <- third>  ');
  assert.deepEqual(keepalives, [2000]);
  // the keepalive reports the same state as a poll, never an answer
  assert.equal(keepaliveBodies.length, 1);
  assert.equal(keepaliveBodies[0].worker, 'worker');
  assert.ok('acquisition' in keepaliveBodies[0] && 'recordSetup' in keepaliveBodies[0]);
  assert.ok(!('job' in keepaliveBodies[0]) && !('answer' in keepaliveBodies[0]));
});

test('Edge translates a job in one call', async () => {
  const {translated, answered} = await runJob('edge', 'first\nsecond');
  assert.deepEqual(translated, ['first\nsecond']);
  assert.equal(answered.answer, '<first\nsecond>');
});
