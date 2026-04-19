export function formatPrice(cents: number): string {
    const euros = Math.floor(cents / 100);
    const c = Math.abs(cents % 100);
    return `€${euros}.${c.toString().padStart(2, "0")}`;
}
