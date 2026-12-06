import { readFile } from 'node:fs/promises';
import vm from 'node:vm';
import assert from 'node:assert/strict';

const source = await readFile(new URL('../automation/player.js', import.meta.url), 'utf8');
async function choose(labels, action = 'quality') {
  let clicked;
  const visible = { getClientRects: () => [1], checkVisibility: () => true };
  const items = labels.map(label => ({ ...visible, textContent: label, matches: () => false, click: () => { clicked = label; } }));
  const video = { ...visible, videoWidth: 640, videoHeight: 360, clientWidth: 640, clientHeight: 360 };
  const control = { ...visible, click() {} };
  const document = {
    querySelectorAll: selector => selector === 'video' ? [video] : items,
    querySelector: selector => selector === '.bpx-player-ctrl-quality' ? control : null
  };
  const execute = vm.runInNewContext(`(${source})`, { document, location: { pathname: '/video/test' }, setTimeout });
  const result = await execute({ action, site: 'bili' });
  return { clicked, target: result?.target };
}

assert.equal((await choose(['1080P 高清 登录即享', '360P 流畅', '自动(360P 流畅)'])).clicked, '自动(360P 流畅)', 'locked 1080p must fall back without opening login');
assert.equal((await choose(['1080P 高码率 大会员', '1080P 高清', '720P', '自动'])).clicked, '1080P 高清', 'prefer standard 1080p');
assert.equal((await choose(['720P', '480P', '自动'])).target, 720, 'lower maximum uses highest available');
assert.equal((await choose(['1080P 高清', '自动'], 'quality-auto')).clicked, '自动', 'failed switch can explicitly use automatic quality');
assert.equal((await choose([])).target, 0, 'unknown menu does not throw');
console.log('PASS locked quality, standard 1080p, lower maximum, automatic fallback, unknown menu');
