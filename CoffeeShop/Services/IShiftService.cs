using CoffeeShop.Models;

namespace CoffeeShop.Services
{
    public interface IShiftService
    {
        Task<CashShift?> GetCurrentAsync();
        Task<IReadOnlyList<CashShift>> GetHistoryAsync(int take = 12);
        Task<CashShift> OpenAsync(string openedBy, decimal openingFloat = 0, string? notes = null);
        Task<CashShift> RecordCashEventAsync(string actor, string type, decimal amount, string? reason = null);
        Task<CashShift> CloseAsync(string closedBy, string? notes = null, decimal? actualCash = null);
        Task<decimal> GetExpectedCashAsync(CashShift? shift);
        Task<object> MapAsync(CashShift shift);
    }
}
