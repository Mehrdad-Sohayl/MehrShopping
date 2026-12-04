using MehrShopping.Domain;
using MehrShopping.Domain.Entities;
using MehrShopping.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using System.Linq.Expressions;

namespace MehrShopping.Infrastructure.Data
{
    public class MehrShoppingDbContext : DbContext
    {
        public DbSet<Customer> Customers => Set<Customer>();
        public DbSet<Product> Products => Set<Product>();
        public DbSet<Invoice> Invoices => Set<Invoice>();
        public DbSet<InvoiceItem> InvoiceItems => Set<InvoiceItem>();

        public MehrShoppingDbContext(DbContextOptions options) : base(options)
        {
        }

        protected MehrShoppingDbContext()
        {
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Customer>(e =>
            {
                e.HasKey(c => c.Id);

                e.OwnsOne<NationalCode>(c => c.NationalCode, nav =>
                {
                    nav.Property(n => n.Value).HasColumnName(nameof(Customer.NationalCode));
                    nav.HasIndex(n => n.Value).IsUnique();
                });

                e.OwnsOne<Name>(c => c.FirstName, nav =>
                {
                    nav.Property(n => n.Value).HasColumnName(nameof(Customer.FirstName));
                    nav.HasIndex(c => c.Value);
                });

                e.OwnsOne<Name>(c => c.LastName, nav =>
                {
                    nav.Property(n => n.Value).HasColumnName(nameof(Customer.LastName));
                    nav.HasIndex(c => c.Value);
                });
            });

            modelBuilder.Entity<Product>(e =>
            {
                e.HasKey(p => p.Id);

                e.OwnsOne<Name>(p => p.Name, nav =>
                {
                    nav.Property(n => n.Value).HasColumnName(nameof(Product.Name));
                    nav.HasIndex(c => c.Value);
                });

                e.OwnsOne<Quantity>(p => p.StockQuantity, nav =>
                {
                    nav.Property(q => q.Value).HasColumnName(nameof(Product.StockQuantity));
                });

                e.Property(p => p.RowVersion)
                .IsRowVersion();
            });

            modelBuilder.Entity<Invoice>(e =>
            {
                e.HasKey(e => e.Id);

                e.HasMany(i => i.Items)
                .WithOne(ii => ii.Invoice)
                .HasForeignKey(ii => ii.InvoiceId);

                e.HasOne(i => i.Customer)
                .WithMany(c => c.Invoices)
                .HasForeignKey(i => i.CustomerId);

            });

            modelBuilder.Entity<InvoiceItem>(e =>
            {
                e.HasKey(ii => ii.Id);

                e.OwnsOne(ii => ii.Quantity, nav =>
                {
                    nav.Property(q => q.Value).HasColumnName(nameof(InvoiceItem.Quantity));
                });

                e.HasOne(ii => ii.Product)
                .WithMany(p => p.Items)
                .HasForeignKey(ii => ii.ProductId);

                e.HasOne(ii => ii.Invoice)
                .WithMany(i => i.Items)
                .HasForeignKey(ii => ii.InvoiceId);

                e.HasIndex(c => new { c.ProductId, c.InvoiceId }).IsUnique();
            });

            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                if (typeof(ISoftDeletable).IsAssignableFrom(entityType.ClrType))
                {
                    var parameter = Expression.Parameter(entityType.ClrType, "e");
                    var isDeletedProperty = Expression.Property(parameter, nameof(ISoftDeletable.IsDeleted));
                    var filter = Expression.Lambda(
                        Expression.Equal(isDeletedProperty, Expression.Constant(false)),
                        parameter);

                    modelBuilder.Entity(entityType.ClrType).HasQueryFilter(filter);
                }
            }
        }

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            ConvertSoftDeletes();
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        {
            ConvertSoftDeletes();
            return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        public override int SaveChanges()
        {
            ConvertSoftDeletes();
            return base.SaveChanges();
        }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            ConvertSoftDeletes();
            return base.SaveChangesAsync(cancellationToken);
        }

        private void ConvertSoftDeletes()
        {
            var converted = new List<EntityEntry>();

            foreach (var entry in ChangeTracker.Entries<ISoftDeletable>())
            {
                if (entry.State != EntityState.Deleted)
                    continue;

                entry.State = EntityState.Modified;
                entry.Property(nameof(ISoftDeletable.IsDeleted)).IsModified = true;
                entry.CurrentValues[nameof(ISoftDeletable.IsDeleted)] = true;
                converted.Add(entry);
            }

            if (converted.Count == 0)
                return;

            foreach (var entry in ChangeTracker.Entries())
            {
                if (entry.State != EntityState.Deleted)
                    continue;

                var entityType = (IReadOnlyEntityType)entry.Metadata;
                if (!entityType.IsOwned())
                    continue;

                var foreignKey = entityType.FindOwnership();
                if (foreignKey is null)
                    continue;

                var belongsToConvertedPrincipal = converted.Any(principal =>
                    foreignKey.Properties
                        .Zip(foreignKey.PrincipalKey.Properties)
                        .All(pair =>
                            Equals(entry.Property(pair.First.Name).CurrentValue,
                                   principal.Property(pair.Second.Name).CurrentValue)));

                if (belongsToConvertedPrincipal)
                    entry.State = EntityState.Modified;
            }

            foreach (var entry in ChangeTracker.Entries())
            {
                if (entry.State != EntityState.Deleted)
                    continue;

                var entityType = (IReadOnlyEntityType)entry.Metadata;
                if (entityType.IsOwned())
                    continue;

                var cascadeFkToConvertedPrincipal = entityType.GetDeclaredForeignKeys()
                    .FirstOrDefault(fk =>
                        fk.DeleteBehavior == DeleteBehavior.Cascade &&
                        converted.Any(principal =>
                            principal.Metadata.ClrType == fk.PrincipalEntityType.ClrType &&
                            fk.Properties
                                .Zip(fk.PrincipalKey.Properties)
                                .All(pair =>
                                    Equals(entry.Property(pair.First.Name).CurrentValue,
                                           principal.Property(pair.Second.Name).CurrentValue))));

                if (cascadeFkToConvertedPrincipal is not null)
                    entry.State = EntityState.Unchanged;
            }
        }
    }
}
