// Size x colour stock grid for one product, one grid per office. All edits are small API calls to /api/stock.
const data = JSON.parse(document.getElementById('matrixData').textContent);
const host = document.querySelector('[data-matrix]');
const optionsRegion = document.querySelector('[data-options-region]');
const optionsTable = document.querySelector('[data-options]');
const statusEl = document.querySelector('[data-status-msg]');

const sizeName = id => data.sizes.find(s => s.id === id)?.name ?? '–';
const colorName = id => data.colors.find(c => c.id === id)?.name ?? '–';
const key = (s, c, o) => `${s ?? 0}|${c ?? 0}|${o}`;
const esc = s => String(s ?? '').replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));

const say = (msg, bad) => { statusEl.textContent = msg; statusEl.className = 'stock-msg ' + (bad ? 'bad' : 'good'); clearTimeout(say.t); say.t = setTimeout(() => statusEl.textContent = '', 4500); };
async function api(path, body, method = 'POST') {
    const r = await fetch('/api/stock/' + path, { method, headers: { 'Content-Type': 'application/json', Accept: 'application/json' }, body: body ? JSON.stringify(body) : undefined });
    let json = null; try { json = await r.json(); } catch { }
    return { ok: r.ok, status: r.status, json };
}

// ---- state ----
const byCell = new Map();      // first row for each size/colour/office (duplicates are flagged)
const dupIds = new Set();
function index() {
    byCell.clear(); dupIds.clear();
    for (const r of data.rows) {
        const k = key(r.sizeId, r.colorId, r.officeId);
        if (byCell.has(k)) dupIds.add(r.id); else byCell.set(k, r);
    }
}
const sizeAxis = []; const colorAxis = [];
function seedAxes() {
    const addUnique = (arr, v) => { if (!arr.includes(v)) arr.push(v); };
    // keep the catalogue's own order
    for (const s of data.sizes) if (data.rows.some(r => r.sizeId === s.id)) addUnique(sizeAxis, s.id);
    for (const c of data.colors) if (data.rows.some(r => r.colorId === c.id)) addUnique(colorAxis, c.id);
    if (data.rows.some(r => r.sizeId == null)) sizeAxis.unshift(0);
    if (data.rows.some(r => r.colorId == null)) colorAxis.unshift(0);
    if (sizeAxis.length === 0) sizeAxis.push(0);     // one-size / non-apparel product
    if (colorAxis.length === 0) colorAxis.push(0);
}

// ---- rendering ----
function render() {
    const focusKey = document.activeElement?.dataset?.key;
    const parts = [];
    for (const office of data.offices) {
        parts.push(`<section class="grid-office"><h3>${esc(office.name)} ${office.vendor ? '<small>(vendor &ndash; ships direct; not counted)</small>' : ''}</h3>`);
        parts.push('<table class="stock-grid"><thead><tr><th class="row-head"></th>');
        for (const c of colorAxis) parts.push(`<th>${c ? esc(colorName(c)) : (data.isApparel ? '–' : 'Quantity')}</th>`);
        parts.push('</tr></thead><tbody>');
        for (const s of sizeAxis) {
            parts.push(`<tr><th class="row-head">${s ? esc(sizeName(s)) : (data.isApparel ? '–' : '')}</th>`);
            for (const c of colorAxis) {
                const k = key(s || null, c || null, office.id), row = byCell.get(k);
                if (row) {
                    const dup = [...dupIds].some(id => { const d = data.rows.find(r => r.id === id); return key(d.sizeId, d.colorId, d.officeId) === k; });
                    if (office.vendor)
                        parts.push(`<td class="vendor-cell"><label class="cp-check" title="${esc(row.discontinued ? 'Discontinued (restore it in Variant options)' : row.available ? 'Available from the vendor' : 'Not available')}"><input type="checkbox" data-key="${k}" data-act="avail" data-id="${row.id}" ${row.available ? 'checked' : ''} ${row.discontinued ? 'disabled' : ''} aria-label="Available"/></label></td>`);
                    else
                        parts.push(`<td><input class="cell st-${row.status} ${dup ? 'dup' : ''}" data-key="${k}" data-act="qty" data-id="${row.id}" data-original="${row.quantity ?? ''}" value="${row.quantity ?? ''}" inputmode="numeric" title="${esc(row.label)}${dup ? ' – duplicate rows exist, see Variant options' : ''}"/></td>`);
                } else if (office.vendor) {
                    parts.push(`<td><button type="button" class="add-cell" data-key="${k}" data-act="add-vendor" data-s="${s}" data-c="${c}" data-o="${office.id}" title="Start offering this size/color from the vendor">＋</button></td>`);
                } else {
                    parts.push(`<td><input class="cell add-cell" data-key="${k}" data-act="add" data-s="${s}" data-c="${c}" data-o="${office.id}" placeholder="–" inputmode="numeric" title="Type a count to start stocking this"/></td>`);
                }
            }
            parts.push('</tr>');
        }
        parts.push('</tbody></table></section>');
    }

    // add size / colour
    const freeSizes = data.sizes.filter(s => !sizeAxis.includes(s.id)), freeColors = data.colors.filter(c => !colorAxis.includes(c.id));
    parts.push('<div class="hstack gap-md" style="flex-wrap:wrap;margin-bottom:1.5rem">');
    if (data.isApparel || sizeAxis.some(x => x)) parts.push(`<select class="cp-field" data-add-axis="size"><option value="">Add a size&hellip;</option>${freeSizes.map(s => `<option value="${s.id}">${esc(s.name)}</option>`).join('')}</select>`);
    parts.push(`<select class="cp-field" data-add-axis="color"><option value="">Add a color&hellip;</option>${freeColors.map(c => `<option value="${c.id}">${esc(c.name)}</option>`).join('')}</select>`);
    parts.push('</div>');
    host.innerHTML = parts.join('');
    if (focusKey) host.querySelector(`[data-key="${CSS.escape(focusKey)}"]`)?.focus();
    renderOptions();
}

function renderOptions() {
    optionsRegion.hidden = data.rows.length === 0;
    const rows = [...data.rows].sort((a, b) => (sizeName(a.sizeId)).localeCompare(sizeName(b.sizeId)) || colorName(a.colorId).localeCompare(colorName(b.colorId)) || a.officeId - b.officeId);
    optionsTable.innerHTML = '<thead><tr><th>Size</th><th>Color</th><th>Office</th><th>Status</th><th style="width:7rem">Low at</th><th>Discontinued</th><th></th></tr></thead><tbody>' +
        rows.map(r => {
            const office = data.offices.find(o => o.id === r.officeId);
            return `<tr data-opt="${r.id}"><td>${esc(sizeName(r.sizeId))}</td><td>${esc(colorName(r.colorId))}</td><td>${esc(office?.name)}${dupIds.has(r.id) ? ' <span class="stock-badge negative">duplicate</span>' : ''}</td>
            <td><span class="stock-badge ${r.status}">${esc(r.label)}</span></td>
            <td>${office?.vendor ? '' : `<input class="cp-field stock-input" data-act="threshold" data-id="${r.id}" value="${r.threshold ?? ''}" data-original="${r.threshold ?? ''}" placeholder="${data.productThreshold ?? data.defaultThreshold}" inputmode="numeric"/>`}</td>
            <td><span class="cp-check"><input type="checkbox" data-act="disc" data-id="${r.id}" ${r.discontinued ? 'checked' : ''}/></span></td>
            <td><button type="button" class="cp-button compact gray" data-act="remove" data-id="${r.id}">Delete</button></td></tr>`;
        }).join('') + '</tbody>';
}

function apply(res) {
    const row = data.rows.find(r => r.id === res.id);
    if (!row) return;
    Object.assign(row, { quantity: res.quantity, threshold: res.threshold, discontinued: res.isDiscontinued, available: res.isAvailable, status: res.status, label: res.label });
}
const flash = el => { if (!el) return; el.classList.add('saved'); setTimeout(() => el.classList.remove('saved'), 900); };

// ---- events ----
async function onChange(e) {
    const el = e.target;
    if (el.matches('[data-add-axis]')) {
        const id = +el.value; if (!id) return;
        (el.dataset.addAxis === 'size' ? sizeAxis : colorAxis).push(id);
        if (el.dataset.addAxis === 'size' && sizeAxis[0] === 0 && !data.rows.some(r => r.sizeId == null)) sizeAxis.shift();
        if (el.dataset.addAxis === 'color' && colorAxis[0] === 0 && !data.rows.some(r => r.colorId == null)) colorAxis.shift();
        render(); return;
    }
    const act = el.dataset.act; if (!act) return;

    if (act === 'qty') {
        const v = el.value.trim();
        if (!/^\d+$/.test(v)) { say('Enter a whole number, 0 or more.', true); el.value = el.dataset.original; return; }
        const res = await api('set', { id: +el.dataset.id, quantity: +v, expected: el.dataset.original === '' ? null : +el.dataset.original });
        if (res.status === 409) { say(res.json.error, true); el.value = res.json.quantity ?? ''; el.dataset.original = el.value; return; }
        if (!res.ok) { say(res.json?.error || 'Could not save.', true); el.value = el.dataset.original; return; }
        apply(res.json); el.dataset.original = res.json.quantity;
        el.className = `cell st-${res.json.status} ${el.classList.contains('dup') ? 'dup' : ''}`; el.title = res.json.label; flash(el); say('Saved.'); renderOptions();
    } else if (act === 'add') {
        const v = el.value.trim(); if (v === '') return;
        if (!/^\d+$/.test(v)) { say('Enter a whole number, 0 or more.', true); el.value = ''; return; }
        const res = await api('add', { productId: data.productId, sizeId: +el.dataset.s || null, colorId: +el.dataset.c || null, officeId: +el.dataset.o, quantity: +v });
        if (!res.ok) { say(res.json?.error || 'Could not add.', true); el.value = ''; return; }
        data.rows.push({ id: res.json.id, sizeId: +el.dataset.s || null, colorId: +el.dataset.c || null, officeId: +el.dataset.o, quantity: res.json.quantity, threshold: null, discontinued: false, available: true, status: res.json.status, label: res.json.label });
        index(); render(); say('Added.');
    } else if (act === 'avail') {
        const res = await api('available', { id: +el.dataset.id, value: el.checked });
        if (!res.ok) { say(res.json?.error || 'Could not save.', true); el.checked = !el.checked; return; }
        apply(res.json); say('Saved.'); renderOptions();
    } else if (act === 'threshold') {
        const v = el.value.trim();
        if (v !== '' && !/^\d+$/.test(v)) { say('Enter a whole number or leave blank.', true); el.value = el.dataset.original; return; }
        const res = await api('threshold', { id: +el.dataset.id, value: v === '' ? null : +v });
        if (!res.ok) { say(res.json?.error || 'Could not save.', true); el.value = el.dataset.original; return; }
        apply(res.json); el.dataset.original = v; say('Saved.'); render();
    } else if (act === 'disc') {
        const res = await api('discontinued', { id: +el.dataset.id, value: el.checked });
        if (!res.ok) { say(res.json?.error || 'Could not save.', true); el.checked = !el.checked; return; }
        apply(res.json); say(res.json.isDiscontinued ? 'Discontinued.' : 'Restored.'); render();
    }
}

host.addEventListener('change', onChange);
optionsTable.addEventListener('change', onChange);

host.addEventListener('click', async e => {
    const el = e.target.closest('[data-act="add-vendor"]'); if (!el) return;
    const res = await api('add', { productId: data.productId, sizeId: +el.dataset.s || null, colorId: +el.dataset.c || null, officeId: +el.dataset.o });
    if (!res.ok) { say(res.json?.error || 'Could not add.', true); return; }
    data.rows.push({ id: res.json.id, sizeId: +el.dataset.s || null, colorId: +el.dataset.c || null, officeId: +el.dataset.o, quantity: null, threshold: null, discontinued: false, available: true, status: res.json.status, label: res.json.label });
    index(); render(); say('Added.');
});
optionsTable.addEventListener('click', async e => {
    const el = e.target.closest('[data-act="remove"]'); if (!el) return;
    if (!confirm('Delete this size/color line? (Only possible if it was never ordered.)')) return;
    const res = await api(`${el.dataset.id}`, null, 'DELETE');
    if (!res.ok) { say(res.json?.error || 'Could not delete.', true); return; }
    data.rows.splice(data.rows.findIndex(r => r.id === +el.dataset.id), 1); index(); render(); say('Deleted.');
});

// Enter acts like Tab-down in the grid
host.addEventListener('keydown', e => {
    if (e.key !== 'Enter' || !e.target.matches('input.cell')) return;
    e.preventDefault();
    const inputs = [...host.querySelectorAll('input.cell')];
    e.target.blur(); inputs[inputs.indexOf(e.target) + 1]?.focus();
});

index(); seedAxes(); render();
