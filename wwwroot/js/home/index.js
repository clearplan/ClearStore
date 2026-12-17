import Loader from '/js/utils/cp/loader.js';
import { wireSearch } from '/js/utils/fuzzy.js';

class Home {
    constructor() {
        this.loader = new Loader();
        this.loader.open();

        // products
        this.products = Array.from(document.querySelectorAll('[data-product]'));

        // apparel filters
        this.genders = Array.from(document.querySelectorAll('[data-gender]'));

        if (this.genders) {
            this.genders.forEach(checkbox => {
                checkbox.addEventListener('change', () => {
                    this.filterProducts();
                });
            });
        }

        // search (typo tolerant) combined with the gender filter
        const searchBox = document.querySelector('[data-store-search]');
        this.search = searchBox ? wireSearch({ input: searchBox, items: this.products, onChange: () => this.filterProducts() }) : null;

        // order has been completed
        this.orderComplete = document.querySelector('[data-order-complete]');

        if (this.orderComplete) {
            this.orderComplete.showModal();
        }

        window.addEventListener('load', this.loader.close());
    }

    filterProducts() {
        const selectedGenderTypes = this.genders
            .filter(d => d.checked)
            .map(d => +d.value);
        const filterByGender = this.genders.length > 0;

        let shown = 0;
        this.products.forEach(product => {
            const genderType = +product.getAttribute('data-gender-type');
            const genderOk = !filterByGender || selectedGenderTypes.includes(genderType);
            const searchOk = !this.search || this.search.matches.has(product);

            product.style.display = genderOk && searchOk ? 'block' : 'none';
            product.style.order = this.search && this.search.query.trim() ? -(this.search.scores.get(product) || 0) : 0;   // best matches first
            if (genderOk && searchOk) shown++;
        });

        const empty = document.querySelector('[data-store-empty]');
        if (empty) empty.hidden = shown > 0 || this.products.length === 0;
    }

    async getData(id) {
        try {
            const response = await fetch(`/api/apiproducts/product/${id}`, {
                method: 'GET',
                headers: {
                    'Accept': 'application/json'
                }
            });

            if (!response.ok) {
                throw new Error(`Error: ${response.status}`);
            }

            const product = await response.json();
            this.productDetails = product;

            this.loadPreview.call(this);
        }
        catch (error) {
            console.error(`Error: ${error.message}`);
        }
    }
}

new Home();