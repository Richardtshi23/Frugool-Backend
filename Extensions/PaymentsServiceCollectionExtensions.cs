using Microsoft.Extensions.DependencyInjection.Extensions;
using HolyWater.Server.Interfaces;
using HolyWater.Server.PaymentSettings;
using HolyWater.Server.services.Payments;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Http.Resilience;

namespace HolyWater.Server.Extensions
{
    public static class PaymentsServiceCollectionExtensions
    {
        public static IServiceCollection AddPaymentsFeature(this IServiceCollection services, IConfiguration config)
        {
            services.Configure<RabbitMqOptions>(config.GetSection(RabbitMqOptions.Section));
            services.Configure<StitchOptions>(config.GetSection(StitchOptions.Section));
            services.Configure<PaymentsOptions>(config.GetSection(PaymentsOptions.Section));

            services.AddMemoryCache();
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<IRabbitMqConnection, RabbitMqConnection>();
            services.AddSingleton<IPaymentPublisher, RabbitMqPaymentPublisher>();
            services.AddSingleton<PaymentSpool>();

            services.AddHttpClient<IPaymentGateway, StitchPaymentGateway>((sp, client) =>
            {
                var baseUrl = config[$"{StitchOptions.Section}:BaseUrl"];
                client.BaseAddress = new Uri((string.IsNullOrWhiteSpace(baseUrl) ? "https://api.stitch.money" : baseUrl).TrimEnd('/') + "/");
                client.Timeout = TimeSpan.FromSeconds(60);
            })
            // Only idempotent GETs are retried here; payment POSTs are retried through the outbox/queue instead.
            .AddStandardResilienceHandler(o => o.Retry.ShouldHandle = args => ValueTask.FromResult(
                args.Outcome.Result?.RequestMessage?.Method == HttpMethod.Get
                && (int)args.Outcome.Result.StatusCode is >= 500 or 408 or 429));

            services.AddScoped<IPaymentService, PaymentService>();
            services.AddScoped<IOutboxDispatcher, OutboxDispatcher>();
            services.TryAddScoped<IPaymentCompletedHandler, NoOpPaymentCompletedHandler>(); // the cart feature registers the real handler first

            if (config.GetValue(PaymentsOptions.Section + ":Enabled", true))
            {
                services.AddHostedService<OutboxDispatcherService>();
                services.AddHostedService<PaymentConsumer>();
            }

            services.AddHealthChecks()
                .AddDbContextCheck<Models.AppDbContext>("database")
                .AddCheck<RabbitMqHealthCheck>("rabbitmq");
            return services;
        }
    }

    public class NoOpPaymentCompletedHandler : IPaymentCompletedHandler
    {
        public Task OnPaymentSucceededAsync(int? cartId, int orderId, CancellationToken ct = default) => Task.CompletedTask;
    }

    // Degraded (not Unhealthy): payments keep working through the DB outbox while the broker is down.
    public class RabbitMqHealthCheck : IHealthCheck
    {
        private readonly IRabbitMqConnection _connection;
        public RabbitMqHealthCheck(IRabbitMqConnection connection) => _connection = connection;

        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
        {
            if (!_connection.Enabled) return Task.FromResult(HealthCheckResult.Healthy("RabbitMQ disabled"));
            return Task.FromResult(_connection.TryGet() != null
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Degraded("RabbitMQ unreachable; payments are buffered in the outbox"));
        }
    }
}
