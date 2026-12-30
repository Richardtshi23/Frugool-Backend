using HolyWater.Server.Models;

namespace HolyWater.Server.services
{
    public static class RecoverySchedule
    {
        // Returns the 1-based number of the next email that is due, or null.
        // Only abandoned carts with a captured email qualify, so checked-out / recovered carts stop the sequence automatically.
        public static int? DueStep(Cart cart, DateTime nowUtc, RecoveryOptions options, int maxEmails)
        {
            if (cart.Status != CartStatus.Abandoned || string.IsNullOrWhiteSpace(cart.Email)) return null;

            var steps = options.EffectiveSteps;
            var limit = Math.Min(Math.Max(maxEmails, 0), steps.Length);
            var sent = cart.RecoveryEmailsSent;
            if (sent >= limit) return null;

            if (nowUtc < cart.LastActivityAtUtc.AddMinutes(steps[sent])) return null;
            if (cart.LastRecoveryEmailAtUtc is { } last && nowUtc < last.AddMinutes(options.MinGapMinutes)) return null;
            return sent + 1;
        }
    }
}
