// Renders icon SVGs as children of the placeholder element instead of using lucide's
// default createIcons(), which replaces the placeholder element itself. Replacing
// the element leaves Blazor holding a stale node reference to something no longer
// in the DOM, which throws "removeChild, o.parentNode is null" on the next render.
// Appending as a child keeps the Blazor-owned host element intact.
//
// lucide.icons[Name] is a raw [tag, attrs, children] node array (no per-icon toSvg()
// method in this build); lucide.createElement() turns that into a real DOM element.
//
// The lucide <script> tag loads from a CDN in parallel with the Blazor circuit
// connecting. Pages that only call initLucide() once, on firstRender, can lose
// that race - window.lucide isn't defined yet, so this silently no-ops and the
// icons stay blank forever since nothing calls it again. Retry with backoff
// until lucide is actually available instead of relying on every caller to
// re-invoke it.
let lucideRetryTimer = null;

window.initLucide = () => {
    try {
        if (!window.lucide || !window.lucide.icons || !window.lucide.createElement) {
            if (!lucideRetryTimer) {
                lucideRetryTimer = setTimeout(() => {
                    lucideRetryTimer = null;
                    window.initLucide();
                }, 100);
            }
            return;
        }
        document.querySelectorAll('[data-lucide]').forEach((el) => {
            const name = el.getAttribute('data-lucide');
            if (!name || el.getAttribute('data-lucide-rendered') === name) return;
            const pascalName = name.split('-').map(p => p.charAt(0).toUpperCase() + p.slice(1)).join('');
            const iconNode = window.lucide.icons[pascalName];
            if (!iconNode) return;
            const [tag, attrs, children] = iconNode;
            const svg = window.lucide.createElement([tag, { ...attrs, 'stroke-width': 2.75, class: `lucide lucide-${name}` }, children]);
            el.replaceChildren(svg);
            el.setAttribute('data-lucide-rendered', name);
        });
    } catch (e) {
        // Icons may not be loaded yet; safe to ignore
    }
};

// Blazor Server renders post/category dates in the SERVER's time zone (they're stored
// as UTC in the DB). To show the VIEWER's local time instead, the server renders a
// UTC ISO timestamp into data-utc-date (plus a server-time fallback as the element's
// text, in case JS never runs) and this walks the DOM afterwards to re-format each one
// using the browser's own time zone. data-utc-format picks "date" (d. M. yyyy) or
// "datetime" (d. M. yyyy v HH:mm); "date" is the default.
const pad2 = (n) => String(n).padStart(2, '0');

window.localizeDates = () => {
    document.querySelectorAll('[data-utc-date]').forEach((el) => {
        const iso = el.getAttribute('data-utc-date');
        if (!iso) return;
        const date = new Date(iso);
        if (isNaN(date.getTime())) return;

        // Date getters (as opposed to getUTC*) already return the browser's local time.
        let text = `${date.getDate()}. ${date.getMonth() + 1}. ${date.getFullYear()}`;
        if (el.getAttribute('data-utc-format') === 'datetime') {
            text += ` v ${pad2(date.getHours())}:${pad2(date.getMinutes())}`;
        }
        el.textContent = text;
    });
};

window.setTheme = (theme) => {
    document.documentElement.setAttribute('data-theme', theme);
    localStorage.setItem('tobiso-theme', theme);
};

window.isSystemDark = () => window.matchMedia('(prefers-color-scheme: dark)').matches;

window.getTheme = () => {
    return localStorage.getItem('tobiso-theme') || 'system';
};

let searchShortcutHandler = null;

const isEditableElement = (el) =>
    !!el && (el.tagName === 'INPUT' || el.tagName === 'TEXTAREA' || el.isContentEditable);

window.registerSearchShortcut = (dotNetRef) => {
    window.unregisterSearchShortcut();
    searchShortcutHandler = (e) => {
        // e.code is layout-independent (physical key), e.key can differ across
        // keyboard layouts/browsers - check both so Ctrl+K is caught reliably.
        const isK = e.key?.toLowerCase() === 'k' || e.code === 'KeyK';
        if ((e.ctrlKey || e.metaKey) && isK) {
            // Best-effort: some browsers (notably Firefox) treat Ctrl/Cmd+K as a
            // reserved shortcut that page JS cannot override, so it may not fire.
            e.preventDefault();
            e.stopPropagation();
            dotNetRef.invokeMethodAsync('ToggleFromJs');
        } else if (e.key === '/' && !e.ctrlKey && !e.metaKey && !e.altKey && !isEditableElement(document.activeElement)) {
            // Guaranteed-to-work fallback (no browser reserves a bare "/"), same
            // convention GitHub/docs sites use.
            e.preventDefault();
            dotNetRef.invokeMethodAsync('ToggleFromJs');
        } else if (e.key === 'Escape') {
            // Document-level so it closes even when the search input never got focus.
            dotNetRef.invokeMethodAsync('CloseFromJs');
        }
    };
    // Capture phase + non-passive so preventDefault reliably beats the browser's
    // own reserved Ctrl+K/Cmd+K (focus address bar) handling in some browsers.
    document.addEventListener('keydown', searchShortcutHandler, { capture: true, passive: false });
};

window.unregisterSearchShortcut = () => {
    if (searchShortcutHandler) {
        document.removeEventListener('keydown', searchShortcutHandler, { capture: true });
        searchShortcutHandler = null;
    }
};

let addendumModalRef = null;

window.registerAddendumModal = (dotNetRef) => {
    addendumModalRef = dotNetRef;
};

window.unregisterAddendumModal = () => {
    addendumModalRef = null;
};

// Called via onclick from raw HTML emitted by MarkdownContent for (--DOD-x--) markers.
window.requestAddendum = (id) => {
    addendumModalRef?.invokeMethodAsync('Show', id);
};

let personModalRef = null;

window.registerPersonModal = (dotNetRef) => {
    personModalRef = dotNetRef;
};

window.unregisterPersonModal = () => {
    personModalRef = null;
};

// Called via onclick from raw HTML emitted by MarkdownContent for detected person mentions.
window.requestPerson = (name) => {
    personModalRef?.invokeMethodAsync('Show', name);
};

window.scrollToId = (id) => {
    document.getElementById(id)?.scrollIntoView({ behavior: 'smooth', block: 'start' });
};

// Tracks scroll position over an article: reports which h2 is currently under the
// sticky header and how far through the article the viewport has scrolled.
let readingScrollHandler = null;
let readingRaf = null;
let readingProgressPending = false;
let readingLastActiveId = null;

function scrollActiveTocLinkIntoView(id) {
    if (!id) return;
    const link = document.querySelector(`.toc-links a[href="#${id}"]`);
    link?.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
}

window.initReadingProgress = (dotNetRef, articleSelector) => {
    window.disposeReadingProgress();
    readingLastActiveId = null;

    const compute = () => {
        readingRaf = null;
        const article = document.querySelector(articleSelector);
        if (!article) return;

        // Progress = how far scrolled past the article's top, normalized to the
        // range that actually needs scrolling. Using viewport-overlap instead (how
        // much of the article the viewport already covers at rest) gave a nonzero
        // reading - e.g. 28% - the instant the page loaded, before any scrolling.
        const rect = article.getBoundingClientRect();
        const articleTop = rect.top + window.scrollY;
        const articleHeight = article.scrollHeight || 1;
        const scrollableRange = Math.max(1, articleHeight - window.innerHeight);
        const scrolled = window.scrollY - articleTop;
        const percent = Math.max(0, Math.min(100, Math.round((scrolled / scrollableRange) * 100)));

        let activeId = null;
        const probe = window.scrollY + 140;
        const headings = [...article.querySelectorAll('h2[id], .task-box[id]')]
            .filter((h) => h.matches('h2') || document.querySelector(`.toc-links a[href="#${h.id}"]`));
        headings.forEach((h) => {
            if (h.offsetTop <= probe) activeId = h.id;
        });
        if (!activeId && headings.length > 0) activeId = headings[0].id;

        if (activeId !== readingLastActiveId) {
            readingLastActiveId = activeId;
            scrollActiveTocLinkIntoView(activeId);
        }

        // Guard against overlapping calls: a scroll-heavy session can trigger a new
        // frame before the previous invocation's server round-trip (including its DB
        // writes) has finished, and firing another one concurrently crashes the shared
        // per-circuit DbContext ("a second operation was started on this context
        // instance before a previous operation completed").
        if (readingProgressPending) return;
        readingProgressPending = true;
        dotNetRef.invokeMethodAsync('OnReadingProgress', activeId, percent)
            .finally(() => { readingProgressPending = false; });
    };

    readingScrollHandler = () => {
        if (readingRaf) return;
        readingRaf = requestAnimationFrame(compute);
    };

    window.addEventListener('scroll', readingScrollHandler, { passive: true });
    window.addEventListener('resize', readingScrollHandler);
    compute();
};

window.disposeReadingProgress = () => {
    if (readingScrollHandler) {
        window.removeEventListener('scroll', readingScrollHandler);
        window.removeEventListener('resize', readingScrollHandler);
        readingScrollHandler = null;
    }
    if (readingRaf) {
        cancelAnimationFrame(readingRaf);
        readingRaf = null;
    }
};

// Apply saved theme on load
(function () {
    const saved = localStorage.getItem('tobiso-theme');
    if (saved && saved !== 'system') {
        document.documentElement.setAttribute('data-theme', saved);
    }
})();

// Cookie consent (Google Analytics). gtag.js is only injected after consent (loadAnalytics in
// App.razor's <head>); declining - also later, via "Nastavení cookies" - switches it off again and
// removes the _ga cookies it set.
window.getCookieConsent = () => {
    try {
        return localStorage.getItem('tobiso-cookie-consent');
    } catch (e) {
        return null;
    }
};

window.acceptCookieConsent = () => {
    try { localStorage.setItem('tobiso-cookie-consent', 'accepted'); } catch (e) { /* ignore */ }
    window.loadAnalytics?.();
};

window.declineCookieConsent = () => {
    try { localStorage.setItem('tobiso-cookie-consent', 'declined'); } catch (e) { /* ignore */ }
    if (window.GA_MEASUREMENT_ID) window['ga-disable-' + window.GA_MEASUREMENT_ID] = true;
    window.gtag?.('consent', 'update', { analytics_storage: 'denied' });
    // Remove Google Analytics cookies (_ga, _ga_<id>) on this host and its parent domains.
    const parts = location.hostname.split('.');
    const domains = [''];
    for (let i = 0; i < parts.length - 1; i++) domains.push('.' + parts.slice(i).join('.'));
    document.cookie.split(';').map(c => c.split('=')[0].trim()).filter(n => n === '_ga' || n.startsWith('_ga_') || n === '_gid')
        .forEach(name => domains.forEach(d =>
            document.cookie = `${name}=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/${d ? '; domain=' + d : ''}`));
};

// Difficulty rating (PostDetail "Jak těžký je tento článek?"): a stable per-browser
// id lets the API dedupe votes server-side, and the post's own vote is cached
// locally so a refresh shows results instead of the vote buttons again.
window.getDeviceId = () => {
    try {
        let id = localStorage.getItem('tobiso-device-id');
        if (!id) {
            id = crypto.randomUUID();
            localStorage.setItem('tobiso-device-id', id);
        }
        return id;
    } catch (e) {
        // localStorage is unavailable (private browsing, blocked site data, etc). Fall back to a
        // random id generated fresh each call rather than a fixed string - a fixed fallback would
        // make every such visitor share one bucket, so one person exhausting it locks out everyone
        // else on the fallback path too. This value won't persist across reloads, but that's better
        // than a shared quota.
        return crypto.randomUUID();
    }
};

window.getDifficultyVote = (postId) => {
    try { return localStorage.getItem(`tobiso-difficulty-${postId}`); } catch (e) { return null; }
};

window.setDifficultyVote = (postId, rating) => {
    try { localStorage.setItem(`tobiso-difficulty-${postId}`, String(rating)); } catch (e) { /* ignore */ }
};

// PostDetail toolbar "Sdílet" button. Bound as a genuine DOM click listener - NOT a Blazor
// @onclick - because navigator.share()/navigator.clipboard.writeText() require the browser's
// transient user-activation, which an @onclick would already have spent by the time its
// server round-trip returns and invokes this via JS interop (both APIs then reject with
// NotAllowedError). Calling them directly from the real click event keeps the activation
// intact; .NET is only invoked afterwards to show feedback for the clipboard-fallback case,
// which needs no activation. data-share-url/title are refreshed by Blazor on every render
// (post navigation swaps them), so this only needs to bind once per button element.
window.bindSharePost = (dotNetRef) => {
    const btn = document.getElementById('share-post-btn');
    if (!btn || btn.dataset.shareBound === '1') return;
    btn.dataset.shareBound = '1';

    btn.addEventListener('click', async () => {
        const url = btn.dataset.shareUrl;
        const title = btn.dataset.shareTitle;
        if (!url) return;

        if (navigator.share) {
            try {
                await navigator.share({ title, url });
                return;
            } catch (e) {
                if (e?.name === 'AbortError') return; // user closed the share sheet
                // Fall through to clipboard copy for other failures.
            }
        }

        try {
            await navigator.clipboard.writeText(url);
            dotNetRef.invokeMethodAsync('OnShareResult', true);
        } catch (e) {
            dotNetRef.invokeMethodAsync('OnShareResult', false);
        }
    });
};
window.isMobileViewport = () => window.matchMedia('(max-width: 640px)').matches;

// Saves a .NET stream (DotNetStreamReference) to the user's disk via a temporary blob link.
window.downloadFileFromStream = async (fileName, streamRef) => {
    const buffer = await streamRef.arrayBuffer();
    const url = URL.createObjectURL(new Blob([buffer], { type: 'application/json' }));
    const a = document.createElement('a');
    a.href = url;
    a.download = fileName;
    document.body.appendChild(a);
    a.click();
    a.remove();
    URL.revokeObjectURL(url);
};

// Read-aloud ("Poslech") via the browser's speech synthesis. Long text is split into
// sentence-sized chunks because Chrome silently cuts off long utterances.
let speechToken = 0;

window.stopSpeech = () => {
    speechToken++;
    if ('speechSynthesis' in window) window.speechSynthesis.cancel();
};

window.startSpeech = (selector, dotnetRef) => {
    if (!('speechSynthesis' in window)) return false;
    const root = document.querySelector(selector);
    if (!root) return false;

    const clone = root.cloneNode(true);
    clone.querySelectorAll('script, style, svg, math, .katex-mathml, .table-scroll-wrapper, pre, button').forEach(e => e.remove());
    const text = (clone.innerText || clone.textContent || '').replace(/\s+/g, ' ').trim();
    if (!text) return false;

    const chunks = [];
    for (const sentence of text.match(/[^.!?]+[.!?]*\s*/g) || [text]) {
        const last = chunks.length - 1;
        if (last >= 0 && chunks[last].length + sentence.length < 200) chunks[last] += sentence;
        else chunks.push(sentence);
    }

    window.speechSynthesis.cancel();
    const token = ++speechToken;
    const voice = window.speechSynthesis.getVoices().find(v => v.lang && v.lang.toLowerCase().startsWith('cs'));
    const finish = () => {
        if (token !== speechToken) return;
        dotnetRef?.invokeMethodAsync('OnSpeechEnded').catch(() => { });
    };

    chunks.forEach((chunk, i) => {
        const u = new SpeechSynthesisUtterance(chunk.trim());
        u.lang = voice?.lang || 'cs-CZ';
        if (voice) u.voice = voice;
        if (i === chunks.length - 1) u.onend = finish;
        u.onerror = e => { if (e.error !== 'canceled' && e.error !== 'interrupted') finish(); };
        window.speechSynthesis.speak(u);
    });
    return true;
};
