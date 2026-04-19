import { createConnectionDot } from "./connection-dot";

export function applyLayout(target: HTMLElement): HTMLElement {
    target.innerHTML = "";

    // Header
    const header = document.createElement("header");
    header.className = "app-header";

    const headerInner = document.createElement("div");
    headerInner.className = "app-header-inner";

    const appName = document.createElement("a");
    appName.className = "app-name";
    appName.href = "#/";
    appName.textContent = "SignWeave Delivery";

    const nav = document.createElement("nav");

    const restaurants = document.createElement("a");
    restaurants.href = "#/";
    restaurants.textContent = "Restaurants";

    const orders = document.createElement("a");
    orders.href = "#/orders";
    orders.textContent = "My Orders";

    nav.appendChild(restaurants);
    nav.appendChild(orders);

    const dot = createConnectionDot();

    headerInner.appendChild(appName);
    headerInner.appendChild(nav);
    headerInner.appendChild(dot);
    header.appendChild(headerInner);

    // Main content
    const main = document.createElement("main");
    main.className = "container";

    target.appendChild(header);
    target.appendChild(main);

    return main;
}
