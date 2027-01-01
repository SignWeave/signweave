# Sample-Frontend Style Tokens

The four delivery frontends (`vanilla-ts`, `vue`, `react` and `blazor`) mirror these tokens verbatim; `auth-vue` does not use them. When you edit a token, update the three `src/styles.css` files and Blazor's stylesheets in lockstep. Blazor has the tokens in `wwwroot/css/app.css`, except the page container (`Shared/MainLayout.razor.css`) and the connection-state dot (`Shared/ConnectionDot.razor.css`).

## Colour palette

| Token | Value | Use |
|---|---|---|
| `--bg` | `#ffffff` | page background |
| `--surface` | `#f5f5f5` | card / elevated surface |
| `--primary` | `#1f6feb` | primary action (Add, Place Order) |
| `--danger` | `#d62828` | cancel, destructive |
| `--text` | `#222222` | body text |
| `--muted` | `#6b7280` | secondary text, captions |

### Order status badge colours

| Status | Background | Text |
|---|---|---|
| Placed | `#6b7280` | `#ffffff` |
| Accepted | `#1f6feb` | `#ffffff` |
| Preparing | `#f59e0b` | `#222222` |
| OutForDelivery | `#7c3aed` | `#ffffff` |
| Delivered | `#10b981` | `#ffffff` |
| Cancelled | `#d62828` | `#ffffff` |

## Typography

Font stack: `-apple-system, "Segoe UI", Roboto, sans-serif`.

| Role | Size / line-height / weight |
|---|---|
| H1 | 24px / 32px / 700 |
| H2 | 18px / 24px / 600 |
| Body | 14px / 20px / 400 |
| Caption | 12px / 16px / 400 |

## Spacing

8px grid: 8, 16, 24, 32, 48. Page container: `max-width: 720px; margin: 0 auto; padding: 16px`.

## Currency format

Prices in the backend are `int` cents. Format for display: `€{euros}.{cents.toString().padStart(2, "0")}`, e.g. `€12.90`. No locale is applied.

## Connection-state dot

Small (10px) circle, top-right of the header.

| Connection state | Background |
|---|---|
| Connected | `#10b981` (green) |
| Reconnecting | `#f59e0b` (orange) |
| Disconnected | `#d62828` (red) |
| (no hub active on current screen) | `#6b7280` (grey) |
