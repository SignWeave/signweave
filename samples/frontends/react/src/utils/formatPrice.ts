export function formatPrice(cents: number): string {
    const euros = Math.floor(cents / 100);
    const c = cents % 100;
    return `€${euros}.${c.toString().padStart(2, "0")}`;
}
