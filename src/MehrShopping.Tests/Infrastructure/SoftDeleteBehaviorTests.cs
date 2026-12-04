using FluentAssertions;
using MehrShopping.Application.Services.Invoice.Commands;
using MehrShopping.Application.Services.Products.Commands;
using MehrShopping.Domain.Entities;
using MehrShopping.Domain.Exceptions;
using MehrShopping.Infrastructure.Exceptions;
using MehrShopping.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace MehrShopping.Tests.Infrastructure
{
    public class SoftDeleteBehaviorTests
    {
        [Fact]
        public async Task Removing_IsSoftDeletable_ConvertsToRemove_UpdateAndSetsIsDeleted()
        {
            using var db = new TestDatabase();
            await using var context = db.CreateContext();
            var (_, product, _) = await TestContextFactory.SeedAsync(context, 0);

            var entry = context.Entry(product);
            context.Remove(product);
            entry.State.Should().Be(EntityState.Deleted, "the conversion to an update happens inside SaveChanges");

            await context.SaveChangesAsync();

            entry.State.Should().Be(EntityState.Unchanged, "a soft delete is persisted as an update, not a row deletion");
            (await context.Products.IgnoreQueryFilters().FirstAsync(p => p.Id == product.Id)).IsDeleted.Should().BeTrue();
        }

        [Fact]
        public async Task SoftDeletedEntity_RemainsInTheDatabase()
        {
            using var db = new TestDatabase();
            await using var context = db.CreateContext();
            var (_, product, _) = await TestContextFactory.SeedAsync(context, 0);

            context.Remove(product);
            await context.SaveChangesAsync();

            var stored = await context.Products.IgnoreQueryFilters().SingleOrDefaultAsync(p => p.Id == product.Id);
            stored.Should().NotBeNull("soft delete keeps the row");
            stored!.IsDeleted.Should().BeTrue();
        }

        [Fact]
        public async Task NormalQueries_ExcludeSoftDeletedEntities()
        {
            using var db = new TestDatabase();
            await using var context = db.CreateContext();
            var (_, product, _) = await TestContextFactory.SeedAsync(context, 0);
            var survivor = Product.Create("Other", 0);
            await context.AddAsync(survivor);
            await context.SaveChangesAsync();

            context.Remove(product);
            await context.SaveChangesAsync();

            var visible = await context.Products.ToListAsync();
            visible.Should().ContainSingle(p => p.Id == survivor.Id, "non-deleted products stay visible");
            visible.Should().NotContain(p => p.Id == product.Id, "soft-deleted products are filtered out");
            (await context.Products.IgnoreQueryFilters().SingleOrDefaultAsync(p => p.Id == product.Id)).Should().NotBeNull();
        }

        [Fact]
        public async Task EntityWithout_ISoftDeletable_IsPhysicallyDeleted()
        {
            using var db = new TestDatabase();
            await using var context = db.CreateContext();
            var (customer, _, _) = await TestContextFactory.SeedAsync(context, 0);

            context.Remove(customer);
            await context.SaveChangesAsync();

            // Customer does not implement ISoftDeletable, so the row is physically deleted.
            var customerCount = await context.Customers.IgnoreQueryFilters().CountAsync();
            customerCount.Should().Be(0);
        }

        [Fact]
        public async Task SoftDeletingProduct_DoesNotPhysicallyDelete_HistoricalInvoiceItems()
        {
            using var db = new TestDatabase();
            await using var context = db.CreateContext();
            var (_, product, _) = await TestContextFactory.SeedAsync(context, 0);
            var itemsBefore = await context.InvoiceItems.CountAsync();
            itemsBefore.Should().BeGreaterThan(0);

            context.Remove(product);
            await context.SaveChangesAsync();

            var itemsAfter = await context.InvoiceItems.CountAsync();
            itemsAfter.Should().Be(itemsBefore, "the cascade FK never fires because the Product row is not physically deleted");
        }

        [Fact]
        public async Task SaveChanges_SyncAndAsync_BothApply_SoftDelete()
        {
            // Separate databases so each phase seeds its own customer.
            using var syncDb = new TestDatabase();
            await using var sync = syncDb.CreateContext();
            var (_, syncProduct, _) = await TestContextFactory.SeedAsync(sync, 0);
            sync.Remove(syncProduct);
            sync.SaveChanges();
            (await sync.Products.IgnoreQueryFilters().FirstAsync(p => p.Id == syncProduct.Id)).IsDeleted.Should().BeTrue();

            using var asyncDb = new TestDatabase();
            await using var async = asyncDb.CreateContext();
            var (_, asyncProduct, _) = await TestContextFactory.SeedAsync(async, 0);
            async.Remove(asyncProduct);
            await async.SaveChangesAsync();
            (await async.Products.IgnoreQueryFilters().FirstAsync(p => p.Id == asyncProduct.Id)).IsDeleted.Should().BeTrue();
        }

        [Fact]
        public async Task DeleteProductCommandHandler_CannotDelete_ProductWithPositiveStock()
        {
            using var db = new TestDatabase();
            await using var context = db.CreateContext();
            var (_, product, _) = await TestContextFactory.SeedAsync(context, 5);

            var handler = new DeleteProductCommandHandler(
                new ProductRepository(context),
                new UnitOfWork(context));

            var act = () => handler.Handle(new DeleteProductCommand(product.Id));

            await act.Should().ThrowAsync<DomainException>("the domain rule forbids deleting a product that still has stock");
            (await context.Products.IgnoreQueryFilters().FirstAsync(p => p.Id == product.Id)).IsDeleted.Should().BeFalse();
        }

        [Fact]
        public async Task DeleteProductCommandHandler_SoftDeletes_ProductWithZeroStock()
        {
            using var db = new TestDatabase();
            await using var context = db.CreateContext();
            var (_, product, _) = await TestContextFactory.SeedAsync(context, 0);

            var handler = new DeleteProductCommandHandler(
                new ProductRepository(context),
                new UnitOfWork(context));

            var result = await handler.Handle(new DeleteProductCommand(product.Id));

            result.Value.Should().NotBeNull();
            (await context.Products.IgnoreQueryFilters().FirstAsync(p => p.Id == product.Id)).IsDeleted.Should().BeTrue();
            var productCount = await context.Products.CountAsync();
            productCount.Should().Be(0, "the soft-deleted product is no longer visible through normal queries");
        }

        [Fact]
        public async Task DeletedProduct_CannotBeUsed_InNewInvoice()
        {
            using var db = new TestDatabase();
            await using var context = db.CreateContext();
            var (customer, product, _) = await TestContextFactory.SeedAsync(context, 0);
            context.Remove(product);
            await context.SaveChangesAsync();

            var handler = new CreateInvoiceCommandHandler(
                new CustomerRepository(context),
                new ProductRepository(context),
                new InvoiceRepository(context),
                new UnitOfWork(context));

            var result = await handler.Handle(new CreateInvoiceCommand(
                customer.Id,
                new List<CreateInvoiceItem> { new(product.Id, 1) }));

            result.Value.Should().BeNull("a soft-deleted product is invisible to new-invoice creation");
        }

        [Fact]
        public async Task RowVersion_Concurrency_IsPreserved_WhenSoftDeleteCompetesWithAnUpdate()
        {
            using var db = new TestDatabase();

            await using var firstContext = db.CreateContext();
            var (_, product, _) = await TestContextFactory.SeedAsync(firstContext, 5);

            // A second session updates the product; simulate the SQL Server rowversion
            // auto-increment that such an update would have performed.
            await using var secondContext = db.CreateContext();
            var concurrentLoad = await new ProductRepository(secondContext).GetByIdAsync(product.Id);
            concurrentLoad!.DecreaseStock(2);
            await new UnitOfWork(secondContext).SaveChangesAsync();
            await db.AdvanceRowVersionAsync(product.Id, TestContextFactory.NewRowVersion());

            // The first session still holds the stale rowversion; soft-deleting from it
            // must fail the RowVersion predicate in the UPDATE statement.
            firstContext.Remove(product);

            var act = async () => await new UnitOfWork(firstContext).SaveChangesAsync();

            await act.Should().ThrowAsync<ConcurrencyException>("RowVersion OCC must remain in effect after the soft-delete conversion");
        }
    }
}
