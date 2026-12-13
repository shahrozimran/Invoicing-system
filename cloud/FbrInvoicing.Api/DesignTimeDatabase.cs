using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FbrInvoicing.Api;

internal sealed class DesignTimeDatabase : IDesignTimeDbContextFactory<InvoicingDb>
{
    public InvoicingDb CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Invoicing")
            ?? throw new InvalidOperationException("Set ConnectionStrings__Invoicing before using dotnet ef.");
        return new InvoicingDb(new DbContextOptionsBuilder<InvoicingDb>().UseNpgsql(connectionString).Options);
    }
}
