(() => {
  "use strict";

  const address = "/account/puzzle.js";
  const signInAddress = "/account/sign-in";
  const signInTries = 4;
  const longestSlice = 12;

  const rounds = new Int32Array([
    0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
    0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
    0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
    0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
    0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
    0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
    0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
    0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
  ]);

  const start = new Int32Array([
    0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19,
  ]);

  const words = new Int32Array(64);

  const mix = (state, into) => {
    for (let at = 16; at < 64; at++) {
      const near = words[at - 2];
      const far = words[at - 15];
      words[at] = (((near >>> 17) | (near << 15)) ^ ((near >>> 19) | (near << 13)) ^ (near >>> 10)) + words[at - 7]
        + (((far >>> 7) | (far << 25)) ^ ((far >>> 18) | (far << 14)) ^ (far >>> 3)) + words[at - 16];
    }

    let a = state[0], b = state[1], c = state[2], d = state[3], e = state[4], f = state[5], g = state[6], h = state[7];
    for (let at = 0; at < 64; at++) {
      const first = (h + (((e >>> 6) | (e << 26)) ^ ((e >>> 11) | (e << 21)) ^ ((e >>> 25) | (e << 7)))
        + ((e & f) ^ (~e & g)) + rounds[at] + words[at]) | 0;
      const second = ((((a >>> 2) | (a << 30)) ^ ((a >>> 13) | (a << 19)) ^ ((a >>> 22) | (a << 10)))
        + ((a & b) ^ (a & c) ^ (b & c))) | 0;
      h = g;
      g = f;
      f = e;
      e = (d + first) | 0;
      d = c;
      c = b;
      b = a;
      a = (first + second) | 0;
    }

    into[0] = state[0] + a;
    into[1] = state[1] + b;
    into[2] = state[2] + c;
    into[3] = state[3] + d;
    into[4] = state[4] + e;
    into[5] = state[5] + f;
    into[6] = state[6] + g;
    into[7] = state[7] + h;
  };

  const load = (bytes, from) => {
    for (let at = 0; at < 16; at++) {
      const place = from + at * 4;
      words[at] = (bytes[place] << 24) | (bytes[place + 1] << 16) | (bytes[place + 2] << 8) | bytes[place + 3];
    }
  };

  const search = (text, part, bits) => {
    const head = new TextEncoder().encode(text + "." + part + ".");
    const whole = Math.floor(head.length / 64) * 64;
    const middle = Int32Array.from(start);
    for (let at = 0; at < whole; at += 64) {
      load(head, at);
      mix(middle, middle);
    }

    const rest = head.subarray(whole);
    const result = new Int32Array(8);
    const block = new Uint8Array(128);
    let digits = [48];
    let used = 0;
    const lay = () => {
      const length = rest.length + digits.length;
      used = length + 9 <= 64 ? 64 : 128;
      block.fill(0);
      block.set(rest);
      block.set(digits, rest.length);
      block[length] = 128;
      new DataView(block.buffer).setUint32(used - 4, (whole + length) * 8);
    };
    const step = () => {
      let at = rest.length + digits.length - 1;
      while (at >= rest.length && block[at] === 57) {
        block[at--] = 48;
      }

      if (at < rest.length) {
        digits = [49, ...digits.map(() => 48)];
        lay();
      } else {
        block[at]++;
      }
    };
    lay();
    return (count) => {
      for (let left = count; left > 0; left--) {
        load(block, 0);
        mix(middle, result);
        if (used === 128) {
          load(block, 64);
          mix(result, result);
        }

        if (result[0] >>> (32 - bits) === 0) {
          return String.fromCharCode(...block.subarray(rest.length, rest.length + digits.length));
        }

        step();
      }

      return null;
    };
  };

  const solve = async (puzzle, pause) => {
    const found = [];
    for (let part = 0; part < puzzle.parts; part++) {
      const next = search(puzzle.text, part, puzzle.bits);
      let count = 500;
      let number = null;
      while (number === null) {
        const began = performance.now();
        number = next(count);
        if (number === null) {
          count = performance.now() - began < longestSlice / 2 ? count * 2 : count;
          await pause();
        }
      }

      found.push(number);
    }

    return found.join("-");
  };

  if (typeof WorkerGlobalScope !== "undefined" && self instanceof WorkerGlobalScope) {
    self.addEventListener("message", async (event) => {
      self.postMessage(await solve(event.data, async () => {}));
    });
    return;
  }

  const solveHere = (puzzle) => solve(puzzle, () => new Promise((done) => setTimeout(done, 0)));

  const solveAside = (puzzle) => new Promise((done, failed) => {
    const worker = new Worker(address);
    worker.addEventListener("message", (event) => {
      worker.terminate();
      done(event.data);
    });
    worker.addEventListener("error", (event) => {
      event.preventDefault();
      worker.terminate();
      failed(new Error("The worker did not start"));
    });
    worker.postMessage(puzzle);
  });

  const solution = async (puzzle) => {
    try {
      return await solveAside(puzzle);
    } catch {
      return await solveHere(puzzle);
    }
  };

  const puzzleOf = async (answer) => {
    if (answer.status !== 403) {
      return null;
    }

    try {
      return (await answer.clone().json()).puzzle ?? null;
    } catch {
      return null;
    }
  };

  globalThis.agniSignIn = async (email, password) => {
    let extra = {};
    for (let left = signInTries; ; left--) {
      const answer = await fetch(signInAddress, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ email, password, ...extra }),
      });
      const puzzle = left > 1 ? await puzzleOf(answer) : null;
      if (puzzle === null) {
        return answer;
      }

      extra = { puzzle: puzzle.text, solution: await solution(puzzle) };
    }
  };
})();
