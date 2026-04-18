import { startRouter, type Route } from "./router";
import { applyLayout } from "./components/layout";
import { mountCartWidget } from "./components/cart";
import { mountErrorToast } from "./components/error-toast";
import * as restaurants from "./screens/restaurants";
import * as restaurant from "./screens/restaurant";
import * as checkout from "./screens/checkout";
import * as order from "./screens/order";
import * as orders from "./screens/orders";

const app = document.getElementById("app")!;

// Mount global overlays (they manage their own DOM lifecycle)
mountCartWidget();
mountErrorToast();

const routes: Route[] = [
    {
        path: "/",
        render(el, params) {
            const main = applyLayout(el);
            restaurants.render(main, params);
        },
    },
    {
        path: "/restaurants/:id",
        render(el, params) {
            const main = applyLayout(el);
            restaurant.render(main, params);
        },
    },
    {
        path: "/checkout",
        render(el, params) {
            const main = applyLayout(el);
            checkout.render(main, params);
        },
    },
    {
        path: "/orders/:id",
        render(el, params) {
            const main = applyLayout(el);
            order.render(main, params);
        },
    },
    {
        path: "/orders",
        render(el, params) {
            const main = applyLayout(el);
            orders.render(main, params);
        },
    },
];

startRouter(app, routes);
