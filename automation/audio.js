async ({ token, worklet }) => {
  let relay = window.__oopzAudioRelay;
  if (!relay) {
    const context = new AudioContext({ sampleRate: 48000 });
    const url = URL.createObjectURL(new Blob([worklet], { type: 'text/javascript' }));
    try { await context.audioWorklet.addModule(url); }
    catch (error) { await context.close(); throw error; }
    finally { URL.revokeObjectURL(url); }
    const output = new AudioWorkletNode(context, 'oopz-projection-audio', { outputChannelCount: [2] });
    output.port.onmessage = ({ data }) => {
      const bytes = new Uint8Array(data.samples.buffer);
      let text = '';
      for (let i = 0; i < bytes.length; i++) text += String.fromCharCode(bytes[i]);
      chrome.webview.postMessage({ type: 'projection-audio', token, pcm: btoa(text), hasInput: data.hasInput });
    };
    output.connect(context.destination);
    relay = window.__oopzAudioRelay = { context, output, sources: new WeakMap(), active: null };
  }
  const video = [...document.querySelectorAll('video')].filter(v => v.videoWidth && v.getClientRects().length)
    .sort((a, b) => b.clientWidth * b.clientHeight - a.clientWidth * a.clientHeight)[0];
  if (!video) return false;
  if (relay.active !== video) {
    if (relay.active) relay.sources.get(relay.active)?.disconnect();
    let source = relay.sources.get(video);
    if (!source) { source = relay.context.createMediaElementSource(video); relay.sources.set(video, source); }
    source.connect(relay.output); relay.active = video;
  }
  await relay.context.resume();
  return relay.context.state === 'running';
}
