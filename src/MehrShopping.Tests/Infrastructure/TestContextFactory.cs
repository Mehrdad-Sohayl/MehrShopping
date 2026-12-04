using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MehrShopping.Domain.Entities;
using System.Security.Cryptography;

namespace MehrShopping.Tests.Infrastructure
{
    /// <summary>
    /// Shared SQLite in-memory database used by the EF Core integration tests.
    /// SQLite is a real relational engine (unlike the InMemory provider), so the
    /// actual SQL pipeline and query filters are exercised. All contexts share
    /// one open connection to see the same in-memory database.
    /// </summary>
    public sealed class TestDatabase : IDisposable
    {
        public TestDatabase()
        {
            // Pooling must be disabled: Microsoft.Data.Sqlite would otherwise hand
            // out pooled connections from a previous test, letting tests share
            // the same in-memory database.
            Connection = new SqliteConnection("DataSource=:memory:;Pooling=False");
            Connection.Open();

            using var context = CreateContext();
            context.Database.EnsureCreated();
        }

        public SqliteConnection Connection { get; }

        public TestShoppingDbContext CreateContext()
        {
            var options = new DbContextOptionsBuilder<TestShoppingDbContext>()
                .UseSqlite(Connection)
                .Options;
            return new TestShoppingDbContext(options);
        }

        /// <summary>
        /// Simulates SQL Server's automatic rowversion increment that a concurrent
        /// UPDATE would have performed (SQLite has no rowversion type).
        /// </summary>
        public async Task AdvanceRowVersionAsync(int productId, byte[] newRowVersion)
        {
            await using var command = Connection.CreateCommand();
            command.CommandText = "UPDATE Products SET RowVersion = @rv WHERE Id = @id;";
            command.Parameters.AddWithValue("@rv", newRowVersion);
            command.Parameters.AddWithValue("@id", productId);
            await command.ExecuteNonQueryAsync();
        }

        public void Dispose()
        {
            Connection.Dispose();
        }
    }

    public static class TestContextFactory
    {
        public static byte[] NewRowVersion()
        {
            return RandomNumberGenerator.GetBytes(8);
        }

        public static async Task<(Customer Customer, Product Product, Invoice Invoice)> SeedAsync(
            TestShoppingDbContext context, int stockQuantity, int purchasedQuantity = 2)
        {
            var customer = Customer.Create("Ali", "Rezaei", "1234567890");
            var product = Product.Create("Widget", stockQuantity);
            var invoice = Invoice.Create(customer);
            invoice.AddItem(InvoiceItem.Create(product, purchasedQuantity));

            await context.AddAsync(customer);
            await context.AddAsync(product);
            await context.AddAsync(invoice);
            await context.SaveChangesAsync();

            return (customer, product, invoice);
        }
    }
}
