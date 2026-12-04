using MehrShopping.Domain.Entities;
using MehrShopping.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MehrShopping.Tests.Infrastructure
{
    /// <summary>
    /// Test-only context. SQLite cannot emulate SQL Server's automatic rowversion
    /// generation, so an initial RowVersion value is populated client-side right
    /// before save (values are still advanced manually by tests to exercise
    /// optimistic concurrency). All production model configuration
    /// (soft-delete filters, FKs, concurrency flags) is inherited unchanged.
    /// </summary>
    public class TestShoppingDbContext : MehrShoppingDbContext
    {
        public TestShoppingDbContext(DbContextOptions options) : base(options)
        {
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // SQLite has no rowversion type; allow the column to be written client-side.
            modelBuilder.Entity<Product>()
                .Property(p => p.RowVersion)
                .ValueGeneratedNever();
        }

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            AssignInitialRowVersions();
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        {
            AssignInitialRowVersions();
            return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        private void AssignInitialRowVersions()
        {
            foreach (var entry in ChangeTracker.Entries<Product>())
            {
                if (entry.State == EntityState.Added && entry.Property(nameof(Product.RowVersion)).CurrentValue is null)
                {
                    entry.Property(nameof(Product.RowVersion)).CurrentValue = new byte[8];
                }
            }
        }
    }
}