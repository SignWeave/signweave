import { defineStore } from "pinia";
import { ref } from "vue";

// What a page reports to the app shell (App.vue), which stays when the page is left: the error of
// the last load, shown above every page, and how many loads have finished, which the e2e tests
// wait for before they look for an error.
export const useNoticesStore = defineStore("notices", () => {
    const error = ref<string | null>(null);
    const loadsFinished = ref(0);

    function loadStarted() {
        error.value = null;
    }

    function loadFinished(message: string | null) {
        error.value = message;
        loadsFinished.value++;
    }

    return { error, loadsFinished, loadStarted, loadFinished };
});
