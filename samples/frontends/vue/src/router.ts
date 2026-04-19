import { createRouter, createWebHashHistory } from "vue-router";

const routes = [
    { path: "/", component: () => import("./views/Restaurants.vue") },
    { path: "/restaurants/:id", component: () => import("./views/Restaurant.vue"), props: true },
    { path: "/checkout", component: () => import("./views/Checkout.vue") },
    { path: "/orders/:id", component: () => import("./views/Order.vue"), props: true },
    { path: "/orders", component: () => import("./views/Orders.vue") },
];

export default createRouter({ history: createWebHashHistory(), routes });
