using InvoiceValidation.Infrastructure;
using InvoiceValidation.Api;
using InvoiceValidation.Application;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();
builder.Services.AddPersistence();
builder.Services.AddSessions();
builder.AddProcessing();
builder.Services.AddProblemDetails();
builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);

var app = builder.Build();
await app.InitializeDemoAsync();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseHttpsRedirection();
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps)
        {
            await Results.Problem(statusCode: 400, title: "Потрібне з’єднання HTTPS.").ExecuteAsync(context);
            return;
        }
        // Browser clients must send a non-simple header. No cross-origin requests are enabled.
        if (!HttpMethods.IsGet(context.Request.Method) && context.Request.Headers["X-Invoice-Request"] != "1")
        {
            await Results.Problem(statusCode: 400, title: "Потрібен заголовок X-Invoice-Request.").ExecuteAsync(context);
            return;
        }
    }
    await next();
});
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.MapInvoiceApi();
app.MapStaticAssets();
app.MapFallback("/api/{**path}", () => Results.Problem(statusCode: 404));
app.MapFallbackToFile("index.html");
app.Run();

public partial class Program { }
