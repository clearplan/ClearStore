import Loader from '/js/utils/cp/loader.js';
class CartDetails {
    constructor() {
        this.loader = new Loader();
        this.deleteButtons = Array.from(document.querySelectorAll('[data-delete]'));

        this.bindQuantity();

        this.deleteButtons.forEach(btn => {
            btn.addEventListener('click', e => {
                const id = +e.target.dataset.delete;
                this.deleteItem(id);
            });
        });
    }

    bindQuantity() {
        document.querySelectorAll('[data-qty]').forEach(input => {
            input.addEventListener('change', async () => {
                const id = input.dataset.qty;
                const err = document.querySelector(`[data-qty-error="${id}"]`);
                err.hidden = true;
                const res = await fetch(`/cart/item/${id}?quantity=${encodeURIComponent(input.value)}`, { method: 'PUT' });
                if (res.ok) {
                    location.reload();
                } else {
                    const body = await res.json().catch(() => ({}));
                    err.textContent = body.message || 'Could not update the quantity.';
                    err.hidden = false;
                    input.value = input.defaultValue;
                }
            });
        });
    }

    deleteItem(id) {
        let message = confirm(`Are you sure you want to delete this item from your cart?`);
        if (message == true) {
            this.loader.open();
            fetch(`/cart/item/${id}`, {
                method: 'DELETE'
            }).then(() => {
                location.reload();
            }).catch(err => {
                this.loader.close();
                console.error(`${err.message}`);
            });
            
        }
    }
}

new CartDetails();