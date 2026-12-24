using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth;

/// <summary>
/// Loads the JWKs at startup: otherwise the first request waits for them and may hit the gateway's timeout.
/// </summary>
internal sealed class JwksWarmup(IOptionsMonitor<JwtBearerOptions> options, ILogger<JwksWarmup> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var manager = options.Get(JwtBearerDefaults.AuthenticationScheme).ConfigurationManager;
        while (manager is not null && !stoppingToken.IsCancellationRequested)
        {
            try
            {
                await manager.GetConfigurationAsync(stoppingToken);
                logger.LogInformation("Signing keys loaded");
                return;
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Identity provider is not ready: {Error}", e.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }
}
