import { readFile } from 'node:fs/promises';
import vm from 'node:vm';
import assert from 'node:assert/strict';

const source = await readFile(new URL('../automation/player.js', import.meta.url), 'utf8');
const visible = { getClientRects: () => [1], checkVisibility: () => true };
const viewport = { left: 0, top: 0, right: 1920, bottom: 1080, width: 1920, height: 1080 };
const video = { ...visible, videoWidth: 1920, videoHeight: 1080, clientWidth: 1920, clientHeight: 1000,
  getBoundingClientRect: () => ({ ...viewport, top: 80, height: 1000 }), closest: () => host };
const host = { contains: element => element === video, getBoundingClientRect: () => viewport,
  requestFullscreen: async () => { document.fullscreenElement = host; } };
let clicked;
const document = { fullscreenElement: null, documentElement: { hasAttribute: () => false },
  querySelectorAll: selector => selector === 'video' ? [video] : [],
  querySelector: selector => ({ ...visible, click: () => { clicked = selector; } }) };
const execute = vm.runInNewContext(`(${source})`, { document, location: { pathname: '/video/test' },
  innerWidth: 1920, innerHeight: 1080, setTimeout });
assert.equal((await execute({ action: 'state', site: 'bili' })).fills, false, '90% video with site header must not pass fullscreen');
await execute({ action: 'fill', site: 'bili' });
assert.equal(clicked, '.bpx-player-ctrl-full', 'use playback fullscreen, not web fullscreen');
await execute({ action: 'fullscreen', site: 'bili' });
assert.equal((await execute({ action: 'state', site: 'bili' })).fills, true, 'native fullscreen containing video accepts aspect ratio bars');
document.fullscreenElement = { contains: () => false, getBoundingClientRect: () => viewport };
assert.equal((await execute({ action: 'state', site: 'bili' })).fills, false, 'unrelated fullscreen element must not pass');
document.fullscreenElement = null;
await execute({ action: 'fill', site: 'tencent' });
assert.equal(clicked, '.txp_btn_fullscreen', 'Tencent must also use playback fullscreen');
console.log('PASS rejects window/web fullscreen, real fullscreen, wrong element, Bili and Tencent controls');
