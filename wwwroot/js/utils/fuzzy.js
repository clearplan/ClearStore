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

// typo allowance by word length: none up to 3 letters, 1 for 4-7, 2 for 8+ (applied to the name only, so "golf" no longer matches "gold" in a description)
const allowance = len => (len <= 3 ? 0 : len <= 7 ? 1 : 2);

// score of one query word against a list of item words (0 = no match). `fuzzy` allows typos.
function tokenScore(token, itemWords, fuzzy) {
    let best = 0;
    const max = fuzzy ? allowance(token.length) : 0;
    for (const w of itemWords) {
        if (w === token) return 4;
        if (w.startsWith(token)) best = Math.max(best, 3);
        else if (token.length >= 3 && w.includes(token)) best = Math.max(best, 2);
        else if (max > 0 && (within(token, w, max) || (w.length > token.length && within(token, w.slice(0, token.length), max)))) best = Math.max(best, 1);
    }
    return best;
}

/**
 * Returns a function (text, nameText?) -> score (0 when it doesn't match). An empty query matches everything.
 * Every query word must match. Typos are tolerated only in the name; the rest of the text (description, gender...) must
 * match exactly, as a prefix, or as part of a word. A word found in the name scores double, so name matches sort first.
 */
export function matcher(query) {
    const tokens = words(query);
    return (text, nameText) => {
        if (tokens.length === 0) return 1;
        const itemWords = words(text);
        const nameWords = nameText ? words(nameText) : null;
        let total = 0;
        for (const t of tokens) {
            const inName = nameWords ? tokenScore(t, nameWords, true) : 0;
            const inText = tokenScore(t, itemWords, !nameWords);   // no name given: whole text is the name-like field
            const s = Math.max(inName * 2, inText);
            if (s === 0) return 0;
            total += s;
        }
        return total;
    };
}

/** Wire a search box to a list. `getName(el)` (optional) is the part of the text where typos are tolerated and matches rank higher. */
export function wireSearch({ input, items, getText = el => el.dataset.search || el.textContent, getName = el => el.dataset.name, onChange }) {
    const cache = new Map(items.map(el => [el, [getText(el), getName(el)]]));
    const state = { matches: new Set(items), scores: new Map(), query: '' };
    let timer;
    const run = (notify = true) => {
        const m = matcher(input.value);
        state.query = input.value;
        state.scores = new Map();
        state.matches = new Set();
        for (const el of items) {
            const [text, name] = cache.get(el);
            const score = m(text, name);
            if (score > 0) { state.matches.add(el); state.scores.set(el, score); }
        }
        if (notify && onChange) onChange(state);
    };
    input.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(run, 80); });
    run(false);
    return state;
}
