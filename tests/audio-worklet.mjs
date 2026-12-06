import { readFile } from 'node:fs/promises';
import vm from 'node:vm';
import assert from 'node:assert/strict';
let Processor;
const packets = [];
vm.runInNewContext(await readFile(new URL('../automation/audio-worklet.js', import.meta.url), 'utf8'), {
  AudioWorkletProcessor: class { port = { postMessage: data => packets.push(data) }; },
  registerProcessor: (name, type) => { Processor = type; }
});
const node = new Processor();
const output = [new Float32Array(128), new Float32Array(128)];
for (let i = 0; i < 16; i++) node.process([[new Float32Array(128).fill(.5)]], [output]);
assert.equal(packets.length, 1);
assert.equal(packets[0].samples.length, 4096);
assert.equal(packets[0].samples[0], 16384);
assert.equal(packets[0].samples[1], 16384, 'mono must be duplicated to stereo');
assert.equal(packets[0].hasInput, true);
assert(output.every(channel => channel.every(value => value === 0)), 'browser output must stay silent to avoid duplicate audio');
for (let i = 0; i < 16; i++) node.process([[new Float32Array(128).fill(2), new Float32Array(128).fill(-2)]], [output]);
assert.equal(packets[1].samples[0], 32767);
assert.equal(packets[1].samples[1], -32768);
for (let i = 0; i < 16; i++) node.process([], [output]);
assert(packets[2].samples.every(value => value === 0), 'paused input must not replay stale samples');
assert.equal(packets[2].hasInput, false, 'transport silence cannot prove an audio source is connected');
console.log('PASS stereo PCM, mono, clipping, browser silence and paused input');
