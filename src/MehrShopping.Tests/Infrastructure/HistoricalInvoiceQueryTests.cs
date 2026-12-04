using FluentAssertions;
using MehrShopping.Application.Services.Invoice.Queries;
using MehrShopping.Infrastructure.Repositories;

namespace MehrShopping.Tests.Infrastructure
{
    public class HistoricalInvoiceQueryTests
    {
        [Fact]
        public async Task HistoricalInvoiceList_Includes_SoftDeletedProduct()
        {
            using var db = new TestDatabase();
            await using var context = db.CreateContext();
            var (_, product, _) = await TestContextFactory.SeedAsync(context, 0);

            // Soft-delete the product; the invoice and its line item must survive.
            context.Remove(product);
            await context.SaveChangesAsync();

            // The narrow historical query bypasses the Product filter and still shows the item.
            var repo = new InvoiceRepository(context);
            var result = await repo.GetInvoiceListAsync(new InvoiceListRequest());

            result.Value.Should().NotBeEmpty();
            result.Value.Single(i => i.CustomerNationalCode == "1234567890").InvoiceItemList
                .Should()
                .ContainSingle(item => item.ProductName == "Widget",
                    "the soft-deleted product's line item remains accessible in historical invoices");
        }

        [Fact]
        public async Task NormalProductCatalogQuery_Excludes_SoftDeletedProduct()
        {
            using var db = new TestDatabase();
            await using var context = db.CreateContext();
            var (_, product, _) = await TestContextFactory.SeedAsync(context, 0);
            context.Remove(product);
            await context.SaveChangesAsync();

            // Query from a fresh context, as production request-scoped contexts do:
            // no tracked entities, so the global filter is exercised end to end.
            await using var freshContext = db.CreateContext();
            var repo = new ProductRepository(freshContext);
            (await repo.GetByNameAsync("Widget")).Should().BeNull("normal catalog queries must not surface a deleted product");
            (await repo.GetByIdAsync(product.Id)).Should().BeNull();
        }
    }
}
