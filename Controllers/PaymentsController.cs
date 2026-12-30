using System.Security.Claims;
using HolyWater.Server.Interfaces;
using HolyWater.Server.Models;
using HolyWater.Server.Models.Dtos.Payments;
using HolyWater.Server.PaymentSettings;
using HolyWater.Server.services.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace HolyWater.Server.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class PaymentsController : ControllerBase
    {
        private readonly IPaymentService _payments;
        private readonly PaymentSpool _spool;
        private readonly StitchOptions _stitch;
        private readonly PaymentsOptions _options;
        private readonly TimeProvider _time;
        private readonly ILogger<PaymentsController> _log;

        public PaymentsController(IPaymentService payments, PaymentSpool spool, IOptions<StitchOptions> stitch,
            IOptions<PaymentsOptions> options, TimeProvider time, ILogger<PaymentsController> log)
        {
            _payments = payments;
            _spool = spool;
            _stitch = stitch.Value;
            _options = options.Value;
            _time = time;
            _log = log;
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<ActionResult<CreatePaymentResponse>> Create([FromBody] CreatePaymentRequest request, CancellationToken ct)
        {
            try
            {
                var response = await _payments.CreateAsync(request, GetUserId(), ct);
                return response.Queued ? Accepted(response) : Ok(response);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }

        [HttpGet("{paymentId:guid}/status")]
        [AllowAnonymous]
        public async Task<ActionResult<PaymentStatusDto>> Status(Guid paymentId, CancellationToken ct)
        {
            var status = await _payments.GetStatusAsync(paymentId, ct);
            return status == null ? NotFound() : Ok(status);
        }

        [HttpPost("stitch-webhook")]
        [AllowAnonymous]
        [IgnoreAntiforgeryToken]
        public async Task<IActionResult> StitchWebhook(CancellationToken ct)
        {
            string body;
            using (var reader = new StreamReader(Request.Body))
                body = await reader.ReadToEndAsync(ct);

            var svixId = Request.Headers["svix-id"].ToString();
            var valid = StitchWebhookVerifier.Verify(_stitch.WebhookSecret, svixId,
                Request.Headers["svix-timestamp"].ToString(), Request.Headers["svix-signature"].ToString(), body,
                _time.GetUtcNow(), TimeSpan.FromSeconds(_options.WebhookToleranceSeconds));
            if (!valid)
            {
                _log.LogWarning("Rejected Stitch webhook with invalid signature");
                return Unauthorized();
            }

            try
            {
                await _payments.IngestWebhookAsync(svixId, body, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // DB unavailable: keep the event on disk and acknowledge so Stitch does not have to rely on retries.
                _log.LogError(ex, "Could not persist webhook {EventId}; spooling to disk", svixId);
                _spool.Append(svixId, body);
            }
            return Ok();
        }

        [Obsolete("Use POST api/payments. Kept for one release while the client switches over.")]
        [HttpPost("initiate-stitch-payment")]
        [AllowAnonymous]
        public async Task<IActionResult> InitiateStitchPayment([FromBody] LegacyPaymentRequest request, CancellationToken ct)
        {
            var meta = request.Metadata;
            if (meta == null) return BadRequest(new { message = "Metadata is required." });

            var create = new CreatePaymentRequest
            {
                Email = request.Email,
                Items = meta.Items.Where(i => i.Id != null)
                    .Select(i => new CheckoutItemDto { ProductId = i.Id!.Value, Quantity = i.Qty }).ToList(),
                Shipping = new ShippingDto
                {
                    Name = meta.Name ?? string.Empty,
                    Phone = meta.Phone,
                    Address = meta.Address ?? string.Empty,
                    City = meta.City ?? string.Empty,
                    Postal = meta.Postal ?? string.Empty
                }
            };

            try
            {
                var response = await _payments.CreateAsync(create, GetUserId(), ct);
                return Accepted(response);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }

        [HttpGet("admin/dead-letters")]
        [Authorize(Roles = "Admin")]
        public async Task<ActionResult<List<PaymentStatusDto>>> DeadLetters(CancellationToken ct) =>
            Ok(await _payments.GetDeadLettersAsync(ct));

        [HttpPost("admin/{paymentId:guid}/retry")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Retry(Guid paymentId, CancellationToken ct) =>
            await _payments.RetryAsync(paymentId, ct) ? Accepted() : NotFound();

        private int? GetUserId()
        {
            var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            return int.TryParse(raw, out var id) ? id : null;
        }
    }
}
