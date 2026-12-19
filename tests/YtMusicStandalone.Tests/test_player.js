// Offline fixture for the shipped playback page; no browser or service access.
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const handlers = new Map(), audio = [], messages = [];
class Audio {
  constructor() { this.paused = true; this.readyState = 4; this.duration = 200; this.currentTime = 0; this.events = {}; audio.push(this); }
  addEventListener(name, callback) { this.events[name] = callback; }
  play() { this.paused = false; return Promise.resolve(); }
  pause() { this.paused = true; this.events.pause?.(); }
  removeAttribute(name) { delete this[name]; }
  load() { }
}
const html = fs.readFileSync(path.resolve(__dirname, '../../samples/YtMusicWidget/web/player.html'), 'utf8');
const script = html.match(/<script>([\s\S]*?)<\/script>/)[1];
vm.runInNewContext(script, { Audio, navigator: {}, window: { addEventListener() {} },
  chrome: { webview: { addEventListener() {}, postMessage: value => messages.push(value) } },
  WidgetRailWebSession: { handle: (method, handler) => handlers.set(method, handler) } });
const call = (method, parameters) => handlers.get(method)(parameters);
const load = generation => call('load', { generation, trackId: 'song' + generation, volume: .5, url: 'http://127.0.0.1/fixture' });
load(1);
call('stop', { generation: 2 });
assert.equal(audio[0].paused, true);
load(1);
assert.equal(audio.length, 1, 'An old resolve must not restart a removed track');
load(3);
assert.equal(call('pause', {expectedGeneration:1}).applied, false);
assert.equal(audio[1].paused, false);
assert.equal(call('pause', {expectedGeneration:3}).applied, true);
assert.equal(call('pause', {expectedGeneration:3}).applied, false);
assert.equal(call('play', {expectedGeneration:3}).applied, true);
assert.equal(call('volume', {expectedGeneration:1, value:.9, muted:true}).applied, false);
assert.equal(audio[1].volume, .5);
assert.equal(call('volume', {expectedGeneration:3, muted:true}).applied, true);
assert.equal(messages.at(-1).state.muted, true);
assert.equal(call('volume', {expectedGeneration:3, value:.32}).applied, true);
assert.equal(audio[1].volume, .32);
assert.equal(audio[1].muted, true);
assert.equal(call('volume', {expectedGeneration:3, muted:false}).applied, true);
assert.equal(messages.at(-1).state.muted, false);
assert.equal(messages.at(-1).state.volume, .32);
console.log('PASS published gain and mute affect only the requested generation');
call('stop', { generation: 2 });
assert.equal(audio[1].paused, false, 'A delayed stop must not silence the newer selection');
audio[0].events.ended();
assert.equal(messages.filter(message => message.event === 'ended').length, 0, 'Retired audio must not advance the queue');
call('stop', { generation: 4 });
assert.equal(audio[1].paused, true);
assert.equal(messages.at(-1).state.playing, false);
console.log('PASS player removal generations, late load/stop and retired events');
const resume = (generation, position) => {
  call('load', {generation, position, trackId:'resume', volume:.5, url:'http://127.0.0.1/fixture'});
  return audio.at(-1);
};
const retired = resume(5, 10);
const current = resume(6, 42.5);
retired.events.loadedmetadata();
assert.equal(retired.currentTime, 0);
current.events.loadedmetadata();
assert.equal(current.currentTime, 42.5);
const shorter = resume(7, 201);
shorter.events.loadedmetadata();
assert.equal(shorter.currentTime, 0);
const live = resume(8, 12);
Object.defineProperty(live, 'currentTime', {get:()=>0, set:()=>{throw Error('not seekable');}});
live.events.loadedmetadata();
assert.equal(live.paused, false);
console.log('PASS restart position, shortened streams, stale metadata and non-seekable audio');
