using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceValidation.Infrastructure;

public sealed class AppUser : IdentityUser<Guid>
{
    public bool Active { get; set; } = true;
}

public static class Persistence
{
    public static IServiceCollection AddPersistence(this IServiceCollection services)
    {
        services.AddDbContext<ApplicationDbContext>((provider, options) =>
        {
            var connection = provider.GetRequiredService<IConfiguration>().GetConnectionString("InvoiceValidation");
            options.UseNpgsql(connection ?? throw new InvalidOperationException(
                "Configure ConnectionStrings__InvoiceValidation to use PostgreSQL."));
        });
        services.AddScoped<DuplicateSearch>();
        services.AddIdentityCore<AppUser>().AddEntityFrameworkStores<ApplicationDbContext>();
        return services;
    }
}

public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("ConnectionStrings__InvoiceValidation"))
            .Options);
}
