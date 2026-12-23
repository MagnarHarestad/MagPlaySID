// What moves on MagPlaySID's page. Nothing here is needed to read it or to download: without it, or
// for someone who asks their computer for less motion, the page stands still.
(() => {
  const still = matchMedia('(prefers-reduced-motion: reduce)').matches;
  const colours = ['#f2a83c', '#3ce08a', '#e0d962'];

  // Things come into view as they are reached.
  const seen = new IntersectionObserver(entries => {
    for (const entry of entries) {
      if (!entry.isIntersecting) continue;
      entry.target.classList.add('in');
      seen.unobserve(entry.target);
    }
  }, { threshold: 0.12, rootMargin: '0px 0px -40px 0px' });
  document.querySelectorAll('.reveal, #chart').forEach(element => seen.observe(element));

  // The opening: three SID voices drawn as a scope draws them - a pulse, a triangle and a
  // sawtooth - over tracker rows going by, a note struck now and then.
  const canvas = document.getElementById('scope');
  if (canvas) {
    const context = canvas.getContext('2d');
    const notes = ['C-', 'C#', 'D-', 'D#', 'E-', 'F-', 'F#', 'G-', 'G#', 'A-', 'A#', 'B-'];
    const rows = Array.from({ length: 64 }, (_, i) => [0, 1, 2].map(voice =>
      Math.random() < 0.42 ? `${notes[Math.floor(Math.random() * 12)]}${2 + voice + Math.floor(Math.random() * 2)} ${(Math.floor(Math.random() * 48)).toString(16).toUpperCase().padStart(2, '0')}` : '... ..'));
    const voices = [
      { hz: 1.7, wave: 'pulse', level: 0, at: 0.3 },
      { hz: 2.6, wave: 'triangle', level: 0, at: 0.52 },
      { hz: 3.9, wave: 'saw', level: 0, at: 0.74 },
    ];
    let width = 0, height = 0, visible = true, next = 0;
    const size = () => {
      const scale = Math.min(devicePixelRatio || 1, 2);
      width = canvas.clientWidth;
      height = canvas.clientHeight;
      canvas.width = width * scale;
      canvas.height = height * scale;
      context.setTransform(scale, 0, 0, scale, 0, 0);
    };
    const wave = (kind, phase, pulse) => {
      phase -= Math.floor(phase);
      if (kind === 'pulse') return phase < pulse ? 1 : -1;
      if (kind === 'triangle') return phase < 0.5 ? 4 * phase - 1 : 3 - 4 * phase;
      return 2 * phase - 1;
    };
    const draw = time => {
      context.clearRect(0, 0, width, height);
      // The rows, on the right, the one playing lit.
      const tall = Math.min(height, 860);
      const line = 24, left = Math.max(width * 0.62, width - 460), row = time * 4;
      context.font = '500 14px "Cascadia Code", "JetBrains Mono", ui-monospace, Menlo, Consolas, monospace';
      const playing = Math.floor(row);
      for (let i = -14; i <= 14; i++) {
        const index = ((playing + i) % 64 + 64) % 64;
        const y = tall * 0.5 + (i - (row - playing)) * line;
        const fade = Math.max(0, 1 - Math.abs(i) / 14) * (width > 900 ? 1 : 0.35);
        for (let v = 0; v < 3; v++) {
          context.fillStyle = i === 0 ? '#fff' : colours[v];
          context.globalAlpha = fade * (i === 0 ? 0.55 : 0.2);
          context.fillText(rows[index][v], left + v * 140, y);
        }
      }
      // A new note on a voice, each eighth of a second or so.
      if (time > next) {
        voices[Math.floor(Math.random() * 3)].level = 1;
        next = time + 0.12 + Math.random() * 0.25;
      }
      for (const [v, voice] of voices.entries()) {
        voice.level *= 0.975;
        const amplitude = 16 + 70 * voice.level, middle = tall * voice.at;
        const pulse = 0.5 + 0.38 * Math.sin(time * 0.9 + v);
        for (const [thick, alpha] of [[7, 0.10], [2, 0.75]]) {
          context.beginPath();
          for (let x = 0; x <= width; x += 2) {
            const phase = x / width * voice.hz * 3 + time * voice.hz * 0.16;
            const y = middle - wave(voice.wave, phase, pulse) * amplitude * (0.55 + 0.45 * Math.sin(x / width * 3.1));
            x === 0 ? context.moveTo(x, y) : context.lineTo(x, y);
          }
          // Faint behind the words on the left, clear on the right.
          const across = context.createLinearGradient(0, 0, width, 0);
          across.addColorStop(0, colours[v] + '00');
          across.addColorStop(0.45, colours[v] + '1c');
          across.addColorStop(0.75, colours[v]);
          context.strokeStyle = across;
          context.lineWidth = thick;
          context.globalAlpha = alpha * (0.35 + 0.65 * voice.level);
          context.stroke();
        }
      }
      context.globalAlpha = 1;
    };
    size();
    addEventListener('resize', size);
    new IntersectionObserver(([entry]) => { visible = entry.isIntersecting; }).observe(canvas);
    if (still) draw(1.3);
    else {
      const frame = now => { if (visible) draw(now / 1000); requestAnimationFrame(frame); };
      requestAnimationFrame(frame);
    }
  }

  // The window leans toward the mouse, a light on its glass.
  const tilt = document.getElementById('tilt');
  if (tilt && !still && matchMedia('(hover: hover)').matches) {
    addEventListener('pointermove', event => {
      const box = tilt.getBoundingClientRect();
      if (box.bottom < 0 || box.top > innerHeight) return;
      const x = (event.clientX - box.left) / box.width, y = (event.clientY - box.top) / box.height;
      tilt.style.setProperty('--ry', `${Math.max(-1, Math.min(1, x * 2 - 1)) * 5}deg`);
      tilt.style.setProperty('--rx', `${Math.max(-1, Math.min(1, 1 - y * 2)) * 4 + 2}deg`);
      tilt.style.setProperty('--gx', `${x * 100}%`);
      tilt.style.setProperty('--gy', `${y * 100}%`);
    }, { passive: true });
  }

  // The film opens up to the window's whole width as it is scrolled to.
  const screen = document.getElementById('screen');
  if (screen) {
    const open = () => {
      const top = screen.getBoundingClientRect().top;
      const part = still ? 1 : Math.max(0, Math.min(1, (innerHeight - top) / (innerHeight * 0.85)));
      screen.style.setProperty('--open', part.toFixed(3));
    };
    open();
    addEventListener('scroll', open, { passive: true });
    addEventListener('resize', open);
  }

  // A light under the mouse in each cell.
  document.querySelectorAll('.cell').forEach(cell => cell.addEventListener('pointermove', event => {
    const box = cell.getBoundingClientRect();
    cell.style.setProperty('--mx', `${event.clientX - box.left}px`);
    cell.style.setProperty('--my', `${event.clientY - box.top}px`);
  }, { passive: true }));

  // What the DJ says, typed as it is spoken.
  const dj = document.getElementById('dj');
  if (dj) {
    const lines = [
      '"Make some noise for Commando, by Rob Hubbard!"',
      '"Up next: Last Ninja, Ben Daglish and Anthony Lees, 1987."',
      '"A FastTracker module now, by Jeroen Tel."',
      '"This one was made in GoatTracker."',
    ];
    const caret = document.createElement('span');
    caret.className = 'caret';
    const text = document.createTextNode('');
    dj.append(text, caret);
    if (still) text.data = lines[0];
    else {
      let line = 0, length = 0, wait = 0;
      setInterval(() => {
        if (wait > 0) { wait--; return; }
        if (length < lines[line].length) text.data = lines[line].slice(0, ++length);
        else if (length === lines[line].length) { length++; wait = 45; }
        else { line = (line + 1) % lines.length; length = 0; text.data = ''; }
      }, 45);
    }
  }

  // The piano: five octaves, played by an arpeggio and by the mouse, each key in a voice's colour.
  const piano = document.getElementById('piano');
  if (piano) {
    const octaves = innerWidth < 620 ? 3 : 5, white = [0, 2, 4, 5, 7, 9, 11], black = [1, 3, 6, 8, 10];
    const keys = [], whites = octaves * 7;
    for (let o = 0; o < octaves; o++)
      for (const note of white) {
        const key = document.createElement('div');
        key.className = 'w';
        keys[o * 12 + note] = key;
        piano.append(key);
      }
    for (let o = 0; o < octaves; o++)
      for (const note of black) {
        const key = document.createElement('div');
        key.className = 'b';
        const before = white.filter(n => n < note).length;
        key.style.left = `calc(${(o * 7 + before) / whites * 100}% - ${100 / whites * 0.3}%)`;
        key.style.width = `${100 / whites * 0.6}%`;
        keys[o * 12 + note] = key;
        piano.append(key);
      }
    const light = (index, voice, ms) => {
      const key = keys[index];
      if (!key) return;
      key.classList.add(`on${voice}`);
      setTimeout(() => key.classList.remove(`on${voice}`), ms);
    };
    keys.forEach((key, index) => key.addEventListener('pointerenter', () => light(index, 1 + index % 3, 260)));
    if (!still) {
      // A minor to F to C to G: a chord arpeggiated high, its bass below and a line between them.
      const chords = [[9, 12, 16], [5, 9, 12], [0, 4, 7], [7, 11, 14]];
      let step = 0, near = false;
      new IntersectionObserver(([entry]) => { near = entry.isIntersecting; }).observe(piano);
      setInterval(() => {
        if (!near) return;
        const chord = chords[Math.floor(step / 16) % 4];
        light((octaves - 2) * 12 + chord[step % 3] % 12 + (step % 6 > 2 ? 12 : 0), 2, 130);
        if (step % 4 === 0) light(chord[0] % 12, 1, 380);
        if (step % 8 === 6) light(24 + chord[(step >> 3) % 3] % 12, 3, 420);
        step++;
      }, 125);
    }
  }
})();
