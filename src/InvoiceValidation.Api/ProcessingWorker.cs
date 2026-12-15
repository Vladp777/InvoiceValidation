using InvoiceValidation.Application;

namespace InvoiceValidation.Api;

public sealed class ProcessingWorker(IServiceScopeFactory scopes, IConfiguration config,
    ILogger<ProcessingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var synthetic = string.IsNullOrEmpty(config["Processing:Provider"]);
        var scopeId = config.GetValue<Guid?>(synthetic ? "Processing:SyntheticScopeId" : "Processing:ScopeId");
        if (!synthetic && (scopeId == null || scopeId == Guid.Empty))
            throw new InvalidOperationException("Configure Processing:ScopeId.");
        if (scopeId is null || scopeId == Guid.Empty) return;
        logger.LogInformation("Recognition {Mode} enabled for scope {ScopeId}", config["Processing:Provider"] ?? "Synthetic", scopeId);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<IJobProcessor>();
                if (await processor.ProcessNextAsync(scopeId.Value, stoppingToken)) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogError("Queue polling failed ({FailureType})", ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                continue;
            }
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
    }
}
