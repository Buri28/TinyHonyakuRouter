'use strict';
const statusLine = document.getElementById('status');
const worker = crypto.randomUUID().replaceAll('-', '');
const sources = /*sources*/[];
const codes = /*codes*/{};
const browser = /*browser*/"";
const engine = /*engine*/"";
const pollPath = location.pathname + '/poll';
const states = new Map();
const source = document.getElementById('source');
const target = document.getElementById('target');
const state = document.getElementById('state');
const refresh = document.getElementById('refresh');
const names = new Intl.DisplayNames(['ja'], {type: 'language'});
const label = code => names.of(code) + ' (' + code + ')';
const labels = {available: '取得済み・利用可能', downloadable: '未取得', downloading: '取得中',
  unavailable: '非対応・この環境では利用不可', unknown: '確認できません'};
const targets = code => ['ja', 'en'].filter(t => t !== code);
const options = (s, t) => ({sourceLanguage: codes[s] || s, targetLanguage: t});
const key = () => source.value + '-' + target.value;
const ready = () => [...states].filter(([, value]) => value === 'available').map(([pair]) => pair);
const background = location.hash === '#background';
const managed = background || location.hash === '#managed';
const button = document.getElementById('prepare');
const headers = { 'Content-Type': 'application/json', 'X-TinyHonyakuRouter-Browser': engine };
addEventListener('pagehide', () => {
  if (running) fetch(pollPath, {
    method: 'POST', headers, keepalive: true, body: JSON.stringify({worker, disconnect: true})
  }).catch(() => {});
});
addEventListener('pageshow', event => { if (event.persisted) location.reload(); });
let acquisition = null, activeDownload = null;
// Called via the private DevTools pipe after approval in the client.
function acquireModel(s, t, token) {
  if (!background || preparing || !states.has(s + '-' + t)) throw Error('Not ready');
  void downloadApproved(s, t, token);
}
async function downloadApproved(s, t, token) {
  acquisition = {token, state: 'starting'};
  lock(true);
  const controller = activeDownload = new AbortController();
  const timeout = setTimeout(() => controller.abort(), 180000);
  try {
    if (!globalThis.Translator) throw Error('Translator API unavailable');
    const model = await Translator.create({...options(s, t), signal: controller.signal, monitor(m) {
      m.addEventListener('downloadprogress', e => {
        if (e.loaded > 0 && e.loaded < 1) acquisition.percent = Math.min(99, Math.round(e.loaded * 100));
      });
    }});
    model.destroy();
    acquisition.state = 'ready';
  } catch (error) {
    acquisition.state = controller.signal.aborted ? 'Aborted' : error.name;
  } finally {
    activeDownload = null;
    clearTimeout(timeout);
    lock(false);
    await scan();
  }
}
// Chrome joins lines into one sentence and can drop the lines after a long one,
// so it translates each line and keeps the line breaks and the spaces around each line.
async function translateText(model, text) {
  if (engine !== 'chrome') return model.translate(text);
  const parts = text.split(/(\r?\n)/);
  for (let i = 0; i < parts.length; i += 2) {
    const [, before, body, after] = /^(\s*)([\s\S]*?)(\s*)$/.exec(parts[i]);
    if (body) parts[i] = before + await model.translate(body) + after;
  }
  return parts.join('');
}
const pollBody = () => ({ worker, pairs: ready(), preparing,
  unavailable: [...states].filter(([, v]) => v === "unavailable").map(([k]) => k),
  recordSetup: managed && !background, acquisition, background });
let running = false;
let preparing = false;
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
async function poll() {
  running = true;
  let result = {};
  while (true) {
    try {
      const response = await fetch(pollPath, {
        method: 'POST',
        headers,
        body: JSON.stringify({ ...pollBody(), ...result }),
        cache: 'no-store'
      });
      if (response.status === 400 && (result.answer || result.error)) {
        result = {job: result.job};
        continue;
      }
      if (!response.ok) throw Error('TinyHonyakuRouter の応答: ' + response.status);
      const job = await response.json();
      if (background && job.abort && job.abort === acquisition?.token) activeDownload?.abort();
      if (background && job.close) {
        window.close();
        return;
      }
      result = {};
      if (job.busy && !preparing) statusLine.textContent = '別の' + browser + 'のタブが接続中です。';
      else if (!preparing && ready().length) statusLine.textContent = managed ? '接続しました。取得済みの方向はこの画面を閉じても翻訳できます。' : '接続しました。翻訳中はこのタブを開いておいてください。';
      if (job.setup && !preparing) {
        source.value = job.setup[0];
        changeSource();
        target.value = job.setup[1];
        show();
        button.focus();
      }
      if (job.id) {
        result = {job: job.id};
        // Keep the worker alive while a long job runs (TinyHonyakuRouter drops it after 5 s without a poll).
        // A keepalive poll never takes a job or a setup request; it only reports the state and passes on an abort.
        const keepalive = setInterval(() => fetch(pollPath, {
          method: 'POST', headers, cache: 'no-store', body: JSON.stringify({ ...pollBody(), keepalive: true })
        }).then(r => r.ok ? r.json() : {}).then(reply => {
          if (background && reply.abort && reply.abort === acquisition?.token) activeDownload?.abort();
        }).catch(() => {}), 2000);
        try {
          const pair = job.source + '-' + job.target;
          const opts = options(job.source, job.target);
          const now = await Translator.availability(opts);
          if (states.get(pair) === 'available' && now === 'available') {
            // Installing another language pack can invalidate existing sessions.
            const model = await Translator.create(opts);
            try { result.answer = await translateText(model, job.text); }
            finally { model.destroy(); }
          } else {
            result.error = 'this direction is ' + now;
            void scan();
          }
        } catch (e) {
          result.error = String(e && e.name ? e.name + ': ' + e.message : e).slice(0, 300);
          void scan();
        } finally { clearInterval(keepalive); }
        continue;
      }
    } catch {
      if (!preparing) statusLine.textContent = 'TinyHonyakuRouter と接続できません。起動中か確認してください。';
    }
    await wait(750);
  }
}
function show() {
  const value = states.get(key());
  state.textContent = labels[value] || '利用状況を確認中…';
  button.disabled = preparing || value !== 'downloadable';
}
function changeSource() {
  const previous = target.value;
  const choices = targets(source.value);
  target.replaceChildren(...choices.map(t => new Option(label(t), t)));
  if (choices.includes(previous)) target.value = previous;
  show();
}
function lock(value) {
  preparing = source.disabled = target.disabled = refresh.disabled = value;
  button.disabled = true;
}
let retry;
async function scan() {
  if (preparing) return;
  clearTimeout(retry);
  lock(true);
  const list = document.getElementById('list');
  list.replaceChildren();
  try {
    for (const s of sources) {
      for (const t of targets(s)) {
        const pair = s + '-' + t;
        let value = 'unavailable';
        if (globalThis.Translator) {
          try { value = await Translator.availability(options(s, t)); }
          catch { value = 'unknown'; }
        }
        states.set(pair, value);
        const row = document.createElement('li');
        row.textContent = label(s) + ' → ' + label(t) + '　' + (labels[value] || labels.unknown);
        list.append(row);
      }
    }
    statusLine.textContent = !globalThis.Translator ? 'この ' + browser + ' では内蔵翻訳（Translator API）を利用できません。' + browser + ' を最新バージョンに更新してください。管理者のポリシーで無効になっている場合もあります。'
      : ready().length ? '接続中…' : [...states.values()].includes('downloadable')
        ? '未取得のモデルは「取得」を押すとダウンロードできます。' : '利用可能な方向はありません。';
    if ([...states.values()].includes('downloading')) retry = setTimeout(scan, 3000);
  } finally {
    lock(false);
    show();
    if (!running) void poll();
  }
}
async function prepare() {
  if (preparing || states.get(key()) !== 'downloadable') return;
  lock(true);
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), 120000);
  let error;
  try {
    const opts = options(source.value, target.value);
    if (await Translator.availability(opts) === 'downloadable') {
      statusLine.textContent = '';
      state.textContent = '取得中…';
      const model = await Translator.create({...opts, signal: controller.signal, monitor(monitor) {
        monitor.addEventListener('downloadprogress', e => {
          state.textContent = '取得中… ' + Math.round(e.loaded * 100) + '%';
        });
      }});
      model.destroy();
    }
  } catch (e) {
    error = controller.signal.aborted ? '取得がタイムアウトしました。' : '取得できませんでした。' + e.message;
  } finally {
    clearTimeout(timer);
    lock(false);
    await scan();
    if (error) state.textContent += '　' + error;
  }
}
for (const code of sources) source.add(new Option(label(code), code));
source.addEventListener('change', changeSource);
target.addEventListener('change', show);
button.addEventListener('click', prepare);
refresh.addEventListener('click', scan);
changeSource();
void scan();
