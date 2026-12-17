import CP from '../js/utils/cp/cp.js';

class App {
    constructor() {
        this.cp = new CP();
        this.cp.postGuard();

        // layout
        this.layout = document.querySelector('[data-layout]');
        this.layoutHeader = document.querySelector('[data-layout-header]');
        this.layoutViewport = document.querySelector('[data-layout-viewport]');
        this.layoutSidebar = document.querySelector('[data-layout-sidebar]')

        // controllers
        this.toggleLayoutSidebarButton = document.querySelector('[data-toggle-layout-sidebar]');

        this.init();
    }

    init() {
        this.toggleLayoutSidebarButton.addEventListener('click', () => {
            this.layout.classList.toggle('collapsed');
        });
    }
}

new App();

// Dialog helper: <button data-open-dialog="#id"> opens <dialog id="id" class="app-dialog">; [data-close-dialog] or a click on the backdrop closes it.
document.addEventListener('click', e => {
    const opener = e.target.closest('[data-open-dialog]');
    if (opener) {
        const d = document.querySelector(opener.dataset.openDialog);
        if (d && !d.open) { d.showModal(); d.querySelector('[autofocus], input:not([type=hidden]):not([type=checkbox]), select, button')?.focus(); }
        return;
    }
    if (e.target.closest('[data-close-dialog]')) { e.target.closest('dialog')?.close(); return; }
    if (e.target.matches('dialog.app-dialog')) {          // backdrop click
        const r = e.target.getBoundingClientRect();
        if (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom) e.target.close();
    }
});


// Confirmation dialog: any <form data-confirm="..."> or submit button with data-confirm asks first, in a dialog (not a browser pop-up).
(function () {
    let dlg;
    function ensure() {
        if (dlg) return dlg;
        dlg = document.createElement('dialog');
        dlg.className = 'app-dialog';
        dlg.innerHTML = '<div class="dlg-head"><h3 data-confirm-title>Please confirm</h3></div><div class="dlg-body"><p data-confirm-text style="margin:0"></p></div>' +
            '<div class="dlg-foot"><button type="button" class="cp-button gray" data-confirm-no>Cancel</button><button type="button" class="cp-button filled blue" data-confirm-yes>Yes, continue</button></div>';
        document.body.appendChild(dlg);
        return dlg;
    }
    document.addEventListener('submit', e => {
        const form = e.target;
        const message = e.submitter?.dataset.confirm || form.dataset.confirm;
        if (!message || form.dataset.confirmed === 'true') { delete form.dataset.confirmed; return; }
        e.preventDefault();
        e.stopImmediatePropagation();           // keeps the page's "please wait" overlay from starting
        const d = ensure();
        d.querySelector('[data-confirm-text]').textContent = message;
        const submitter = e.submitter;
        const yes = d.querySelector('[data-confirm-yes]'), no = d.querySelector('[data-confirm-no]');
        const done = ok => { d.close(); yes.onclick = no.onclick = null; if (ok) { form.dataset.confirmed = 'true'; form.requestSubmit(submitter ?? undefined); } };
        yes.onclick = () => done(true);
        no.onclick = () => done(false);
        d.showModal();
        no.focus();
    }, true);
})();
