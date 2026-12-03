/* Peek website — created by Onyz Studio founder Sameer.
   Static, dependency-free, no cookies and no analytics. */
(() => {
  'use strict';

  const $ = (s, r = document) => r.querySelector(s);
  const $$ = (s, r = document) => Array.from(r.querySelectorAll(s));
  const reduceMotion = matchMedia('(prefers-reduced-motion: reduce)').matches;

  /* ───────────── footer year ───────────── */
  const year = $('#year');
  if (year) year.textContent = String(new Date().getFullYear());

  /* ───────────── nav ───────────── */
  const nav = $('#nav');
  const onScroll = () => { if (nav) nav.classList.toggle('scrolled', window.scrollY > 12); };
  addEventListener('scroll', onScroll, { passive: true });
  onScroll();

  /* ───────────── reveal on scroll ───────────── */
  const reveals = $$('.reveal');
  if (reduceMotion || !('IntersectionObserver' in window)) {
    reveals.forEach(el => el.classList.add('in'));
  } else {
    const io = new IntersectionObserver(entries => {
      for (const e of entries) {
        if (!e.isIntersecting) continue;
        e.target.classList.add('in');
        io.unobserve(e.target);
      }
    }, { rootMargin: '0px 0px -8% 0px', threshold: 0.08 });
    reveals.forEach(el => io.observe(el));
  }

  /* ───────────── the notch demo ───────────── */
  const stage = $('#stage');
  const stageWrap = $('#stageWrap');
  const notch = $('#notch');
  const notchToggle = $('#notchToggle');
  const replay = $('#replay');
  const eye = { notchOpen: false, liveOpen: false };

  let pinned = false;
  let touched = false;      // the visitor has played with the notch themselves
  let hoverTimer = 0;
  let demoTimers = [];

  const isOpen = () => !!notch && notch.dataset.open === 'true';

  function setOpen(open) {
    if (!notch) return;
    notch.dataset.open = String(open);
    eye.notchOpen = open;
    if (notchToggle) {
      notchToggle.setAttribute('aria-pressed', String(open));
      notchToggle.textContent = open ? 'Close the notch' : 'Open the notch';
    }
  }

  function selectTab(name) {
    if (!notch) return;
    $$('.tab', notch).forEach(t => t.classList.toggle('on', t.dataset.panel === name));
    $$('[data-tab]', notch).forEach(b => {
      const on = b.dataset.tab === name;
      b.classList.toggle('on', on);
      b.setAttribute('aria-pressed', String(on));
    });
  }

  function stopDemo() {
    demoTimers.forEach(clearTimeout);
    demoTimers = [];
  }

  function runDemo() {
    if (!notch) return;
    stopDemo();
    touched = false;
    pinned = false;
    setOpen(false);
    selectTab('home');
    const steps = [
      [900, () => setOpen(true)],
      [2500, () => selectTab('music')],
      [3900, () => selectTab('ai')],
      [5300, () => selectTab('timer')],
      [6700, () => selectTab('system')],
      [8000, () => selectTab('home')],
      [9300, () => setOpen(false)],
    ];
    steps.forEach(([ms, fn]) => demoTimers.push(setTimeout(fn, ms)));
  }

  if (notch) {
    notch.addEventListener('pointerenter', e => {
      if (e.pointerType !== 'mouse') return;
      clearTimeout(hoverTimer);
      stopDemo();
      touched = true;
      setOpen(true);
    });
    notch.addEventListener('pointerleave', e => {
      if (e.pointerType !== 'mouse' || pinned) return;
      hoverTimer = setTimeout(() => setOpen(false), 220);
    });
    notch.addEventListener('click', e => {
      if (e.target.closest('[data-tab]')) return;
      stopDemo();
      touched = true;
      clearTimeout(hoverTimer);
      if (isOpen() && pinned) {
        pinned = false;
        setOpen(false);
      } else {
        pinned = true;
        setOpen(true);
      }
    });
    $$('[data-tab]', notch).forEach(b => b.addEventListener('click', () => {
      stopDemo();
      touched = true;
      clearTimeout(hoverTimer);
      pinned = true;
      setOpen(true);
      selectTab(b.dataset.tab);
    }));
  }

  if (notchToggle) {
    notchToggle.addEventListener('click', () => {
      stopDemo();
      touched = true;
      const open = !isOpen();
      pinned = open;
      setOpen(open);
    });
  }
  if (replay) replay.addEventListener('click', runDemo);

  if (stage && 'IntersectionObserver' in window) {
    const io = new IntersectionObserver(entries => {
      if (!entries[0].isIntersecting) return;
      io.disconnect();
      if (!touched) runDemo();
    }, { threshold: 0.55 });
    io.observe(stage);
  }

  /* the stage is a fixed-size mock that scales to fit the column */
  function fitStage() {
    if (!stage || !stageWrap) return;
    const [w, h] = matchMedia('(max-width: 640px)').matches ? [420, 400] : [820, 430];
    const scale = Math.min(1, stageWrap.clientWidth / w);
    stage.style.setProperty('--scale', scale.toFixed(4));
    stageWrap.style.height = Math.round(h * scale) + 'px';
  }
  addEventListener('resize', fitStage);
  fitStage();

  /* ───────────── clock, date and countdown in the mock ───────────── */
  function tickClock() {
    const now = new Date();
    let h = now.getHours();
    const ampm = h >= 12 ? 'PM' : 'AM';
    h = h % 12 || 12;
    const time = h + ':' + String(now.getMinutes()).padStart(2, '0');
    $$('[data-clock]').forEach(el => { el.textContent = time; });
    $$('[data-ampm]').forEach(el => { el.textContent = ampm; });
    $$('[data-date]').forEach(el => {
      el.textContent = now.toLocaleDateString(undefined, { weekday: 'short', month: 'short', day: 'numeric' });
    });
  }
  tickClock();
  setInterval(tickClock, 15000);

  const counters = $$('[data-countdown]').map(el => ({ el, left: parseInt(el.dataset.countdown, 10) || 0 }));
  if (counters.length) {
    setInterval(() => {
      for (const c of counters) {
        c.left = c.left > 0 ? c.left - 1 : 0;
        c.el.textContent = Math.floor(c.left / 60) + ':' + String(c.left % 60).padStart(2, '0');
      }
    }, 1000);
  }

  /* ───────────── the live icon: look around, follow the pointer, blink ───────────── */
  const LOOK_X = 64;   // pupil travel inside the 1024 viewBox
  const LOOK_Y = 24;
  const marks = $$('.mark-svg').map(svg => ({
    svg,
    eye: $('.eye', svg),
    clip: $('.eye-clip', svg),
    pupil: $('.pupil', svg),
    follow: !!svg.closest('[data-follow]'),
    x: 0, y: 0, tx: 0, ty: 0,
    open: 1,
    lookAt: 0,
    blinkAt: 0,
    blinkUntil: 0,
  })).filter(m => m.eye && m.pupil);

  let pointerX = 0;
  let pointerY = 0;
  let pointerSeen = false;
  addEventListener('pointermove', e => {
    pointerX = e.clientX;
    pointerY = e.clientY;
    pointerSeen = true;
  }, { passive: true });
  document.documentElement.addEventListener('mouseleave', () => { pointerSeen = false; });

  let last = performance.now();
  function frame(now) {
    const dt = Math.min(0.05, (now - last) / 1000);
    last = now;
    const lookUp = eye.notchOpen || eye.liveOpen;

    for (const m of marks) {
      if (m.follow && pointerSeen) {
        const r = m.svg.getBoundingClientRect();
        const dx = pointerX - (r.left + r.width / 2);
        const dy = pointerY - (r.top + r.height / 2);
        const d = Math.hypot(dx, dy) || 1;
        const k = Math.min(1, d / (r.width * 1.6));
        m.tx = (dx / d) * k;
        m.ty = (dy / d) * k;
      } else if (lookUp) {
        m.tx = 0;
        m.ty = -1;
      } else if (now >= m.lookAt) {
        if (Math.random() < 0.3) {
          m.tx = 0;
          m.ty = 0;
        } else {
          m.tx = Math.random() * 2 - 1;
          m.ty = (Math.random() * 2 - 1) * 0.6;
        }
        m.lookAt = now + 1400 + Math.random() * 2600;
      }

      if (now >= m.blinkAt) {
        m.blinkUntil = now + 130;
        m.blinkAt = now + 2600 + Math.random() * 4200;
      }

      const k = 1 - Math.exp(-dt / 0.055);
      m.x += (m.tx - m.x) * k;
      m.y += (m.ty - m.y) * k;
      m.open += ((now < m.blinkUntil ? 0.08 : 1) - m.open) * (1 - Math.exp(-dt / 0.035));

      const eyeTransform = `matrix(1 0 0 ${m.open.toFixed(3)} 0 ${(512 * (1 - m.open)).toFixed(2)})`;
      m.eye.setAttribute('transform', eyeTransform);
      if (m.clip) m.clip.setAttribute('transform', eyeTransform);
      m.pupil.setAttribute('transform', `translate(${(m.x * LOOK_X).toFixed(2)} ${(m.y * LOOK_Y).toFixed(2)})`);
    }
    requestAnimationFrame(frame);
  }
  if (marks.length && !reduceMotion) requestAnimationFrame(frame);

  const peekToggle = $('#peekToggle');
  const trayTip = $('#trayTip');
  const tipText = trayTip ? trayTip.textContent : '';
  if (peekToggle) {
    peekToggle.addEventListener('click', () => {
      eye.liveOpen = !eye.liveOpen;
      peekToggle.setAttribute('aria-pressed', String(eye.liveOpen));
      peekToggle.textContent = eye.liveOpen ? 'Close the notch' : 'Open the notch';
      if (trayTip) trayTip.textContent = eye.liveOpen ? 'Notch open — peeking up' : tipText;
    });
  }

  /* ───────────── download: read the latest release from GitHub ───────────── */
  (async () => {
    const link = $('[data-dl="msi"]');
    if (!link) return;
    const match = link.href.match(/^https:\/\/github\.com\/([^/]+\/[^/]+)\/releases\/latest\/download\//);
    if (!match) return;
    const repo = match[1];
    const releases = `https://github.com/${repo}/releases`;
    const ver = $('[data-ver]');
    const meta = $('[data-relmeta]');
    const note = $('[data-pending-note]');

    const pending = () => {
      if (ver) ver.textContent = 'First release coming soon';
      if (meta) meta.textContent = 'The first Windows build is being prepared · Windows 10 (2004+) or 11 · 64-bit';
      $$('[data-dl]').forEach(a => {
        a.href = releases;
        const label = $('span', a);
        if (label) label.textContent = a.dataset.pending || 'Releases';
        if (a.dataset.dl === 'exe') a.hidden = true;
      });
      $$('[data-sums]').forEach(a => { a.hidden = true; });
      if (note) note.hidden = false;
    };

    try {
      const res = await fetch(`https://api.github.com/repos/${repo}/releases/latest`, {
        headers: { Accept: 'application/vnd.github+json' },
      });
      if (res.status === 404) { pending(); return; }
      if (!res.ok) return;
      const rel = await res.json();
      const tag = String(rel.tag_name || '').replace(/^v/, '');
      if (!tag) return;
      const date = rel.published_at
        ? new Date(rel.published_at).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' })
        : '';
      if (ver) ver.textContent = 'Version ' + tag;
      if (meta) meta.textContent = `Version ${tag}${date ? ' · released ' + date : ''} · Windows 10 (2004+) or 11 · 64-bit`;
    } catch {
      /* offline or blocked: keep the static links */
    }
  })();
})();
