'use strict';
// C# から受けた依頼を translator-worker.js（ブラウザ用の WebWorker）へ渡す。
// もとの Node.js 版（bergamot.cjs）と同じ呼び方（initialize({}) → loadTranslationModel → translate）にする。
// モデルは翻訳方向（from・to）ごとに読み込み、C# が返す https://<host>/<名前>（host は model.thr/<読み込みごとの名前>）から読む。
// 言語の判定（detect）は CLD2（cld2.js・cld2.wasm）を、最初に頼まれたときにこのページへ読み込んで使う。
// 改行（\r\n・\r）は C# 側で \n にそろえてから渡す。
const worker = new Worker('translator-worker.js');
const pending = new Map();
let nextId = 1;
let initialized = null;
let cld2 = null;
worker.addEventListener('message', ({data: {id, result, error}}) => {
    const call = pending.get(id);
    pending.delete(id);
    if (!call) return;
    if (error) call.reject(new Error(error.message)); else call.resolve(result);
});
worker.addEventListener('error', event => reply(0, {error: 'worker: ' + event.message}));
function call(name, args, transfer = []) {
    return new Promise((resolve, reject) => {
        const id = nextId++;
        pending.set(id, {resolve, reject});
        worker.postMessage({id, name, args}, transfer);
    });
}
// files の順は model, shortlist, vocab...（C# の BergamotLoad.Files と同じ）。同じ方向を読み直すときは先に解放する。
async function load({from, to, host, files}) {
    if (!initialized) initialized = call('initialize', [{}]);
    await initialized;
    const [model, shortlist, ...vocabs] = await Promise.all(files.map(async name => {
        const response = await fetch('https://' + host + '/' + encodeURIComponent(name));
        if (!response.ok) throw new Error(name + ': HTTP ' + response.status);
        return response.arrayBuffer();
    }));
    await call('freeTranslationModel', [{from, to}]);
    // コピーせずに worker へ移す（ページ側に 50 MB の複製を残さない）。
    await call('loadTranslationModel', [{from, to}, {model, shortlist, vocabs}], [model, shortlist, ...vocabs]);
}
async function free({from, to}) {
    if (initialized) await call('freeTranslationModel', [{from, to}]);
}
async function translate({from, to, text}) {
    const [result] = await call('translate', [{models: [{from, to}],
                                              texts: [{text, html: false, qualityScores: false}]}]);
    return result.target.text;
}
function loadCld2() {
    if (!cld2) {
        cld2 = new Promise((resolve, reject) => {
            const script = document.createElement('script');
            script.src = 'cld2.js';
            script.onload = resolve;
            script.onerror = () => reject(new Error('cld2.js could not be loaded'));
            document.head.appendChild(script);
        }).then(() => loadCLD2({}));
        cld2.catch(() => { cld2 = null; });
    }
    return cld2;
}
// CLD2 の結果：最も確からしい言語、信頼できるか（isReliable）、上位3つの言語と割合（%）。
async function detect(text) {
    const module = await loadCld2();
    const info = module.LanguageInfo.prototype.detectLanguage(text, true);
    try {
        const languages = [];
        for (let i = 0; i < 3; i++) {
            const guess = info.get_languages(i);
            languages.push({code: guess.getLanguageCode(), percent: guess.getPercent()});
        }
        return {language: info.getLanguageCode(), reliable: info.getIsReliable(), languages};
    } finally {
        module.destroy(info);
    }
}
function reply(id, body) {
    chrome.webview.postMessage(Object.assign({id}, body));
}
chrome.webview.addEventListener('message', async ({data}) => {
    const {id, op} = data;
    try {
        if (op === 'load') { await load(data); reply(id, {ok: true}); }
        else if (op === 'free') { await free(data); reply(id, {ok: true}); }
        else if (op === 'translate') reply(id, {translation: await translate(data)});
        else if (op === 'detect') reply(id, {detection: await detect(data.text)});
        else throw new Error('unknown op ' + op);
    } catch (error) {
        reply(id, {error: String(error && error.message || error)});
    }
});
reply(0, {ready: true});
