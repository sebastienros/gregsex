// Browser helpers of the GregsEx playground: URL fragment state, clipboard, theme sync, and overlay editor scroll sync.

export function readHash() {
    return location.hash;
}

export function writeHash(hash) {
    history.replaceState(null, '', '#' + hash);
}

export function currentUrl() {
    return location.href;
}

export async function copyText(text) {
    try {
        await navigator.clipboard.writeText(text);
        return true;
    } catch {
        return false;
    }
}

export function isWide() {
    return matchMedia('(min-width: 1100px)').matches;
}

export function markReady() {
    try {
        return performance.measure('gregsex-ready', 'gregsex-start').duration;
    } catch {
        return 0;
    }
}

function currentTheme() {
    return document.documentElement.dataset.theme || (matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light');
}

export function toggleTheme() {
    const next = currentTheme() === 'dark' ? 'light' : 'dark';
    document.documentElement.dataset.theme = next;
    try { localStorage.setItem('gregsex-theme', next); } catch { }
    return next;
}

// Keep the highlighted layer aligned with the transparent textarea via CSS variables so Blazor DOM updates preserve scroll.
export function attachEditor(editor) {
    const textarea = editor.querySelector('textarea');
    if (!textarea) {
        return;
    }

    const sync = () => {
        editor.style.setProperty('--scroll-x', textarea.scrollLeft + 'px');
        editor.style.setProperty('--scroll-y', textarea.scrollTop + 'px');
    };
    textarea.addEventListener('scroll', sync, { passive: true });
    textarea.addEventListener('input', sync);
    sync();
}
