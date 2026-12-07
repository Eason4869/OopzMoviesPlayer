import { readFile } from 'node:fs/promises';
import vm from 'node:vm';
import assert from 'node:assert/strict';

const source = await readFile(new URL('../automation/player.js', import.meta.url), 'utf8');
const bili = 'https://www.bilibili.com/bangumi/play/';
function player(href, { site = 'bili', episodes, controls = [], editions = [], tracks = [] } = {}) {
  const video = { videoWidth: 1920, audioTracks: tracks, getClientRects: () => [1], checkVisibility: () => true };
  const document = {
    querySelectorAll: selector => selector === 'video' ? [video] : selector.includes('episode-item-rect') ? controls :
      selector.includes('video-list__container') ? editions : []
  };
  const page = new URL(href);
  const context = { document, location: { href: page.href, pathname: page.pathname }, URL, URLSearchParams, AbortSignal,
    fetch: async () => ({ ok: true, json: async () => ({ code: 0, result: { episodes } }) }) };
  const run = vm.runInNewContext('(' + source + ')', context);
  return inputs => run({ action: 'media-choice', site, ...inputs });
}

const episodes = [
  { id: 467543, title: '37' },
  { id: 400, title: '38', show_title: '第38话 预告' },
  { id: 467544, title: '38', show_title: '第38话 魔道争锋17' },
  { id: 401, title: '38', show_title: '第38话 中文版' },
  { id: 467545, title: '39' }
];
let choose = player(bili + 'ss28747', { episodes });
assert.equal((await choose({ episode: 38 })).url, bili + 'ep467544');
assert.equal(await choose({ episode: 40 }), null, 'missing episode does not fall back to episode one');
choose = player(bili + 'ep467544', { episodes });
assert.equal((await choose({ next: true })).url, bili + 'ep467545');
assert.equal(await player(bili + 'ep467545', { episodes })({ next: true }), null, 'last episode cannot switch to another programme');

const versions = [{ id: 100, title: '中文版' }, { id: 101, title: '原声版' }];
assert.equal((await player(bili + 'ep100', { episodes: versions })({ original: true })).url, bili + 'ep101');
assert.equal(await player(bili + 'ep100', { episodes: [versions[0]] })({ original: true }), null);

const tencent = 'https://v.qq.com/x/cover/series123/';
const controls = [
  { href: tencent + 'video37.html', textContent: '37' },
  { href: tencent + 'video38.html', textContent: '38' },
  { href: 'https://v.qq.com/x/cover/other/video39.html', textContent: '39' }
];
choose = player(tencent + 'video37.html', { site: 'tencent', controls });
assert.equal((await choose({ episode: 38 })).url, tencent + 'video38.html');
assert.equal((await choose({ next: true })).url, tencent + 'video38.html');
assert.equal(await player(tencent + 'video38.html', { site: 'tencent', controls })({ next: true }), null);
const edition = (title, vid, cid = '96sxjj429lictza') => ({
  getAttribute: () => 'cid=' + cid + '&vid=' + vid,
  querySelector: () => ({ getAttribute: () => title })
});
const mandarinSpider = 'https://v.qq.com/x/cover/96sxjj429lictza/v0032ebahef.html';
const spiderEditions = [
  edition('蜘蛛侠：英雄远征(普通话版)', 'v0032ebahef'),
  edition('蜘蛛侠：英雄远征(原声版)', 's0032ab6wjm', 'unrelated'),
  edition('蜘蛛侠：英雄远征(原声版)', 's0032ab6wjm')
];
choose = player(mandarinSpider, { site: 'tencent', editions: spiderEditions });
assert.equal((await choose({ original: true })).url, 'https://v.qq.com/x/cover/96sxjj429lictza/s0032ab6wjm.html');
console.log('PASS exact Bilibili and Tencent episodes, next within the series, original edition');
