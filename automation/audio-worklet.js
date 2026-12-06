class ProjectionAudio extends AudioWorkletProcessor {
  constructor() { super(); this.samples = new Int16Array(4096); this.used = 0; this.hasInput = false; }
  process(inputs, outputs) {
    const left = inputs[0]?.[0], right = inputs[0]?.[1] || left;
    this.hasInput ||= !!left?.length;
    const frames = outputs[0]?.[0]?.length || 128;
    for (let i = 0; i < frames; i++) {
      const pcm = value => Math.max(-32768, Math.min(32767, Math.round((value || 0) * 32768)));
      this.samples[this.used++] = pcm(left?.[i]);
      this.samples[this.used++] = pcm(right?.[i]);
      if (this.used === this.samples.length) {
        this.port.postMessage({ samples: this.samples, hasInput: this.hasInput }, [this.samples.buffer]);
        this.samples = new Int16Array(4096); this.used = 0; this.hasInput = false;
      }
    }
    // Output remains zero. Only the native host plays the relayed PCM.
    return true;
  }
}
registerProcessor('oopz-projection-audio', ProjectionAudio);
