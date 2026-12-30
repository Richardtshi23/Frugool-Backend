using System.Net;
using System.Text;
using System.Threading.Channels;
using HolyWater.Server.Models;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace HolyWater.Server.services
{
    public record EmailMessage(string To, string Subject, string HtmlBody, string? TextBody = null);

    public interface IEmailSender
    {
        Task SendAsync(EmailMessage message, CancellationToken ct = default);
    }

    // Fire-and-forget queue so a slow/failed SMTP server can never block the payment flow.
    public interface IEmailQueue
    {
        void Enqueue(EmailMessage message);
    }

    public class SmtpEmailSender : IEmailSender
    {
        private readonly SmtpOptions _options;
        public SmtpEmailSender(IOptions<SmtpOptions> options) { _options = options.Value; }

        public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
        {
            var mime = new MimeMessage();
            mime.From.Add(new MailboxAddress(_options.FromName, _options.FromAddress));
            mime.To.Add(MailboxAddress.Parse(message.To));
            mime.Subject = message.Subject;
            mime.Body = new BodyBuilder { HtmlBody = message.HtmlBody, TextBody = message.TextBody ?? StripTags(message.HtmlBody) }.ToMessageBody();

            using var client = new SmtpClient();
            await client.ConnectAsync(_options.Host, _options.Port,
                _options.UseSsl ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto, ct);
            if (!string.IsNullOrEmpty(_options.User))
                await client.AuthenticateAsync(_options.User, _options.Password, ct);
            await client.SendAsync(mime, ct);
            await client.DisconnectAsync(true, ct);
        }

        private static string StripTags(string html) =>
            WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", " "));
    }

    // Used while no SMTP host is configured (development).
    public class LoggingEmailSender : IEmailSender
    {
        private readonly ILogger<LoggingEmailSender> _log;
        public LoggingEmailSender(ILogger<LoggingEmailSender> log) { _log = log; }

        public Task SendAsync(EmailMessage message, CancellationToken ct = default)
        {
            _log.LogInformation("EMAIL (not sent, Smtp:Host is empty) to {To}: {Subject}\n{Body}",
                message.To, message.Subject, message.TextBody ?? message.HtmlBody);
            return Task.CompletedTask;
        }
    }

    public class EmailDispatcherService : BackgroundService, IEmailQueue
    {
        private readonly Channel<EmailMessage> _channel = Channel.CreateBounded<EmailMessage>(
            new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<EmailDispatcherService> _log;

        public EmailDispatcherService(IServiceScopeFactory scopes, ILogger<EmailDispatcherService> log)
        {
            _scopes = scopes;
            _log = log;
        }

        public void Enqueue(EmailMessage message) => _channel.Writer.TryWrite(message);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await foreach (var message in _channel.Reader.ReadAllAsync(stoppingToken))
                    await SendWithRetryAsync(message, stoppingToken);
            }
            catch (OperationCanceledException) { }
        }

        private async Task SendWithRetryAsync(EmailMessage message, CancellationToken ct)
        {
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<IEmailSender>().SendAsync(message, ct);
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogWarning(ex, "Email '{Subject}' failed (attempt {Attempt}/3)", message.Subject, attempt);
                    if (attempt < 3) await Task.Delay(TimeSpan.FromSeconds(5 * attempt * attempt), ct);
                }
            }
            _log.LogError("Giving up on email '{Subject}'", message.Subject);
        }
    }

    public class EmailTemplates
    {
        private readonly SiteOptions _site;
        public EmailTemplates(IOptions<SiteOptions> site) { _site = site.Value; }

        private string Base => _site.ClientBaseUrl.TrimEnd('/');
        private static string H(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
        private static string Money(decimal v) => "R" + v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

        public string UnsubscribeUrl(string token) => $"{Base}/unsubscribe?token={Uri.EscapeDataString(token)}";
        public string RecoveryUrl(string token) => $"{Base}/shopping-cart?recover={Uri.EscapeDataString(token)}";
        public string TrackUrl(string reference, string email) =>
            $"{Base}/track-order?orderNumber={Uri.EscapeDataString(reference)}&email={Uri.EscapeDataString(email)}";

        private string Layout(string title, string bodyHtml, string? unsubscribeUrl)
        {
            var footer = unsubscribeUrl == null ? string.Empty
                : $"<p style=\"font-size:12px;color:#888\"><a href=\"{H(unsubscribeUrl)}\">Unsubscribe</a> from marketing emails.</p>";
            return $"<!doctype html><html><body style=\"margin:0;background:#f5f5f5;font-family:Arial,sans-serif\">" +
                   $"<table width=\"100%\" cellpadding=\"0\" cellspacing=\"0\"><tr><td align=\"center\" style=\"padding:24px\">" +
                   $"<table width=\"560\" cellpadding=\"24\" style=\"background:#fff;border-radius:8px\"><tr><td>" +
                   $"<h2 style=\"margin:0 0 16px\">{H(_site.StoreName)}</h2><h3>{H(title)}</h3>{bodyHtml}{footer}" +
                   $"</td></tr></table></td></tr></table></body></html>";
        }

        private static string Button(string url, string label) =>
            $"<p><a href=\"{H(url)}\" style=\"background:#1a1a1a;color:#fff;padding:12px 20px;border-radius:4px;text-decoration:none\">{H(label)}</a></p>";

        public EmailMessage OrderConfirmation(Orders order)
        {
            var rows = new StringBuilder();
            foreach (var i in order.Items)
                rows.Append($"<tr><td>{H(i.ProductName)} × {i.Quantity}</td><td align=\"right\">{Money(i.Subtotal)}</td></tr>");
            rows.Append($"<tr><td>Shipping</td><td align=\"right\">{(order.ShippingAmount == 0 ? "FREE" : Money(order.ShippingAmount))}</td></tr>");
            if (order.DiscountAmount > 0)
                rows.Append($"<tr><td>Discount ({H(order.DiscountCode)})</td><td align=\"right\">-{Money(order.DiscountAmount)}</td></tr>");
            rows.Append($"<tr><td><strong>Total</strong></td><td align=\"right\"><strong>{Money(order.TotalAmount)}</strong></td></tr>");

            var body = $"<p>Hi {H(order.Username)}, thank you for your order <strong>{H(order.Reference)}</strong>.</p>" +
                       $"<table width=\"100%\" cellpadding=\"6\">{rows}</table>" +
                       $"<p>Delivering to: {H(order.ShippingAddress)}, {H(order.ShippingCity)} {H(order.ShippingPostalCode)}</p>" +
                       Button(TrackUrl(order.Reference, order.Email ?? string.Empty), "Track your order");
            return new EmailMessage(order.Email ?? string.Empty, $"Order confirmation {order.Reference}",
                Layout("Order confirmed", body, null));
        }

        public EmailMessage CartRecovery(Cart cart, int step, string unsubscribeToken, DiscountCode? discount)
        {
            var items = new StringBuilder();
            foreach (var i in cart.Items)
                items.Append($"<li>{H(i.NameSnapshot)} × {i.Quantity} — {Money(i.UnitPriceSnapshot * i.Quantity)}</li>");

            var (subject, intro) = step switch
            {
                1 => ("You left something behind", "Your cart is saved and waiting for you."),
                2 => ("Still thinking it over?", "The items in your cart are selling fast — we saved them for you."),
                _ => ("Last chance to grab your cart", "This is our final reminder about the items in your cart.")
            };
            var offer = discount == null ? string.Empty
                : $"<p><strong>Here is a gift: use code {H(discount.Code)} for {(discount.Type == DiscountType.Percent ? discount.Value.ToString("0.##") + "%" : Money(discount.Value))} off.</strong>" +
                  (discount.ExpiresAtUtc != null ? $" Valid until {discount.ExpiresAtUtc:yyyy-MM-dd}." : string.Empty) + "</p>";
            var body = $"<p>{H(intro)}</p><ul>{items}</ul>{offer}{Button(RecoveryUrl(cart.RecoveryToken ?? string.Empty), "Return to my cart")}";
            return new EmailMessage(cart.Email ?? string.Empty, subject, Layout(subject, body, UnsubscribeUrl(unsubscribeToken)));
        }

        public EmailMessage Welcome(string email, DiscountCode reward, string unsubscribeToken)
        {
            var body = $"<p>Thanks for joining! Your welcome reward is <strong>{reward.Value:0.##}% off</strong> your first order.</p>" +
                       $"<p style=\"font-size:22px\"><strong>{H(reward.Code)}</strong></p>" +
                       $"<p>Valid until {reward.ExpiresAtUtc:yyyy-MM-dd}, one use, for this email address only.</p>" +
                       Button(Base, "Start shopping");
            return new EmailMessage(email, $"Your {reward.Value:0.##}% welcome discount", Layout("Welcome!", body, UnsubscribeUrl(unsubscribeToken)));
        }
    }
}
