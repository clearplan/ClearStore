// Small typo-tolerant search used by the store and the admin lists (no dependencies).
// A query matches an item when EVERY query word matches some word of the item's text, either exactly,
// as a prefix/substring, or within a small edit distance (so "sweter", "cardigon" or "bleu" still find things).

const norm = s => (s ?? '').toString().normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase();
export const words = s => norm(s).split(/[^a-z0-9]+/).filter(Boolean);

function within(a, b, max) {
    if (Math.abs(a.length - b.length) > max) return false;
    let prev = Array.from({ length: b.length + 1 }, (_, i) => i);
    for (let i = 1; i <= a.length; i++) {
        const cur = [i];
        let best = i;
        for (let j = 1; j <= b.length; j++) {
            cur[j] = Math.min(prev[j] + 1, cur[j - 1] + 1, prev[j - 1] + (a[i - 1] === b[j - 1] ? 0 : 1));
            if (cur[j] < best) best = cur[j];
        }
        if (best > max) return false;
        prev = cur;
    }
    return prev[b.length] <= max;
}

const allowance = len => (len <= 3 ? 0 : len <= 6 ? 1 : 2);

// score of one query word against a list of item words (0 = no match)
function tokenScore(token, itemWords) {
    let best = 0;
    const max = allowance(token.length);
    for (const w of itemWords) {
        if (w === token) return 4;
        if (w.startsWith(token)) best = Math.max(best, 3);
        else if (token.length >= 3 && w.includes(token)) best = Math.max(best, 2);
        else if (max > 0 && (within(token, w, max) || (w.length > token.length && within(token, w.slice(0, token.length), max)))) best = Math.max(best, 1);
    }
    return best;
}

/** Returns a function text -> score (0 when it doesn't match). An empty query matches everything. */
export function matcher(query) {
    const tokens = words(query);
    return text => {
        if (tokens.length === 0) return 1;
        const itemWords = words(text);
        let total = 0;
        for (const t of tokens) {
            const s = tokenScore(t, itemWords);
            if (s === 0) return 0;
            total += s;
        }
        return total;
    };
}

/** Wire a search box to a list. `items` are elements; `getText(el)` returns their searchable text; `apply()` runs after each change. */
export function wireSearch({ input, items, getText = el => el.dataset.search || el.textContent, onChange }) {
    const cache = new Map(items.map(el => [el, getText(el)]));
    const state = { matches: new Set(items), query: '' };
    let timer;
    const run = (notify = true) => {
        const m = matcher(input.value);
        state.query = input.value;
        state.matches = new Set(items.filter(el => m(cache.get(el)) > 0));
        if (notify && onChange) onChange(state);
    };
    input.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(run, 80); });
    run(false);   // initial state only: callers apply their own filters once everything is set up
    return state;
}
