// Runs beside the page and hands the sound on in small pieces. It keeps nothing.
registerProcessor('ear', class extends AudioWorkletProcessor {
  constructor() { super(); this.room = new Float32Array(2048); this.n = 0; }
  process(inputs) {
    const all = inputs[0];
    if (all && all[0]) {
      const one = all[0];
      for (let i = 0; i < one.length; i++) {
        // Some phones give two channels. The mean of them is what one ear hears.
        let s = one[i]; if (all[1]) s = (s + all[1][i]) / 2;
        this.room[this.n++] = s;
        if (this.n === this.room.length) { this.port.postMessage(this.room.slice()); this.n = 0; }
      }
    }
    return true;
  }
});
