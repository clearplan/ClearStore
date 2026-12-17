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
