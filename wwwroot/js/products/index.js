import { wireSearch } from '/js/utils/fuzzy.js';

const table = document.querySelector('[data-catalog]');
const rows = [...table.querySelectorAll('[data-row]')];
const status = document.querySelector('[data-status-msg]');
let chip = 'all';

const say = (msg, bad) => { status.textContent = msg; status.className = 'stock-msg ' + (bad ? 'bad' : 'good'); clearTimeout(say.t); say.t = setTimeout(() => status.textContent = '', 4000); };

const state = wireSearch({ input: document.querySelector('[data-search-box]'), items: rows, onChange: () => apply() });
function apply() {
    for (const r of rows) {
        const ok = chip === 'all' || (chip === 'shown' && r.dataset.shown === 'true') || (chip === 'hidden' && r.dataset.shown === 'false') ||
            (chip === 'apparel' && r.dataset.apparel === 'true') || (chip === 'non' && r.dataset.apparel === 'false') || (chip === 'attention' && r.dataset.attention === 'true');
        r.hidden = !(ok && state.matches.has(r));
    }
    document.querySelector('[data-empty]').hidden = rows.some(r => !r.hidden);
}
document.querySelectorAll('[data-chip]').forEach(b => b.addEventListener('click', () => {
    chip = b.dataset.chip;
    document.querySelectorAll('[data-chip]').forEach(x => { x.classList.toggle('filled', x === b); x.classList.toggle('blue', x === b); x.classList.toggle('gray', x !== b); });
    apply();
}));

// "In store" switch = the product master switch
table.addEventListener('change', async e => {
    const el = e.target.closest('[data-shown-switch]'); if (!el) return;
    const row = el.closest('[data-row]');
    const r = await fetch(`/api/apiproducts/product/update-visibility/${row.dataset.id}`, {
        method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(el.checked)
    });
    if (!r.ok) { el.checked = !el.checked; say('Could not change visibility.', true); return; }
    row.dataset.shown = el.checked ? 'true' : 'false';
    say(el.checked ? 'Now shown in the store.' : 'Hidden from the store.');
    apply();
});
apply();
