// Run the packaged player against a deterministic media and analyzer fixture.
// This validates its demand and sampling logic, without WebView or live accounts.
import assert from 'node:assert/strict';
import fs from 'node:fs';
import vm from 'node:vm';

const html = fs.readFileSync(new URL('../../samples/YtMusicWidget/web/player.html', import.meta.url), 'utf8');
const messages = [], methods = {}, events = {}, timers = new Set();
let message, available = false, volume = 0, bass = -Infinity, open = 0, captures = 0;
class Audio {
  readyState = 4;
  currentTime = 1;
  duration = 60;
  paused = true;
  addEventListener(name, handle) { events[name] = handle; }
  async play() { this.paused = false; }
  pause() { this.paused = true; }
  removeAttribute() {}
  load() {}
  captureStream() {
    captures++;
    return { getAudioTracks: () => available ? [{}] : [], getTracks: () => [] };
  }
}
class AudioContext {
  sampleRate = 48000;
  constructor() { open++; }
  createAnalyser() {
    return {
      frequencyBinCount: 1024,
      getFloatFrequencyData(output) { output.fill(-Infinity); output[5] = bass; },
      getFloatTimeDomainData(output) { output.fill(volume); }
    };
  }
  createMediaStreamSource() { return { connect() {} }; }
  async resume() {}
  async close() { open--; }
}
const origin = 'https://app-' + 'a'.repeat(32) + '.widgetrail.internal';
vm.runInNewContext(html.split('<script>')[1].split('</script>')[0], {
  location: { origin }, navigator: {}, window: { addEventListener() {} },
  chrome: { webview: {
    postMessage(value) { messages.push(value); },
    addEventListener(name, handle) { if (name === 'message') message = handle; }
  } },
  setInterval(cb) { timers.add(cb); return cb; },
  clearInterval(cb) { timers.delete(cb); },
  WidgetRailWebSession: { handle(name, cb) { methods[name] = cb; } },
  Audio, AudioContext,
});
const tick = async () => {
  await new Promise(resolve => setImmediate(resolve));
  for (const timer of timers) timer();
};
assert.equal(methods.ready().origin, origin);
const demand = 'b'.repeat(32);
const request = token => message({ data: { widgetRailMotion: token } });
const stream = { generation: 1, trackId: 'one', volume: 1 };
methods.load(stream);
await tick();
assert.equal(open, 0);
request(demand);
await tick();
assert.equal(open, 0);
available = true;
events.playing();
await tick();
assert.equal(open, 1, 'A delayed audio track should start the requested analyzer');
assert.equal(messages.at(-1).widgetRailMotion, demand);
assert.deepEqual([...messages.at(-1).values], [0, 0, 0, 0]);
bass = -10;
volume = 0.7;
await tick();
const [low, mid, high, energy] = messages.at(-1).values;
assert.ok(low > .25 && energy > .25 && mid === 0 && high === 0);
for (let i=0; i<32; ++i) await tick();
assert.ok(messages.at(-1).values.every(n => Number.isFinite(n) && n >= 0 && n <= .5));
methods.pause();
assert.equal(open, 0);
assert.equal(timers.size, 0);
methods.play();
await tick();
assert.equal(open, 1);
request(null);
assert.equal(open, 0);
assert.equal(timers.size, 0);
request(demand);
await tick();
const releases = () => messages.filter(m => m.widgetRailMotion === demand && m.values === null).length;
const beforeFallback = releases();
methods.load({...stream, trackId: 'two', generation: 2, analyze: false});
await tick();
assert.equal(open, 0);
assert.equal(timers.size, 0);
const afterFallback = releases();
available = false;
const attempts = captures;
methods.load({...stream, trackId: 'three', generation: 3});
for (let i=0; i<20; ++i) events.timeupdate();
assert.equal(captures - attempts, 4);
assert.equal(open, 0);
assert.equal(timers.size, 0);
// The flyout stays visible. No new demand message arrives between tracks.
available = true;
methods.load({...stream, trackId: 'four', generation: 4});
await tick();
assert.equal(open, 1, 'Analysis must recover on the next song within the same lease');
assert.equal(messages.at(-1).widgetRailMotion, demand);
assert.ok(messages.at(-1).values[0] > 0);
assert.equal(afterFallback, beforeFallback + 1, 'Playback-only audio must release the last measured pose');
const beforeMute = releases();
methods.volume({muted: true});
await tick();
assert.equal(releases(), beforeMute + 1, 'Muting must release the measured pose once');
assert.equal(timers.size, 0);
methods.volume({muted: false});
await tick();
assert.equal(open, 1);
assert.ok(messages.at(-1).values[3] > 0);
request(null);
assert.equal(open, 0);
assert.equal(timers.size, 0);
console.log('PASS delayed audio, silence, bass, RMS, pause, visibility, fallback, same-lease recovery and mute');
