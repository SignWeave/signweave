import { subscribe, getState, setError } from "../store";

export function mountErrorToast(): void {
    let toastEl: HTMLElement | null = null;
    let dismissTimer: ReturnType<typeof setTimeout> | null = null;

    function render(message: string | null): void {
        if (dismissTimer !== null) {
            clearTimeout(dismissTimer);
            dismissTimer = null;
        }

        if (toastEl) {
            toastEl.remove();
            toastEl = null;
        }

        if (!message) return;

        const el = document.createElement("div");
        el.className = "error-toast";
        el.textContent = message;
        document.body.appendChild(el);
        toastEl = el;

        dismissTimer = setTimeout(() => {
            setError(null);
        }, 4000);
    }

    subscribe(({ lastError }) => render(lastError));
    render(getState().lastError);
}
