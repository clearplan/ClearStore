import { wireSearch } from '/js/utils/fuzzy.js';

// Count sheet: filter + edit-in-place. Every change is a small, validated API call (see ApiStockController).
const root = document.querySelector('[data-count-sheet]');
const rows = [...root.querySelectorAll('[data-line]')];
const groups = [...root.querySelectorAll('tbody[data-group]')];
const status = document.querySelector('[data-status-msg]');
const search = document.querySelector('[data-search-box]');
const officeSel = document.querySelector('[data-office-filter]');
let chip = 'all';

const say = (msg, bad) => { status.textContent = msg; status.className = 'stock-msg ' + (bad ? 'bad' : 'good'); clearTimeout(say.t); say.t = setTimeout(() => status.textContent = '', 4000); };

async function api(path, body, method = 'POST') {
    const r = await fetch('/api/stock/' + path, { method, headers: { 'Content-Type': 'application/json', Accept: 'application/json' }, body: body ? JSON.stringify(body) : undefined });
    let json = null; try { json = await r.json(); } catch { }
    return { ok: r.ok, status: r.status, json };
}

function paint(line, res) {
    line.dataset.status = res.status;
    const badge = line.querySelector('[data-badge]');
    badge.textContent = res.label; badge.className = 'stock-badge ' + res.status;
    line.classList.toggle('is-discontinued', res.isDiscontinued);
    const q = line.querySelector('[data-qty]');
    if (q && res.quantity != null) { q.value = res.quantity; q.dataset.original = res.quantity; }
    const t = line.querySelector('[data-threshold]');
    if (t) { t.value = res.threshold ?? ''; t.dataset.original = res.threshold ?? ''; }
    applyFilters();
}

root.addEventListener('change', async e => {
    const line = e.target.closest('[data-line]'); if (!line) return;
    const id = +line.dataset.id; const el = e.target;
    let res;
    if (el.matches('[data-qty]')) {
        const v = el.value.trim();
        if (!/^\d+$/.test(v)) { say('Enter a whole number, 0 or more.', true); el.value = el.dataset.original; return; }
        res = await api('set', { id, quantity: +v, expected: el.dataset.original === '' ? null : +el.dataset.original });
        if (res.status === 409) { say(res.json.error, true); el.value = res.json.quantity ?? el.dataset.original; el.dataset.original = el.value; return; }
    } else if (el.matches('[data-threshold]')) {
        const v = el.value.trim();
        if (v !== '' && !/^\d+$/.test(v)) { say('Enter a whole number or leave blank for the default.', true); el.value = el.dataset.original; return; }
        res = await api('threshold', { id, value: v === '' ? null : +v });
    } else if (el.matches('[data-disc]')) {
        res = await api('discontinued', { id, value: el.checked });
    } else if (el.matches('[data-avail]')) {
        res = await api('available', { id, value: el.checked });
    } else return;

    if (!res.ok) { say(res.json?.error || 'Could not save.', true); return; }
    paint(line, res.json); line.classList.add('saved'); setTimeout(() => line.classList.remove('saved'), 900);
    say('Saved.');
});

// Enter moves down the quantity column like a spreadsheet
root.addEventListener('keydown', e => {
    if (e.key !== 'Enter' || !e.target.matches('[data-qty],[data-threshold]')) return;
    e.preventDefault();
    const kind = e.target.matches('[data-qty]') ? '[data-qty]' : '[data-threshold]';
    const all = [...root.querySelectorAll(kind)].filter(x => x.offsetParent);
    e.target.blur();
    all[all.indexOf(e.target) + 1]?.focus();
});

// ---- filters ----
const state = wireSearch({ input: search, items: rows, onChange: () => applyFilters() });
function applyFilters() {
    const office = officeSel.value;
    for (const line of rows) {
        const st = line.dataset.status;
        const chipOk = chip === 'all' || (chip === 'attention' && ['low', 'out', 'negative'].includes(st)) || (chip === 'negative' && st === 'negative') ||
            (chip === 'discontinued' && st === 'discontinued') || (chip === 'hidden' && line.dataset.shown === 'false');
        const officeOk = !office || line.dataset.office === office;
        line.hidden = !(state.matches.has(line) && chipOk && officeOk);
    }
    let shown = 0;
    for (const g of groups) {
        const any = rows.some(l => l.dataset.group === g.dataset.group && !l.hidden);
        g.hidden = !any; if (any) shown++;
    }
    document.querySelector('[data-empty]').hidden = rows.some(l => !l.hidden);
}
officeSel.addEventListener('change', applyFilters);
document.querySelectorAll('[data-chip]').forEach(b => b.addEventListener('click', () => {
    chip = b.dataset.chip;
    document.querySelectorAll('[data-chip]').forEach(x => x.classList.toggle('filled', x === b));
    document.querySelectorAll('[data-chip]').forEach(x => x.classList.toggle('blue', x === b));
    document.querySelectorAll('[data-chip]').forEach(x => x.classList.toggle('gray', x !== b));
    applyFilters();
}));
applyFilters();
