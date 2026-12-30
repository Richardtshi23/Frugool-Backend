using System.Text.Json;

namespace HolyWater.Server.services.Payments
{
    // Last-resort durable file spool used when the database is unavailable while ingesting a webhook.
    public class PaymentSpool
    {
        private readonly string _dir;
        private readonly ILogger<PaymentSpool> _log;

        public PaymentSpool(Microsoft.Extensions.Options.IOptions<PaymentSettings.PaymentsOptions> options,
            IHostEnvironment env, ILogger<PaymentSpool> log)
        {
            var path = options.Value.SpoolPath;
            _dir = Path.IsPathRooted(path) ? path : Path.Combine(env.ContentRootPath, path);
            _log = log;
        }

        public record SpooledWebhook(string EventId, string Body);

        public void Append(string eventId, string body)
        {
            Directory.CreateDirectory(_dir);
            var file = Path.Combine(_dir, $"{DateTime.UtcNow.Ticks}-{Guid.NewGuid():N}.json");
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new SpooledWebhook(eventId, body)));
            File.Move(tmp, file);
        }

        public IReadOnlyList<(string File, SpooledWebhook Item)> ReadAll()
        {
            var result = new List<(string, SpooledWebhook)>();
            if (!Directory.Exists(_dir)) return result;
            foreach (var file in Directory.GetFiles(_dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                try
                {
                    var item = JsonSerializer.Deserialize<SpooledWebhook>(File.ReadAllText(file));
                    if (item != null) result.Add((file, item));
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Skipping unreadable spool file {File}", Path.GetFileName(file));
                }
            }
            return result;
        }

        public void Delete(string file)
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }
}
