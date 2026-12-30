using System.Text.Json;
using HolyWater.Server.Interfaces;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using RabbitMQ.Client;

namespace HolyWater.Server.services.Payments
{
    public sealed class RabbitMqPaymentPublisher : IPaymentPublisher
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly IRabbitMqConnection _connection;
        private readonly ResiliencePipeline _pipeline;

        public RabbitMqPaymentPublisher(IRabbitMqConnection connection)
        {
            _connection = connection;
            _pipeline = new ResiliencePipelineBuilder()
                .AddRetry(new RetryStrategyOptions
                {
                    MaxRetryAttempts = 2,
                    Delay = TimeSpan.FromMilliseconds(200),
                    BackoffType = DelayBackoffType.Exponential,
                    ShouldHandle = new PredicateBuilder().Handle<BrokerUnavailableException>().Handle<RabbitMQ.Client.Exceptions.RabbitMQClientException>()
                })
                .AddCircuitBreaker(new CircuitBreakerStrategyOptions
                {
                    FailureRatio = 0.5,
                    MinimumThroughput = 3,
                    SamplingDuration = TimeSpan.FromSeconds(30),
                    BreakDuration = TimeSpan.FromSeconds(15),
                    ShouldHandle = new PredicateBuilder().Handle<BrokerUnavailableException>().Handle<RabbitMQ.Client.Exceptions.RabbitMQClientException>()
                })
                .Build();
        }

        public async Task PublishAsync<T>(T message, string routingKey, CancellationToken ct = default)
        {
            var body = message is RawJson raw
                ? System.Text.Encoding.UTF8.GetBytes(raw.Json)
                : JsonSerializer.SerializeToUtf8Bytes(message, Json);
            await _pipeline.ExecuteAsync(_ =>
            {
                var conn = _connection.TryGet() ?? throw new BrokerUnavailableException();
                using var ch = conn.CreateModel();
                ch.ConfirmSelect();
                var props = ch.CreateBasicProperties();
                props.Persistent = true;
                props.ContentType = "application/json";
                props.MessageId = Guid.NewGuid().ToString();
                ch.BasicPublish(RabbitMqTopology.Exchange, routingKey, mandatory: true, props, body);
                ch.WaitForConfirmsOrDie(TimeSpan.FromSeconds(5));
                return ValueTask.CompletedTask;
            }, ct);
        }
    }

    public class BrokerUnavailableException : Exception
    {
        public BrokerUnavailableException() : base("RabbitMQ is unavailable.") { }
    }
}
