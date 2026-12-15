(() => {
    'use strict';
    const $ = (s, r = document) => r.querySelector(s);
    const $$ = (s, r = document) => [...r.querySelectorAll(s)];

    // Mobile drawer
    const burger = $('.lp-burger'), drawer = $('#lpDrawer');
    const setDrawer = open => {
        burger.setAttribute('aria-expanded', open);
        burger.setAttribute('aria-label', open ? 'Đóng menu' : 'Mở menu');
        drawer.hidden = !open;
    };
    burger?.addEventListener('click', () => setDrawer(drawer.hidden));
    drawer?.addEventListener('click', e => { if (e.target.closest('a')) setDrawer(false); });
    document.addEventListener('keydown', e => { if (e.key === 'Escape') setDrawer(false); });

    // Interactive showcase tabs (with arrow-key support) + real screen-recording videos
    $$('[data-tabs]').forEach(root => {
        const tabs = $$('[role=tab]', root), panels = $$('[role=tabpanel]', root);
        const vids = panels.map(p => $('video', p));
        const bar = $('.lp-phone__bar i', root);
        const calm = matchMedia('(prefers-reduced-motion: reduce)').matches;
        let inView = false, cur = 0;
        const load = v => {
            if (!v || v.dataset.loaded) return;
            $$('source', v).forEach(s => { s.src = s.dataset.src; });
            v.dataset.loaded = '1'; v.load();
        };
        const play = () => {
            vids.forEach((v, n) => { if (v && n !== cur) v.pause(); });
            const v = vids[cur];
            if (!v || !inView || calm) return;
            load(v); v.play().catch(() => {});
            load(vids[(cur + 1) % vids.length]); // prefetch next clip
        };
        const select = (i, restart) => {
            cur = i;
            tabs.forEach((t, n) => {
                const on = n === i;
                t.classList.toggle('is-active', on);
                t.setAttribute('aria-selected', on);
                t.tabIndex = on ? 0 : -1;
                panels[n].hidden = !on;
                panels[n].classList.toggle('is-active', on);
            });
            if (vids[i]) {
                load(vids[i]);
                if (restart && vids[i].readyState >= 1) { try { vids[i].currentTime = 0; } catch (_) {} }
            }
            if (bar) bar.style.transform = 'scaleX(0)';
            play();
        };
        vids.forEach((v, n) => {
            if (!v) return;
            v.loop = false;
            v.addEventListener('ended', () => select((n + 1) % vids.length, true));
            v.addEventListener('timeupdate', () => { if (bar && n === cur && v.duration) bar.style.transform = `scaleX(${v.currentTime / v.duration})`; });
            v.addEventListener('click', () => { v.paused ? (load(v), v.play().catch(() => {})) : v.pause(); });
        });
        if ('IntersectionObserver' in window) {
            new IntersectionObserver(es => { inView = es[0].isIntersecting; inView ? play() : vids.forEach(v => v && v.pause()); }, { threshold: .35 }).observe(root);
        } else { inView = true; play(); }
        document.addEventListener('visibilitychange', () => { if (document.hidden) vids.forEach(v => v && v.pause()); else play(); });
        tabs.forEach((t, i) => {
            t.addEventListener('click', () => select(i, true));
            t.addEventListener('keydown', e => {
                const d = { ArrowDown: 1, ArrowRight: 1, ArrowUp: -1, ArrowLeft: -1 }[e.key];
                if (!d) return;
                e.preventDefault();
                const n = (i + d + tabs.length) % tabs.length;
                select(n, true);
                tabs[n].focus();
            });
        });
    });

    // Hero attendance mockup: toggle updates counters and progress bar
    const att = $('[data-attendance]');
    if (att) {
        const total = 16, counts = { in: 14, out: 2 };
        const bar = $('.lp-progress', att);
        att.addEventListener('click', e => {
            const btn = e.target.closest('button[data-state]');
            if (!btn) return;
            const was = $('button.is-on', att)?.dataset.state;
            if (was === btn.dataset.state) return;
            counts[was]--; counts[btn.dataset.state]++;
            $$('button', att).forEach(b => b.classList.toggle('is-on', b === btn));
            $$('[data-count]', att).forEach(c => c.textContent = counts[c.dataset.count]);
            bar.firstElementChild.style.width = (counts.in / total * 100) + '%';
            bar.setAttribute('aria-valuenow', counts.in);
        });
    }

    // Sticky nav elevation + PWA service worker
    const nav = $('#lpNav');
    const bar = $('.lp-progressbar');
    const onScroll = () => {
        nav.classList.toggle('is-scrolled', scrollY > 24);
        const max = document.documentElement.scrollHeight - innerHeight;
        bar?.style.setProperty('--p', max > 0 ? (scrollY / max).toFixed(4) : 0);
    };
    addEventListener('scroll', onScroll, { passive: true }); onScroll();
    if ('serviceWorker' in navigator) addEventListener('load', () => navigator.serviceWorker.register('/sw.js').catch(() => {}));

    // Theme toggle
    $$('.ab-theme-toggle').forEach(btn => {
        btn.addEventListener('click', () => {
            const html = document.documentElement;
            const next = html.getAttribute('data-theme') === 'dark' ? 'light' : 'dark';
            html.setAttribute('data-theme', next);
            localStorage.setItem('XBALL-theme', next);
            const meta = document.querySelector('meta[name="theme-color"]');
            if (meta) meta.content = next === 'dark' ? '#05080B' : '#F8FAFC';
        });
    });
})();
