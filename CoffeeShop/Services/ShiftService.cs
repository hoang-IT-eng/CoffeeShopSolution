using System.Globalization;
using System.Text.RegularExpressions;
using CoffeeShop.Data;
using CoffeeShop.Models;
using Microsoft.EntityFrameworkCore;

namespace CoffeeShop.Services
{
    public class ShiftService : IShiftService
    {
        private const int MaxNotesLength = 500;
        private static readonly Regex LedgerTokenRegex = new(@"\[\[(IN|OUT|ACT)\|([^\]]+)\]\]", RegexOptions.Compiled);

        private readonly ApplicationDbContext _db;

        public ShiftService(ApplicationDbContext db)
        {
            _db = db;
        }

        public async Task<CashShift?> GetCurrentAsync()
        {
            return await _db.CashShifts
                .Where(s => s.Status == "Open")
                .OrderByDescending(s => s.OpenedAt)
                .FirstOrDefaultAsync();
        }

        public async Task<IReadOnlyList<CashShift>> GetHistoryAsync(int take = 12)
        {
            var safeTake = Math.Clamp(take, 1, 50);
            return await _db.CashShifts
                .Where(s => s.Status == "Closed")
                .OrderByDescending(s => s.ClosedAt ?? s.OpenedAt)
                .Take(safeTake)
                .ToListAsync();
        }

        public async Task<CashShift> OpenAsync(string openedBy, decimal openingFloat = 0, string? notes = null)
        {
            var existing = await GetCurrentAsync();
            if (existing != null)
            {
                throw new InvalidOperationException($"Ca #{existing.Id} đang mở — đóng trước khi mở ca mới.");
            }

            var cleanNotes = SanitizeText(notes);
            var shift = new CashShift
            {
                OpenedBy = string.IsNullOrWhiteSpace(openedBy) ? "unknown" : openedBy.Trim(),
                OpenedAt = DateTime.Now,
                Status = "Open",
                OpeningFloat = openingFloat < 0 ? 0 : openingFloat,
                Notes = string.IsNullOrWhiteSpace(cleanNotes) ? null : Truncate(cleanNotes, MaxNotesLength)
            };
            _db.CashShifts.Add(shift);
            await _db.SaveChangesAsync();
            return shift;
        }

        public async Task<CashShift> RecordCashEventAsync(string actor, string type, decimal amount, string? reason = null)
        {
            if (amount <= 0)
            {
                throw new InvalidOperationException("Số tiền thu/chi két phải lớn hơn 0.");
            }

            var shift = await GetCurrentAsync()
                ?? throw new InvalidOperationException("Chưa có ca đang mở để ghi nhận thu/chi két.");

            var kind = string.Equals(type?.Trim(), "in", StringComparison.OrdinalIgnoreCase) ? "IN" : "OUT";
            var safeReason = Truncate(SanitizeText(string.IsNullOrWhiteSpace(reason) ? "Điều chỉnh két" : reason), 48);
            var timePart = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
            var token = $"[[{kind}|{amount.ToString("0.##", CultureInfo.InvariantCulture)}|{safeReason}|{timePart}]]";

            shift.Notes = ComposeNotesWithinLimit(shift.Notes, additionalHumanNote: null, additionalToken: token);
            await _db.SaveChangesAsync();
            return shift;
        }

        public async Task<CashShift> CloseAsync(string closedBy, string? notes = null, decimal? actualCash = null)
        {
            var shift = await GetCurrentAsync()
                ?? throw new InvalidOperationException("Không có ca đang mở.");

            var (cash, card, mobile, orderCount) = await ComputeTenderTotalsAsync(shift.OpenedAt);

            shift.CashTotal = cash;
            shift.CardTotal = card;
            shift.MobileSimTotal = mobile;
            shift.GrandTotal = cash + card + mobile;
            shift.PaidOrderCount = orderCount;
            shift.ClosedAt = DateTime.Now;
            shift.ClosedBy = string.IsNullOrWhiteSpace(closedBy) ? "unknown" : closedBy.Trim();
            shift.Status = "Closed";

            string? actToken = null;
            if (actualCash.HasValue && actualCash.Value >= 0)
            {
                actToken = $"[[ACT|{actualCash.Value.ToString("0.##", CultureInfo.InvariantCulture)}]]";
            }

            shift.Notes = ComposeNotesWithinLimit(shift.Notes, SanitizeText(notes), actToken);
            await _db.SaveChangesAsync();
            return shift;
        }

        public async Task<decimal> GetExpectedCashAsync(CashShift? shift)
        {
            if (shift == null) return 0m;

            decimal cash = shift.CashTotal;
            if (shift.Status == "Open")
            {
                var live = await ComputeTenderTotalsAsync(shift.OpenedAt);
                cash = live.Cash;
            }

            var parsed = ParseNotes(shift.Notes, shift.OpenedAt, shift.OpenedBy);
            return shift.OpeningFloat + cash + parsed.PaidIn - parsed.PaidOut;
        }

        public async Task<object> MapAsync(CashShift shift)
        {
            decimal cash = shift.CashTotal;
            decimal card = shift.CardTotal;
            decimal mobile = shift.MobileSimTotal;
            int count = shift.PaidOrderCount;

            if (shift.Status == "Open")
            {
                var live = await ComputeTenderTotalsAsync(shift.OpenedAt);
                cash = live.Cash;
                card = live.Card;
                mobile = live.Mobile;
                count = live.OrderCount;
            }

            var parsed = ParseNotes(shift.Notes, shift.OpenedAt, shift.OpenedBy);
            var expectedCash = shift.OpeningFloat + cash + parsed.PaidIn - parsed.PaidOut;
            var grandTotal = cash + card + mobile;
            var isOpen = shift.Status == "Open";
            decimal? resolvedActual = isOpen ? null : (parsed.ActualCash ?? expectedCash);
            var variance = isOpen ? 0m : ((resolvedActual ?? expectedCash) - expectedCash);

            return new
            {
                id = shift.Id,
                status = shift.Status,
                openedAt = shift.OpenedAt,
                closedAt = shift.ClosedAt,
                openedBy = shift.OpenedBy,
                closedBy = shift.ClosedBy,
                openingFloat = shift.OpeningFloat,
                cashTotal = cash,
                cardTotal = card,
                mobileSimTotal = mobile,
                paidIn = parsed.PaidIn,
                paidOut = parsed.PaidOut,
                expectedCash,
                actualCash = resolvedActual,
                variance,
                grandTotal,
                paidOrderCount = count,
                notes = parsed.CleanNotes,
                cashEvents = parsed.Events,
                isOpen
            };
        }

        private async Task<(decimal Cash, decimal Card, decimal Mobile, int OrderCount)> ComputeTenderTotalsAsync(DateTime from)
        {
            var paid = await _db.Payments
                .Where(p =>
                    p.PaymentDate >= from &&
                    (p.Status == "Paid" || p.Status == "Completed"))
                .ToListAsync();

            decimal cash = 0, card = 0, mobile = 0;
            var orderIds = new HashSet<int>();
            foreach (var p in paid)
            {
                orderIds.Add(p.OrderId);
                var method = (p.PaymentMethod ?? "").Trim();
                if (string.Equals(method, PaymentService.MethodCash, StringComparison.OrdinalIgnoreCase))
                    cash += p.Amount;
                else if (string.Equals(method, PaymentService.MethodCard, StringComparison.OrdinalIgnoreCase))
                    card += p.Amount;
                else
                    mobile += p.Amount;
            }

            return (cash, card, mobile, orderIds.Count);
        }

        private static (string CleanNotes, decimal PaidIn, decimal PaidOut, decimal? ActualCash, List<object> Events) ParseNotes(
            string? raw,
            DateTime shiftOpenedAt,
            string actor)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return ("", 0m, 0m, null, new List<object>());
            }

            decimal paidIn = 0m, paidOut = 0m;
            decimal? actualCash = null;
            var events = new List<object>();
            var matches = LedgerTokenRegex.Matches(raw);
            var idx = 1;

            foreach (Match match in matches)
            {
                var kind = match.Groups[1].Value;
                var parts = match.Groups[2].Value.Split('|');
                if (parts.Length == 0) continue;

                if (!decimal.TryParse(parts[0], NumberStyles.Any, CultureInfo.InvariantCulture, out var amount))
                {
                    continue;
                }

                if (kind == "ACT")
                {
                    actualCash = amount;
                    continue;
                }

                var isPaidIn = kind == "IN";
                if (isPaidIn) paidIn += amount;
                else paidOut += amount;

                var reason = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1])
                    ? parts[1]
                    : "Điều chỉnh két";

                var eventTime = shiftOpenedAt;
                if (parts.Length > 2 && TimeSpan.TryParseExact(parts[2], @"hh\:mm", CultureInfo.InvariantCulture, out var ts))
                {
                    eventTime = shiftOpenedAt.Date.Add(ts);
                    if (eventTime < shiftOpenedAt) eventTime = eventTime.AddDays(1);
                }

                events.Insert(0, new
                {
                    id = idx++,
                    type = isPaidIn ? "in" : "out",
                    amount,
                    reason,
                    by = actor,
                    at = eventTime
                });
            }

            var clean = LedgerTokenRegex.Replace(raw, "").Trim();
            clean = clean.Trim('|', ' ');
            return (clean, paidIn, paidOut, actualCash, events);
        }

        private static string? ComposeNotesWithinLimit(string? currentRaw, string? additionalHumanNote, string? additionalToken)
        {
            var existingTokens = new List<string>();
            var humanBase = "";

            if (!string.IsNullOrWhiteSpace(currentRaw))
            {
                foreach (Match match in LedgerTokenRegex.Matches(currentRaw))
                {
                    if (!string.IsNullOrWhiteSpace(additionalToken) &&
                        additionalToken.StartsWith("[[ACT|", StringComparison.Ordinal) &&
                        match.Value.StartsWith("[[ACT|", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    existingTokens.Add(match.Value);
                }
                humanBase = LedgerTokenRegex.Replace(currentRaw, "").Trim().Trim('|', ' ');
            }

            if (!string.IsNullOrWhiteSpace(additionalHumanNote))
            {
                humanBase = string.IsNullOrWhiteSpace(humanBase)
                    ? additionalHumanNote
                    : $"{humanBase} · {additionalHumanNote}";
            }

            if (!string.IsNullOrWhiteSpace(additionalToken))
            {
                existingTokens.Add(additionalToken);
            }

            var tokenBlock = string.Join("", existingTokens);
            if (tokenBlock.Length >= MaxNotesLength)
            {
                // Keep the newest ledger tokens so recent events and ACT count always fit <= 500 chars.
                while (existingTokens.Count > 1 && string.Join("", existingTokens).Length > MaxNotesLength)
                {
                    existingTokens.RemoveAt(0);
                }
                tokenBlock = Truncate(string.Join("", existingTokens), MaxNotesLength);
                return tokenBlock;
            }

            if (string.IsNullOrWhiteSpace(humanBase))
            {
                return string.IsNullOrWhiteSpace(tokenBlock) ? null : tokenBlock;
            }

            if (string.IsNullOrWhiteSpace(tokenBlock))
            {
                return Truncate(humanBase, MaxNotesLength);
            }

            var maxHuman = Math.Max(0, MaxNotesLength - tokenBlock.Length - 1);
            var trimmedHuman = maxHuman > 0 ? Truncate(humanBase, maxHuman) : "";
            return string.IsNullOrWhiteSpace(trimmedHuman) ? tokenBlock : $"{trimmedHuman} {tokenBlock}";
        }

        private static string SanitizeText(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "";
            return input
                .Replace("[[", "(")
                .Replace("]]", ")")
                .Replace("|", "/")
                .Trim();
        }

        private static string Truncate(string value, int maxLength) =>
            value.Length <= maxLength ? value : value[..maxLength];
    }
}
