using HolyWater.Server.PaymentSettings;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace HolyWater.Server.services.Payments
{
    public interface IRabbitMqConnection
    {
        bool Enabled { get; }
        // Returns an open connection, or null when the broker is disabled/unreachable. Never throws.
        IConnection? TryGet();
    }

    public static class RabbitMqTopology
    {
        public const string Exchange = "payments";
        public const string DeadLetterExchange = "payments.dlx";
        public const string RequestedQueue = "payments.requested";
        public const string ResultsQueue = "payments.results";
        public const string RetrySuffix = ".retry";
        public const string DlqSuffix = ".dlq";
        public const int RetryDelayMs = 30_000;

        public static void Declare(IModel ch)
        {
            ch.ExchangeDeclare(Exchange, ExchangeType.Direct, durable: true);
            ch.ExchangeDeclare(DeadLetterExchange, ExchangeType.Direct, durable: true);

            foreach (var q in new[] { RequestedQueue, ResultsQueue })
            {
                ch.QueueDeclare(q + DlqSuffix, durable: true, exclusive: false, autoDelete: false);
                ch.QueueBind(q + DlqSuffix, DeadLetterExchange, q + DlqSuffix);

                ch.QueueDeclare(q, durable: true, exclusive: false, autoDelete: false, arguments: new Dictionary<string, object>
                {
                    ["x-dead-letter-exchange"] = DeadLetterExchange,
                    ["x-dead-letter-routing-key"] = q + DlqSuffix
                });
                ch.QueueBind(q, Exchange, q);

                // Delay queue: messages expire back into the main exchange with their original routing key.
                ch.QueueDeclare(q + RetrySuffix, durable: true, exclusive: false, autoDelete: false, arguments: new Dictionary<string, object>
                {
                    ["x-message-ttl"] = RetryDelayMs,
                    ["x-dead-letter-exchange"] = Exchange,
                    ["x-dead-letter-routing-key"] = q
                });
                ch.QueueBind(q + RetrySuffix, Exchange, q + RetrySuffix);
            }
        }
    }

    public sealed class RabbitMqConnection : IRabbitMqConnection, IDisposable
    {
        private readonly RabbitMqOptions _options;
        private readonly ILogger<RabbitMqConnection> _log;
        private readonly object _gate = new();
        private IConnection? _connection;

        public RabbitMqConnection(IOptions<RabbitMqOptions> options, ILogger<RabbitMqConnection> log)
        {
            _options = options.Value;
            _log = log;
        }

        public bool Enabled => _options.Enabled;

        public IConnection? TryGet()
        {
            if (!_options.Enabled) return null;
            lock (_gate)
            {
                if (_connection is { IsOpen: true }) return _connection;
                _connection?.Dispose();
                _connection = null;
                try
                {
                    var factory = new ConnectionFactory
                    {
                        HostName = _options.Host,
                        Port = _options.Port,
                        UserName = _options.User,
                        Password = _options.Password,
                        VirtualHost = _options.VHost,
                        DispatchConsumersAsync = true,
                        AutomaticRecoveryEnabled = false, // reconnection is driven by the consumer loop / publisher
                        RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
                        ClientProvidedName = "frugool-payments"
                    };
                    _connection = factory.CreateConnection();
                    using var ch = _connection.CreateModel();
                    RabbitMqTopology.Declare(ch);
                    _log.LogInformation("Connected to RabbitMQ at {Host}:{Port}", _options.Host, _options.Port);
                    return _connection;
                }
                catch (Exception ex)
                {
                    _log.LogWarning("RabbitMQ unavailable at {Host}:{Port}: {Message}", _options.Host, _options.Port, ex.Message);
                    _connection?.Dispose();
                    _connection = null;
                    return null;
                }
            }
        }

        public void Dispose() => _connection?.Dispose();
    }
}
