using ClearStore.Data;
using ClearStore.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Identity.Web;

namespace ClearStore.Controllers
{
    [Authorize(Policy = ClearStore.Security.Policies.Catalog)]
    [Route("product-offices")]
    public class ProductOfficesController : Controller
    {
        private readonly StoreContext _context;

        public ProductOfficesController(StoreContext context)
        {
            _context = context;
        }

        public IActionResult Index()
        {
            var productOffices = _context.ProductOffices.ToList();
            return View(productOffices);
        }


        [Route("create")]
        public async Task<IActionResult> Create()
        {
            return View();
        }


        [Route("create")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(int id, ProductOffice productOffice)
        {
            if (ModelState.IsValid)
            {
                await _context.ProductOffices.AddAsync(productOffice);
                await _context.SaveChangesAsync();
                return RedirectToAction(nameof(Index));
            }

            return View(productOffice);
        }


        [Route("edit/{id}")]
        public async Task<IActionResult> Edit(int id)
        {
            var productOffice = await _context.ProductOffices.FindAsync(id);

            return View(productOffice);
        }


        [Route("edit/{id}")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, ProductOffice form)
        {
            var office = await _context.ProductOffices.FindAsync(id);
            if (office == null) return NotFound();

            if (form.IsVendor && string.IsNullOrWhiteSpace(form.VendorEmail))
                ModelState.AddModelError(nameof(form.VendorEmail), "Enter the vendor's order email address (used when an order is approved).");

            if (!ModelState.IsValid)
            {
                form.Id = id;
                return View(form);
            }

            office.Location = form.Location;
            office.IsVendor = form.IsVendor;
            office.VendorEmail = form.IsVendor ? form.VendorEmail?.Trim() : null;
            office.Address = form.Address?.Trim();
            office.City = form.City?.Trim();
            office.State = form.State?.Trim();
            office.ZipCode = form.ZipCode?.Trim();
            office.Phone = form.Phone?.Trim();
            await _context.SaveChangesAsync();
            return RedirectToAction(nameof(Index));
        }
    }
}
