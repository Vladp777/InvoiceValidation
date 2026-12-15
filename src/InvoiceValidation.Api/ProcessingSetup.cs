using InvoiceValidation.Application;
using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;
using InvoiceValidation.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace InvoiceValidation.Api;

internal static class ProcessingSetup
{
    public static void AddProcessing(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var config = builder.Configuration;
        var provider = config["Processing:Provider"];
        if (string.IsNullOrEmpty(provider) && !builder.Environment.IsDevelopment()) return;
        if (provider == "Local")
            services.AddScoped<IInvoiceRecognizer, LocalRecognizer>();
        else if (provider == "Azure" && config.GetValue<bool>("Processing:AllowExternal") &&
            config["Processing:AzureEndpoint"] is { Length: > 0 } endpoint &&
            config["Processing:AzureKey"] is { Length: > 0 } key)
        {
            services.AddSingleton(_ => new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }));
            services.AddScoped<IInvoiceRecognizer>(s => new AzureInvoiceRecognizer(
                s.GetRequiredService<HttpClient>(), new Uri(endpoint), key));
        }
        else if (string.IsNullOrEmpty(provider) && builder.Environment.IsDevelopment())
            services.AddScoped<IInvoiceRecognizer, SyntheticRecognizer>();
        else
            throw new InvalidOperationException("Check recognition provider and explicit external processing settings.");

        services.AddScoped<IJobProcessor, JobProcessor>();
        services.AddHostedService<ProcessingWorker>();
    }

    public static async Task InitializeDemoAsync(this WebApplication app)
    {
        var config = app.Configuration;
        if (!app.Environment.IsDevelopment() || !config.GetValue<bool>("Demo:Initialize")) return;
        if (config["Processing:Provider"] is not ("Local" or "Azure") || config["Demo:Password"] is not { Length: > 0 } password ||
            !Guid.TryParse(config["Processing:ScopeId"], out var scopeId) || scopeId == Guid.Empty)
            throw new InvalidOperationException("Incomplete demo settings.");
        await using var services = app.Services.CreateAsyncScope();
        var db = services.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        if (db.Database.GetDbConnection().Database != "invoice_validation_demo")
            throw new InvalidOperationException("Use the isolated demo database.");
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        if (await db.Users.AnyAsync() || await db.Scopes.AnyAsync()) return;
        var manager = services.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser { UserName = "demo" };
        var creation = await manager.CreateAsync(user, password);
        if (!creation.Succeeded)
            throw new InvalidOperationException("The demo password does not meet Identity requirements.");
        var scope = new Scope("Навчальна область");
        db.Add(scope);
        db.Entry(scope).Property(s => s.Id).CurrentValue = scopeId;
        var rules = new RuleConfiguration(0.01m, 0, 0.85m, 0.90m, 0, 0.01m,
            ["InvoiceNumber", "InvoiceDate", "SupplierName", "Currency", "Gross"])
        {
            NetPriceBeforeAdjustments = true,
            TaxByRate = System.Collections.Immutable.ImmutableDictionary<string, bool>.Empty.Add("S", true).Add("R", true)
        };
        db.AddRange(new UserScopeRole(user.Id, scopeId, UserRole.Controller),
            new UserScopeRole(user.Id, scopeId, UserRole.Administrator), new RuleProfile(scopeId, user.Id, rules));
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        await using var seed = app.Services.CreateAsyncScope();
        await new DemoSamples().LoadAsync(seed.ServiceProvider, user.Id, scopeId, app.Lifetime.ApplicationStopping);
    }
}
