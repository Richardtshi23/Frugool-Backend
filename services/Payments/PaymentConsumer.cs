using System.Text;
using System.Text.Json;
using HolyWater.Server.Interfaces;
using HolyWater.Server.Models.Dtos.Payments;
using HolyWater.Server.PaymentSettings;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace HolyWater.Server.services.Payments
{
    public class PaymentConsumer : BackgroundService
    {
        private const string AttemptHeader = "x-attempt";
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly IRabbitMqConnection _connection;
        private readonly IServiceScopeFactory _scopes;
        private readonly PaymentsOptions _options;
        private readonly ILogger<PaymentConsumer> _log;

        public PaymentConsumer(IRabbitMqConnection connection, IServiceScopeFactory scopes,
            IOptions<PaymentsOptions> options, ILogger<PaymentConsumer> log)
        {
            _connection = connection;
            _scopes = scopes;
            _options = options.Value;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_connection.Enabled) return;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var conn = _connection.TryGet();
                    if (conn == null)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
                        continue;
                    }

                    using var channel = conn.CreateModel();
                    channel.BasicQos(0, 10, false);

                    Consume<PaymentRequestedMessage>(channel, RabbitMqTopology.RequestedQueue,
                        (svc, m, ct) => svc.ProcessRequestedAsync(m, ct), stoppingToken);
                    Consume<PaymentResultMessage>(channel, RabbitMqTopology.ResultsQueue,
                        (svc, m, ct) => svc.ProcessResultAsync(m, ct), stoppingToken);

                    while (!stoppingToken.IsCancellationRequested && channel.IsOpen && conn.IsOpen)
                        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);

                    _log.LogWarning("RabbitMQ channel closed; reconnecting");
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Payment consumer loop failed; retrying");
                    await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken).ContinueWith(_ => { });
                }
            }
        }

        private void Consume<T>(IModel channel, string queue, Func<IPaymentService, T, CancellationToken, Task> handler, CancellationToken ct)
        {
            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.Received += async (_, ea) =>
            {
                try
                {
                    var message = JsonSerializer.Deserialize<T>(ea.Body.Span, Json);
                    if (message == null) throw new JsonException("Empty message body.");

                    using var scope = _scopes.CreateScope();
                    await handler(scope.ServiceProvider.GetRequiredService<IPaymentService>(), message, ct);
                    channel.BasicAck(ea.DeliveryTag, false);
                }
                catch (JsonException ex)
                {
                    _log.LogError(ex, "Poison message on {Queue}; dead-lettering", queue);
                    channel.BasicReject(ea.DeliveryTag, requeue: false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    HandleFailure(channel, queue, ea, ex);
                }
            };
            channel.BasicConsume(queue, autoAck: false, consumer);
        }

        private void HandleFailure(IModel channel, string queue, BasicDeliverEventArgs ea, Exception ex)
        {
            var attempt = 1;
            if (ea.BasicProperties?.Headers != null && ea.BasicProperties.Headers.TryGetValue(AttemptHeader, out var v)
                && v is int i) attempt = i + 1;

            try
            {
                if (attempt >= _options.MaxAttempts)
                {
                    _log.LogError(ex, "Message on {Queue} failed {Attempt} times; dead-lettering", queue, attempt);
                    channel.BasicReject(ea.DeliveryTag, requeue: false);
                    return;
                }

                var props = channel.CreateBasicProperties();
                props.Persistent = true;
                props.ContentType = "application/json";
                props.Headers = new Dictionary<string, object> { [AttemptHeader] = attempt };
                channel.BasicPublish(RabbitMqTopology.Exchange, queue + RabbitMqTopology.RetrySuffix, props, ea.Body);
                channel.BasicAck(ea.DeliveryTag, false);
                _log.LogWarning("Message on {Queue} failed (attempt {Attempt}); retry in {Delay}s: {Error}",
                    queue, attempt, RabbitMqTopology.RetryDelayMs / 1000, ex.Message);
            }
            catch (Exception inner)
            {
                _log.LogError(inner, "Could not schedule retry; requeueing message on {Queue}", queue);
                try { channel.BasicNack(ea.DeliveryTag, false, requeue: true); } catch { }
            }
        }
    }
}
