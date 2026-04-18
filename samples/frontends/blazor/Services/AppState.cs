using Microsoft.AspNetCore.SignalR.Client;
using SampleBackend.Client.Contracts;

namespace SampleBackend.Blazor.Services;

/// <summary>
/// Scoped (per-circuit) service holding cart contents, connection state, and
/// the last error message for the error-toast. Components subscribe to
/// <see cref="OnChange"/> to trigger re-renders when state changes.
/// </summary>
public sealed class AppState
{
    // ── Cart ────────────────────────────────────────────────────────────────

    private readonly List<CartItem> _cart = [];

    public IReadOnlyList<CartItem> CartItems => _cart;

    public int CartCount => _cart.Sum(i => i.Quantity);

    public int CartTotalCents => _cart.Sum(i => i.Quantity * i.UnitPriceCents);

    public void AddToCart(Guid menuItemId, string name, int unitPriceCents, Guid? restaurantId = null)
    {
        if (restaurantId.HasValue && CurrentRestaurantId == null)
        {
            CurrentRestaurantId = restaurantId;
        }

        var existing = _cart.FirstOrDefault(i => i.MenuItemId == menuItemId);
        if (existing is not null)
        {
            var idx = _cart.IndexOf(existing);
            _cart[idx] = existing with { Quantity = existing.Quantity + 1 };
        }
        else
        {
            _cart.Add(new CartItem(menuItemId, name, 1, unitPriceCents));
        }

        NotifyChange();
    }

    public void IncrementCartItem(Guid menuItemId)
    {
        var existing = _cart.FirstOrDefault(i => i.MenuItemId == menuItemId);
        if (existing is null)
        {
            return;
        }

        var idx = _cart.IndexOf(existing);
        _cart[idx] = existing with { Quantity = existing.Quantity + 1 };
        NotifyChange();
    }

    public void DecrementCartItem(Guid menuItemId)
    {
        var existing = _cart.FirstOrDefault(i => i.MenuItemId == menuItemId);
        if (existing is null)
        {
            return;
        }

        if (existing.Quantity <= 1)
        {
            _cart.Remove(existing);
        }
        else
        {
            var idx = _cart.IndexOf(existing);
            _cart[idx] = existing with { Quantity = existing.Quantity - 1 };
        }

        NotifyChange();
    }

    public void RemoveCartItem(Guid menuItemId)
    {
        _cart.RemoveAll(i => i.MenuItemId == menuItemId);
        NotifyChange();
    }

    public void ClearCart()
    {
        _cart.Clear();
        CurrentRestaurantId = null;
        NotifyChange();
    }

    // ── Current restaurant (for checkout) ───────────────────────────────────

    /// <summary>
    /// The restaurant the user is currently ordering from.
    /// Set when the first item is added to the cart.
    /// </summary>
    public Guid? CurrentRestaurantId { get; private set; }

    public void SetRestaurant(Guid restaurantId)
    {
        CurrentRestaurantId = restaurantId;
    }

    public IReadOnlyList<OrderItemDraft> ToOrderItemDrafts()
        => _cart.Select(i => new OrderItemDraft(i.MenuItemId, i.Quantity)).ToList();

    // ── Hub connection state ─────────────────────────────────────────────────

    private HubConnectionState? _connectionState;

    public HubConnectionState? ConnectionState
    {
        get => _connectionState;
        set
        {
            if (_connectionState != value)
            {
                _connectionState = value;
                NotifyChange();
            }
        }
    }

    // ── Error toast ──────────────────────────────────────────────────────────

    private string? _errorMessage;

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            _errorMessage = value;
            NotifyChange();
        }
    }

    public void ShowError(string message)
    {
        ErrorMessage = message;
        // Auto-dismiss after 4s by firing a background task.
        _ = DismissAfterAsync(TimeSpan.FromSeconds(4));
    }

    private async Task DismissAfterAsync(TimeSpan delay)
    {
        await Task.Delay(delay);
        ErrorMessage = null;
    }

    // ── Change notification ──────────────────────────────────────────────────

    public event Action? OnChange;

    private void NotifyChange() => OnChange?.Invoke();
}

/// <summary>A line item in the in-memory shopping cart.</summary>
public sealed record CartItem(Guid MenuItemId, string Name, int Quantity, int UnitPriceCents);
