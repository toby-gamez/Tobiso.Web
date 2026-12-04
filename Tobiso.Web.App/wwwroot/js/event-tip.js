// Hover pill for calendar/timetable events, used instead of the native title attribute.
// An element with [data-ev-tip] carries a hidden child .ev-tip-src (rendered by Blazor);
// its markup is copied into one shared, position:fixed pill on <body>, so it is never
// clipped by the timetable's scroll container. Delegated, so it survives re-renders.
(() => {
    let tip = null;
    let current = null;

    const ensureTip = () => {
        if (tip) return tip;
        tip = document.createElement('div');
        tip.className = 'ev-tip';
        tip.setAttribute('role', 'tooltip');
        document.body.appendChild(tip);
        return tip;
    };

    const place = (host) => {
        const r = host.getBoundingClientRect();
        const t = tip.getBoundingClientRect();
        const gap = 8, margin = 8;
        let top = r.top - t.height - gap;
        let below = false;
        if (top < margin) { top = r.bottom + gap; below = true; }
        let left = r.left + r.width / 2 - t.width / 2;
        left = Math.max(margin, Math.min(left, window.innerWidth - t.width - margin));
        tip.style.top = `${Math.round(top)}px`;
        tip.style.left = `${Math.round(left)}px`;
        tip.classList.toggle('ev-tip-below', below);
    };

    const show = (host) => {
        const src = host.querySelector(':scope > .ev-tip-src');
        if (!src) return;
        current = host;
        ensureTip();
        tip.innerHTML = src.innerHTML;
        tip.style.setProperty('--ev-color', host.dataset.evTip || 'var(--color-accent-600)');
        tip.classList.add('ev-tip-visible');
        place(host);
    };

    const hide = () => {
        current = null;
        if (tip) tip.classList.remove('ev-tip-visible');
    };

    const hostOf = (el) => el instanceof Element ? el.closest('[data-ev-tip]') : null;

    document.addEventListener('mouseover', (e) => {
        const host = hostOf(e.target);
        if (host === current) return;
        if (host) show(host); else hide();
    });
    document.addEventListener('focusin', (e) => {
        const host = hostOf(e.target);
        if (host) show(host);
    });
    document.addEventListener('focusout', hide);
    window.addEventListener('scroll', hide, true);
    window.addEventListener('resize', hide);
    // Blazor may remove the hovered element on re-render.
    document.addEventListener('click', () => { if (current && !current.isConnected) hide(); });
})();
