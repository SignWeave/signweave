// Runs every example of this folder against the example backends (DocsExamplesTests). Not shown
// in the documentation.
import { backendUrl, csrfBackendUrl, csrfWithoutHubsBackendUrl, lighthouseBackendUrl } from "./backend-url";
import { closeSession, createAntiforgeryClient, createAuthenticatedClients, createCookieSessionClient, createCookieSessionClientWithHub, createForbiddenClient, createNotebookClients, createReloadingClient, createRenewingClient, createSharingClient, openSession, signIn, whoAmI, type PageSession, type SharedSessionStore } from "./auth";
import { createNotebookClient, type NotebookClient } from "./generated/client";
import { afterSignIn, createClient, showStatusOnce, watchNotesShared, type SessionStore } from "./entry";
import { colorOptions, highlight, isNoteColor } from "./enums";
import { attach, describeBody, describeExport, downloadTo, readExport } from "./files";
import { showStatus } from "./first-call";
import { createAttachmentsClient, createNotesClient, createSessionClient, createStatusClient } from "./generated/rest-client";
import { createHttpAdapter } from "./generated/runtime/http-client";
import { NoteColor, type Note, type Session } from "./generated/schema";
import { watchNotes } from "./hub";
import { ApiError, handled, isHandled, ok, type HttpAdapter } from "./generated/runtime/http-adapter";
import { accountAfterRenewal, createLeavingClient, discardOnLeave } from "./own-fetch";
import { createLibraryAdapter, reportingRefusals, sendingTheToken, type HttpLibrary } from "./own-adapter";
import { copyTwice, copyTwiceUrl } from "./params";
import { renameLantern } from "./problems";
import { yellowNotes } from "./query";
import { addNote, describeUnexpected, findNote, listWithTimeout, messagesOf, noteOrNothing, noteTitle, reportTitle, titleOrReason } from "./responses";

function expect(condition: unknown, what: string): asserts condition {
    if (!condition) throw new Error(`Example failed: ${what}`);
}

async function main(): Promise<void> {
    // Every URL the examples request, to check what the documentation says is sent.
    const urls: string[] = [];
    const send = globalThis.fetch;
    // #391: while set, a request of the status check fails as a network error would.
    let statusUnreachable = false;
    globalThis.fetch = ((input: string | URL | Request, init?: RequestInit) => {
        urls.push(input instanceof Request ? input.url : String(input));
        if (statusUnreachable && String(input).endsWith("/status")) return Promise.reject(new TypeError("fetch failed"));
        return send(input, init);
    }) as typeof fetch;

    // Getting started.
    const status = await showStatus(backendUrl);
    expect(status === "Version 1.4.0, 0 notes", `first call: ${status}`);

    // Signing in, and a client that sends the token.
    const sessions = createSessionClient(createHttpAdapter({ baseUrl: backendUrl }));
    expect((await signIn(sessions, "ann", "wrong")) === undefined, "a wrong password is the 401 arm");
    const session = await signIn(sessions, "ann", "secret");
    expect(session, "sign in");
    const signedIn: SessionStore = { current: session };
    const { notes } = createAuthenticatedClients(backendUrl, signedIn);

    // One client: a wrong password is the 401 arm of the sign-in, a 401 elsewhere ends the session.
    {
        const store: SessionStore = {};
        const ended: string[] = [];
        const app = createNotebookClients(backendUrl, store, (operation) => ended.push(`${operation.controller}.${operation.action}`));
        expect((await signIn(app.session, "ann", "wrong")) === undefined && ended.length === 0, "one client: a wrong password does not end the session");
        store.current = await signIn(app.session, "ann", "secret");
        expect(store.current, "one client: sign in");
        expect((await app.notes.list({})).status === 200 && ended.length === 0, "one client: the token is sent");
        await send(`${backendUrl}/test/expire-tokens`, { method: "POST" });
        const afterExpiry = await app.notes.list({});
        expect(!afterExpiry.unexpected && afterExpiry.status === 401, "one client: the 401 arm after the session ended");
        expect(afterExpiry.handled === true && isHandled(afterExpiry), "one client: the 401 arm is marked as handled");
        expect(ended.join() === "notes.list" && store.current === undefined, `one client: the session ended once: ${ended.join()}`);
    }

    // onResponse: the 409 the hook handles reaches the caller marked; the page loads again once.
    {
        let reloads = 0;
        // A session of its own: the one above has ended.
        const client = createReloadingClient(backendUrl, { current: await signIn(sessions, "ann", "secret") }, () => reloads++);
        const before = await client.rest.notes.list({});
        expect(before.status === 200 && !isHandled(before), "on response: a 200 as it is");
        await send(`${backendUrl}/test/change-context`, { method: "POST" });
        const changed = await client.rest.notes.list({});
        expect(changed.status === 409 && changed.handled === true, "on response: the 409 is marked as handled");
        const failed: unknown = await (async () => {
            await send(`${backendUrl}/test/change-context`, { method: "POST" });
            return ok(client.rest.notes.list({})).then(() => undefined, (e: unknown) => e);
        })();
        expect(failed instanceof ApiError && isHandled(failed), "on response: ok() throws an ApiError that is handled");
        expect(reloads === 1, `on response: the page loads again once: ${reloads}`);
    }

    // Response arms.
    const added = await addNote(notes, "Milk");
    expect(!Array.isArray(added) && added.color === "yellow", "the 201 arm");
    const refused = await addNote(notes, " ");
    expect(Array.isArray(refused) && refused[0] === "A note needs a title.", "the 400 arm");
    expect((await findNote(notes, added.id))?.title === "Milk", "the 200 arm");
    expect((await findNote(notes, 999)) === undefined, "the 404 arm");
    const withoutToken = createNotesClient(createHttpAdapter({ baseUrl: backendUrl }));
    expect(await findNote(withoutToken, added.id).then(() => false, (e: Error) => e.message === "Sign in first."), "the 401 arm");
    // "Just the value or throw": ok(), expectStatus() and ApiError of the runtime.
    expect((await noteTitle(notes, added.id)) === "Milk", "ok: the body of the 2xx arm");
    const missing: unknown = await noteTitle(notes, 999).then(() => undefined, (e: unknown) => e);
    expect(missing instanceof ApiError && missing.status === 404 && missing.response.status === 404, "ok: the 404 arm throws");
    const denied: unknown = await noteTitle(withoutToken, added.id).then(() => undefined, (e: unknown) => e);
    expect(denied instanceof ApiError && denied.status === 401, "ok: the 401 arm throws");
    const firstPage = await ok(notes.list({}));
    expect(firstPage.total === 1 && firstPage.items[0]?.title === "Milk", "ok: the 2xx body keeps its type");
    expect((await noteOrNothing(notes, added.id))?.title === "Milk", "expectStatus: the 200 arm");
    expect((await noteOrNothing(notes, 999)) === undefined, "expectStatus: the 404 arm");
    const refusedByExpectStatus: unknown = await noteOrNothing(withoutToken, added.id).then(() => undefined, (e: unknown) => e);
    expect(refusedByExpectStatus instanceof ApiError && refusedByExpectStatus.status === 401, "expectStatus: the 401 arm throws");
    expect((await titleOrReason(notes, added.id)) === "Milk", "isErrorOf: no error");
    expect((await titleOrReason(notes, 999)) === "There is no note 999.", "isErrorOf: the 404 arm with its body");
    expect((await titleOrReason(withoutToken, added.id)) === "Sign in first.", "isErrorOf: the 401 arm");
    expect(describeUnexpected({ status: 502, body: "Bad Gateway" }) === "HTTP 502: Bad Gateway", "the catch-all arm, text");
    expect(describeUnexpected({ status: 500, body: "{}", json: { message: "down" } }) === "down", "the catch-all arm, JSON");

    // One error display: the same function for the errors of three operations, and for no response.
    const shown = async (call: Promise<unknown>): Promise<string> => messagesOf(await call.then(() => undefined, (e: unknown) => e)).join();
    expect((await shown(ok(notes.create({ title: " " })))) === "title: A note needs a title.", "the error display: a validation error");
    expect((await shown(ok(notes.get(999)))) === "There is no note 999.", "the error display: the title of a problem");
    expect((await shown(ok(withoutToken.list({})))) === "The server answered 401.", "the error display: no problem");
    expect(messagesOf(new TypeError("fetch failed")).join() === "The server could not be reached.", "the error display: no response");

    // The values of a string enum.
    expect(colorOptions.join() === "plain,yellow,red", `the values of a string enum: ${colorOptions.join()}`);
    expect(isNoteColor("red") && !isNoteColor("Red"), "a value is a wire name, not a C# name");
    expect(highlight === "yellow" && added.color === NoteColor.Yellow, "a member is its wire name");

    // A query object.
    const yellow = await yellowNotes(notes, "mil");
    expect(yellow.length === 1 && yellow[0]?.id === added.id, "the query object");
    expect(urls.at(-1) === `${backendUrl}/notes?Text=mil&Color=Yellow&Tags=home&Tags=urgent&PageSize=50`, `the query: ${urls.at(-1)}`);

    // Query and header values: the params object of a method.
    {
        const copies = await copyTwice(notes, added.id, "k-1", AbortSignal.timeout(10_000));
        expect(urls.at(-1) === `${backendUrl}/notes/${added.id}/copies?count=2`, `the params object: ${urls.at(-1)}`);
        expect(copyTwiceUrl(notes, added.id) === urls.at(-1), "the params object: url() takes the same values");
        expect(copies.length === 2 && copies.every((copy) => copy.title === "Milk"), "the params object: the query value");
        const again = await copyTwice(notes, added.id, "k-1", AbortSignal.timeout(10_000));
        expect(again.map((copy) => copy.id).join() === copies.map((copy) => copy.id).join(), "the params object: the header value");
        for (const copy of copies) await ok(notes.delete(copy.id));
    }

    // The token expires: the next request is answered with 401, the session is renewed once,
    // and the request is sent again.
    await send(`${backendUrl}/test/expire-tokens`, { method: "POST" });
    const before = urls.length;
    const listed = await listWithTimeout(notes, 10_000);
    expect(listed.status === 200, "a request after the token expired");
    expect(urls.slice(before).map((url) => url.slice(backendUrl.length)).join(" ") === "/notes /session/refresh /notes", "one renewal, one repetition");

    // Another tab renewed the session while a request was on its way: sent again with the new token, no renewal.
    {
        await send(`${backendUrl}/test/expire-tokens`, { method: "POST" });
        const otherTab = await signIn(sessions, "ann", "secret");
        expect(otherTab, "sign in in another tab");
        const stale = signedIn.current;
        const start = urls.length;
        // The request goes out with the stale session; once it is sent, the store has the other tab's.
        const shared: SessionStore = {
            get current(): Session | undefined { return urls.length === start ? stale : otherTab; },
            set current(_: Session | undefined) { /* not renewed here */ },
        };
        const { notes: tabNotes } = createAuthenticatedClients(backendUrl, shared);
        expect((await tabNotes.list({})).status === 200, "a request after another tab renewed the session");
        expect(urls.slice(start).map((url) => url.slice(backendUrl.length)).join(" ") === "/notes /notes", "no renewal of its own");
    }

    // #401: which 401s take part in onUnauthorized. account.get deals with its own.
    {
        const passing = globalThis.fetch;
        const sent: string[] = [];
        const count = (path: string): number => sent.filter((one) => one === path).length;
        // The renewal is held until this many requests have their answer, so that their 401s overlap.
        let awaited = 0;
        let release: () => void = () => undefined;
        let answered: Promise<void> = Promise.resolve();
        let refused: string | undefined;
        globalThis.fetch = (async (input: string | URL | Request, init?: RequestInit) => {
            const path = String(input).slice(backendUrl.length);
            sent.push(path);
            if (path === "/session/refresh") await answered;
            if (path === refused) return new Response(null, { status: 401 });
            const answer = await passing(input, init);
            if (path !== "/session/refresh" && --awaited === 0) release();
            return answer;
        }) as typeof fetch;
        const ended: string[] = [];
        const endings = (): number => ended.length;
        const store: SessionStore = {};
        const { client, signedInUser } = createRenewingClient(backendUrl, store, () => ended.push("ended"));

        // Nobody signed in: the 401 of account.get renews nothing and ends nothing.
        expect((await signedInUser()) === undefined && sent.join() === "/account" && endings() === 0, `which 401s, nobody signed in: ${sent.join()}`);

        // The token has expired. Both renew, through one function: the refresh token is spent once.
        store.current = await signIn(sessions, "ann", "secret");
        await send(`${backendUrl}/test/expire-tokens`, { method: "POST" });
        sent.length = 0;
        awaited = 2;
        answered = new Promise((resolve) => { release = resolve; });
        const [user, listed] = await Promise.all([signedInUser(), client.rest.notes.list({})]);
        expect(user === "ann" && listed.status === 200 && listed.handled === undefined, `which 401s, both renewed: ${user}, ${listed.status}`);
        expect(count("/session/refresh") === 1 && count("/account") === 2 && count("/notes") === 2 && endings() === 0, `which 401s, one renewal: ${sent.join()}`);

        // Renewed, sent again and refused all the same, twice: onResponse ends the session once.
        refused = "/notes";
        const both = await Promise.all([client.rest.notes.list({}), client.rest.notes.list({})]);
        refused = undefined;
        expect(both.every((arm) => arm.status === 401 && arm.handled === true) && endings() === 1 && store.current === undefined, `which 401s, refused after the renewal: ${endings()}`);

        // A session that cannot be renewed any more: onUnauthorized ends it, once for both requests.
        store.current = { accessToken: "gone", refreshToken: "gone" };
        sent.length = 0;
        const over = await Promise.all([client.rest.notes.list({}), client.rest.notes.list({})]);
        globalThis.fetch = passing;
        expect(over.every((arm) => arm.status === 401 && arm.handled === true) && endings() === 2, `which 401s, the session is over: ${endings()}`);
        expect(count("/session/refresh") === 1 && count("/notes") === 2, `which 401s, one try to renew: ${sent.join()}`);
    }

    // The same client against prepared answers: a backend that takes the newest access token only,
    // and answers that arrive in an order the example backend does not give.
    {
        const passing = globalThis.fetch;
        const sent: string[] = [];
        const refused = (): Response => new Response(null, { status: 401 });
        const session = (name: string): Session => ({ accessToken: name, refreshToken: `refresh-${name}` });
        /** The client of the example. answer gets the path and the token of each request, and answers it. */
        const prepared = (current: Session | undefined, answer: (path: string, token: string | undefined) => Response | Promise<Response>) => {
            sent.length = 0;
            globalThis.fetch = (async (input: string | URL | Request, init?: RequestInit) => {
                const token = new Headers(init?.headers).get("Authorization")?.slice("Bearer ".length);
                sent.push(`${String(input)} ${token ?? "-"}`);
                return answer(String(input), token);
            }) as typeof fetch;
            const store: SessionStore = current ? { current } : {};
            const ended: string[] = [];
            return { store, ended, ...createRenewingClient("", store, () => ended.push("ended")) };
        };
        const gate = (): { opened: Promise<void>; open: () => void } => {
            let open: () => void = () => undefined;
            const opened = new Promise<void>((resolve) => { open = resolve; });
            return { opened, open };
        };

        // Nobody signed in, and another operation than account.get: nothing has dealt with its 401.
        {
            const { client, ended } = prepared(undefined, refused);
            const arm = await client.rest.notes.list({});
            expect(arm.status === 401 && arm.handled === undefined && ended.length === 0, `which 401s, a list while nobody is signed in: ${arm.status}, handled ${arm.handled}`);
            expect(sent.join() === "/notes -", `which 401s, a list while nobody is signed in, sent: ${sent.join()}`);
        }

        // The 401 of account.get arrives when the other request has renewed the session already.
        {
            let newest = "a0-expired";
            let refreshes = 0;
            const repeated = gate();
            const asked = gate();
            const { client, signedInUser, store, ended } = prepared(session("a0"), async (path, token) => {
                if (path === "/session/refresh") {
                    newest = `a${++refreshes}`;
                    return Response.json(session(newest));
                }
                if (path === "/account" && token === "a0") await repeated.opened;
                if (path === "/notes" && token !== "a0") {
                    repeated.open();
                    await asked.opened;
                }
                return token === newest ? Response.json({ user: "ann" }) : refused();
            });
            const listing = client.rest.notes.list({});
            const user = await signedInUser();
            asked.open();
            const listed = await listing;
            expect(refreshes === 1 && user === "ann", `which 401s, renewed before the 401 of account.get arrives: ${user}, ${sent.join()}`);
            expect(listed.status === 200 && ended.length === 0 && store.current?.accessToken === "a1", `which 401s, the session after that: ${listed.status}, ended ${ended.length}`);
        }

        // Two requests are refused after the renewal, and the user signs in again between the two 401s.
        {
            const signedInAgain = gate();
            let repeats = 0;
            const { client, store, ended } = prepared(session("a0"), async (path, token) => {
                if (path === "/session/refresh") return Response.json(session("a1"));
                if (token === "a1" && ++repeats === 2) await signedInAgain.opened;
                return refused();
            });
            const both = [client.rest.notes.list({}), client.rest.notes.list({})];
            const first = await Promise.race(both);
            expect(first.handled === true && ended.length === 1 && store.current === undefined, `which 401s, refused after the renewal: ended ${ended.length}`);
            store.current = session("b0");
            signedInAgain.open();
            const late = (await Promise.all(both)).filter((arm) => arm !== first);
            expect(store.current?.accessToken === "b0" && ended.length === 1, `which 401s, a late 401 of the session before: ended ${ended.length}`);
            expect(late.length === 1 && late[0]?.status === 401 && late[0].handled === undefined, `which 401s, the late 401 is the caller's: handled ${late[0]?.handled}`);
        }

        // The user signs out, or in again, while the renewal is on its way: its answer is about a session that is gone.
        for (const next of [undefined, session("b0")]) {
            for (const renewed of [Response.json(session("a1")), refused()]) {
                const renewing = gate();
                const changed = gate();
                const { client, store, ended } = prepared(session("a0"), async (path, token) => {
                    if (path !== "/session/refresh") return token === "b0" ? Response.json({}) : refused();
                    renewing.open();
                    await changed.opened;
                    return renewed;
                });
                const listing = client.rest.notes.list({});
                await renewing.opened;
                store.current = next;
                changed.open();
                const arm = await listing;
                const what = `which 401s, signed ${next ? "in again" : "out"} during a renewal (${renewed.status})`;
                expect(store.current?.accessToken === next?.accessToken && ended.length === 0, `${what}: ${store.current?.accessToken}, ended ${ended.length}`);
                expect(arm.status === (next ? 200 : 401), `${what}: ${arm.status}`);
            }
        }

        // #423: one client that ends the session. Signed in again while a request with the old token is on its way.
        {
            const signedInAgain = gate();
            const { store } = prepared(session("a0"), async () => {
                await signedInAgain.opened;
                return refused();
            });
            const ends: string[] = [];
            const late = createNotebookClients("", store, ({ action }) => ends.push(action)).notes.list({});
            while (sent.length === 0) await Promise.resolve();
            store.current = session("b0");
            signedInAgain.open();
            const arm = await late;
            expect(arm.status === 401 && arm.handled === undefined, `one client, a late 401 is the caller's: ${arm.status}, handled ${arm.handled}`);
            expect(store.current?.accessToken === "b0" && ends.length === 0, `one client, a late 401 leaves the new session: ${store.current?.accessToken}, ended ${ends.join()}`);
        }

        // #423: the same for the two examples that renew the session in onUnauthorized itself.
        for (const [name, listOf] of [
            ["bearer", (store: SessionStore) => createAuthenticatedClients("", store).notes.list({})],
            ["entry point", (store: SessionStore) => createClient("", store).rest.notes.list({})],
        ] as const) {
            for (const next of [undefined, session("b0")]) {
                for (const renewed of [Response.json(session("a1")), refused()]) {
                    const renewing = gate();
                    const changed = gate();
                    const { store } = prepared(session("a0"), async (path, token) => {
                        if (path !== "/session/refresh") return token === "b0" ? Response.json({}) : refused();
                        renewing.open();
                        await changed.opened;
                        return renewed;
                    });
                    const listing = listOf(store);
                    await renewing.opened;
                    store.current = next;
                    changed.open();
                    const arm = await listing;
                    const what = `${name}, signed ${next ? "in again" : "out"} during a renewal (${renewed.status})`;
                    expect(store.current?.accessToken === next?.accessToken, `${what}: ${store.current?.accessToken}`);
                    expect(arm.status === (next ? 200 : 401), `${what}: ${arm.status}`);
                }
            }
        }

        // #432: ann signs out and bob signs in while her request is on its way. In each example that
        // repeats a request, it is not sent once more as bob, and his own one is.
        const switching: [string, (store: SharedSessionStore) => { list: () => Promise<{ status: number }>; signOut: () => void; signIn: () => Promise<unknown> }][] = [
            ["entry point", (store) => {
                const client = createClient("", store);
                return { list: () => client.rest.notes.list({}), signOut: () => closeSession(client, store), signIn: () => openSession(client, store, "bob", "secret") };
            }],
            ["which 401s", (store) => {
                const { client } = createRenewingClient("", store, () => undefined);
                return { list: () => client.rest.notes.list({}), signOut: () => closeSession(client, store), signIn: () => openSession(client, store, "bob", "secret") };
            }],
            ["bearer", (store) => {
                const { notes, session: sessionsOf, sessionChanged } = createAuthenticatedClients("", store);
                return {
                    list: () => notes.list({}),
                    signOut: () => { store.current = undefined; sessionChanged(); },
                    signIn: async () => { store.current = await signIn(sessionsOf, "bob", "secret"); sessionChanged(); },
                };
            }],
            // No call of sessionChanged: the id of the store says it.
            ["sessionKey", (store) => {
                store.id = "1";
                const client = createSharingClient("", store, async () => { store.current = session("b1"); return true; });
                return {
                    list: () => client.rest.notes.list({}),
                    signOut: () => { store.id = undefined; store.current = undefined; },
                    signIn: async () => { const opened = await signIn(client.rest.session, "bob", "secret"); store.id = "2"; store.current = opened; },
                };
            }],
        ];
        for (const [name, create] of switching) {
            const signedIn = gate();
            const { store } = prepared(session("a0"), async (path, token) => {
                if (path === "/session") return Response.json(session("b0"));
                if (path === "/session/refresh") return Response.json(session("b1"));
                if (token === "a0") await signedIn.opened;
                return token === "b1" ? Response.json({}) : refused();
            });
            const page = create(store);
            const annes = page.list();
            page.signOut();
            await page.signIn();
            signedIn.open();
            const arm = await annes;
            expect(arm.status === 401 && !sent.some((line) => line.startsWith("/notes b")), `${name}, another user signed in: ${arm.status}, ${sent.join()}`);
            const bobs = await page.list();
            expect(bobs.status === 200 && store.current?.accessToken === "b1", `${name}, the requests of the new session are renewed: ${bobs.status}, ${sent.join()}`);
        }

        // Bob's token is refused while ann's is still being renewed: his renewal is one of its own.
        {
            const renewing = gate();
            const annesRenewal = gate();
            const { client, store, ended } = prepared(session("a0"), async (path, token) => {
                if (path === "/session") return Response.json(session("b0"));
                if (path !== "/session/refresh") return token === "b1" ? Response.json({}) : refused();
                if (token === "b0") return Response.json(session("b1"));
                renewing.open();
                await annesRenewal.opened;
                return Response.json(session("a1"));
            });
            const annes = client.rest.notes.list({});
            await renewing.opened;
            closeSession(client, store);
            await openSession(client, store, "bob", "secret");
            const bobs = client.rest.notes.list({});
            const bob = await Promise.race([bobs, new Promise<undefined>((resolve) => { setTimeout(() => resolve(undefined), 50); })]);
            annesRenewal.open();
            const ann = await annes;
            await bobs;
            expect(bob?.status === 200 && store.current?.accessToken === "b1" && ended.length === 0, `which 401s, two renewals at once: ${bob?.status}, ${store.current?.accessToken}, ended ${ended.length}`);
            expect(ann.status === 401, `which 401s, the renewal of the session before: ${ann.status}, ${sent.join()}`);
        }
        globalThis.fetch = passing;
    }

    // #402: a fetch of the client's own. In a test, the prepared answers of this client only.
    {
        const start = urls.length;
        const renewed = await accountAfterRenewal();
        expect(renewed.account.user === "ann", `own fetch, in a test: ${renewed.account.user}`);
        expect(renewed.sent.join() === "GET /account Bearer expired,GET /account Bearer renewed", `own fetch, what was sent: ${renewed.sent.join()}`);
        expect(urls.length === start, "own fetch: the global fetch is not called");
    }
    // While the page goes away: a request with keepalive, started by the event.
    {
        const store: SessionStore = { current: await signIn(sessions, "ann", "secret") };
        const leaving = createLeavingClient(backendUrl, store);
        const editor = createNotesClient(createHttpAdapter({ baseUrl: backendUrl, headers: () => ({ Authorization: `Bearer ${store.current?.accessToken}` }) }));
        const empty = await addNote(editor, "Untitled");
        expect(!Array.isArray(empty), "keepalive: the note of the editor");
        const passing = globalThis.fetch;
        const alive: string[] = [];
        globalThis.fetch = ((input: string | URL | Request, init?: RequestInit) => {
            alive.push(`${init?.method} ${String(input).slice(backendUrl.length)} ${init?.keepalive}`);
            return passing(input, init);
        }) as typeof fetch;
        const page = new EventTarget();
        discardOnLeave(leaving, page, empty.id);
        page.dispatchEvent(new Event("pagehide"));
        for (let i = 0; i < 400 && alive.length === 0; i++) await new Promise((resolve) => setTimeout(resolve, 5));
        globalThis.fetch = passing;
        let left = await findNote(editor, empty.id);
        for (let i = 0; i < 400 && left !== undefined; i++) {
            await new Promise((resolve) => setTimeout(resolve, 5));
            left = await findNote(editor, empty.id);
        }
        expect(alive.join() === `DELETE /notes/${empty.id} true` && left === undefined, `keepalive: ${alive.join()}`);
    }

    // Files.
    const attachments = createAttachmentsClient(createHttpAdapter({ baseUrl: backendUrl }));
    const attachment = await attach(attachments, new File(["hello"], "hello.txt", { type: "text/plain" }), "greeting");
    expect(attachment.fileName === "hello.txt" && attachment.size === 5 && attachment.caption === "greeting", "the upload");
    const exported = await readExport(attachments);
    expect(exported.name === "attachments.csv" && exported.text === `${attachment.id},hello.txt,5`, "the download");
    const described = await describeExport(attachments);
    expect(described === "attachments.csv (text/csv, 13 bytes)", `the file response: ${described}`);
    const chunks: Uint8Array[] = [];
    const target = (): WritableStream<Uint8Array> => new WritableStream({ write: (chunk) => void chunks.push(chunk) });
    expect(await downloadTo(attachments, attachment.id, target()), "the download as a stream");
    expect(new TextDecoder().decode(chunks[0]) === "hello", "the streamed bytes");
    expect(!(await downloadTo(attachments, 999, target())), "the 404 arm of a download");
    expect((await describeBody(await ok(attachments.export()))) === "file attachments.csv", "a file response is one");
    const lookalike = await describeBody(JSON.parse('{"fileName":"x.csv"}'));
    expect(lookalike === 'JSON {"fileName":"x.csv"}', `a JSON object with a file name is no file response: ${lookalike}`);

    // An adapter of one's own, on a library that is not fetch.
    const library: HttpLibrary = {
        async send(request) {
            const answer = await send(backendUrl + request.url, {
                method: request.method,
                ...(request.headers && { headers: request.headers }),
                ...(request.data !== undefined && { body: request.data }),
            });
            return { status: answer.status, headers: Object.fromEntries(answer.headers.entries()), data: await answer.blob() };
        },
    };
    expect((await ok(createStatusClient(createLibraryAdapter(library)).get())).version === "1.4.0", "an adapter of one's own");

    // A wrapper that reads a clone of the response and hands the response itself on.
    const codes: string[] = [];
    const refusing: HttpAdapter = {
        request: async () => new Response(JSON.stringify({ code: "plan-expired" }), { status: 403, headers: { "Content-Type": "application/json" } }),
    };
    const refused403 = await createNotesClient(reportingRefusals(refusing, (code) => codes.push(code))).get(1);
    expect(codes.join() === "plan-expired", "the wrapper read the 403's code from a clone");
    expect(refused403.unexpected && refused403.status === 403 && refused403.body === '{"code":"plan-expired"}', "the client still read the body");
    const libraryRefusing: HttpLibrary = {
        send: async () => ({ status: 403, headers: { "content-type": "application/json" }, data: new Blob(['{"code":"read-only"}']) }),
    };
    const refusedByLibrary = await createNotesClient(reportingRefusals(createLibraryAdapter(libraryRefusing), (code) => codes.push(code))).get(1);
    expect(codes.join() === "plan-expired,read-only" && refusedByLibrary.unexpected && refusedByLibrary.body === '{"code":"read-only"}', "the clone of an adapter of one's own");
    expect((await ok(createStatusClient(reportingRefusals(createHttpAdapter({ baseUrl: backendUrl }), (code) => codes.push(code))).get())).version === "1.4.0", "the wrapper passes other responses on");

    // A wrapper that decides on the operation: the token for operations that are not anonymous only.
    {
        const sent: string[] = [];
        const shipped = createHttpAdapter({ baseUrl: backendUrl });
        const recording: HttpAdapter = {
            request(req) {
                sent.push(`${req.operation.controller}.${req.operation.action} ${req.headers?.["Authorization"] === undefined ? "without" : "with"} token`);
                return shipped.request(req);
            },
        };
        let token: string | undefined;
        const wrapped = sendingTheToken(recording, () => token);
        token = (await signIn(createSessionClient(wrapped), "ann", "secret"))?.accessToken;
        expect((await createNotesClient(wrapped).list({})).status === 200, "the wrapper sends the token");
        expect(sent.join() === "session.open without token,notes.list with token", `the wrapper decides on the operation: ${sent.join()}`);
    }

    // A header against CSRF with the writing requests only, against the backend behind the rule.
    {
        const ended: string[] = [];
        const page: PageSession = { signedIn: false };
        const fixed = createCookieSessionClient(csrfBackendUrl, page, () => ended.push("ended"));
        expect((await fixed.rest.status.get()).status === 200, "the CSRF header: a reading request");
        expect((await fixed.rest.session.open({ user: "ann", password: "wrong" })).status === 401, "the CSRF header: a writing request");
        const refusedWithout = await createNotebookClient({ baseUrl: csrfBackendUrl }).rest.session.open({ user: "ann", password: "wrong" });
        expect(refusedWithout.status === 403, `the rule refuses a writing request without the header: ${refusedWithout.status}`);

        // The hub: its negotiation is refused without the header, and connects with the builder's.
        const csrfSession: SessionStore = { current: await signIn(fixed.rest.session, "ann", "secret") };
        expect(csrfSession.current, "the CSRF header: sign in");
        const withoutHubHeader = createNotebookClient({ baseUrl: csrfBackendUrl, accessTokenFactory: () => csrfSession.current?.accessToken, headers: () => ({ "X-CSRF-Protection": "1" }) });
        const refusedHub: unknown = await withoutHubHeader.hubs.notes.start().then(() => undefined, (e: unknown) => e);
        expect(refusedHub instanceof Error && refusedHub.message.includes("403"), `the hub without the header: ${String(refusedHub)}`);
        await withoutHubHeader.stop();
        const withHub = createCookieSessionClientWithHub(csrfBackendUrl, csrfSession);
        await withHub.hubs.notes.start();
        expect(withHub.hubs.notes.state === "Connected" && typeof (await withHub.hubs.notes.client.countNotes()) === "number", "the hub with the header of withUrl, and the token of the entry point");
        await withHub.stop();

        // The rule without the hubs' paths: the hub connects without the header, a writing request still needs it.
        const exempt = createNotebookClient({ baseUrl: csrfWithoutHubsBackendUrl, accessTokenFactory: () => csrfSession.current?.accessToken });
        expect((await exempt.rest.session.open({ user: "ann", password: "wrong" })).status === 403, "the rule without the hubs: a writing request");
        const exemptSession = await signIn(createCookieSessionClient(csrfWithoutHubsBackendUrl, { signedIn: false }, () => undefined).rest.session, "ann", "secret");
        expect(exemptSession, "the rule without the hubs: sign in");
        const exemptHub = createNotebookClient({ baseUrl: csrfWithoutHubsBackendUrl, accessTokenFactory: () => exemptSession.accessToken });
        await exemptHub.hubs.notes.start();
        expect(exemptHub.hubs.notes.state === "Connected", "the rule without the hubs: the hub connects without the header");
        await exemptHub.stop();
        await exempt.stop();

        // #391: who is signed in. No session known: the 401 of account.get reaches onUnauthorized,
        // which returns false, and whoAmI gets the 401 arm, unmarked; nothing ends a session.
        const unauthorized: string[] = [];
        expect((await whoAmI(fixed, page)) === undefined && !page.signedIn && ended.length === 0, `who am I, no session: ${ended.join()}`);
        const asIs = await fixed.rest.account.get();
        expect(!asIs.unexpected && asIs.status === 401 && asIs.handled === undefined && !isHandled(asIs), "who am I, no session: the 401 arm as it is");
        // onUnauthorized is called for it: the operation requires authorization.
        const probe = createNotebookClient({ baseUrl: csrfBackendUrl, credentials: "include", onUnauthorized: ({ operation }) => { unauthorized.push(`${operation.controller}.${operation.action} ${operation.anonymous}`); return false; } });
        await probe.rest.account.get();
        expect(unauthorized.join() === "account.get false", `who am I: onUnauthorized is called: ${unauthorized.join()}`);
        // A session the page knows of has ended: the 401 ends it once, marked as handled.
        page.signedIn = true;
        const endedArm = await fixed.rest.notes.list({});
        expect(!endedArm.unexpected && endedArm.status === 401 && endedArm.handled === true, "who am I: a known session ends with a handled 401");
        expect(ended.join() === "ended" && !page.signedIn, `who am I: the session ended once: ${ended.join()}`);
        // A session (here a token, as the example backend has no cookie): whoAmI says so.
        const withToken = createNotebookClient({ baseUrl: csrfBackendUrl, accessTokenFactory: () => csrfSession.current?.accessToken });
        expect((await whoAmI(withToken, page))?.user === "ann" && page.signedIn, "who am I: signed in");
        // Another answer than 401 leaves the flag alone: here a 403.
        await send(`${csrfBackendUrl}/test/forbid`, { method: "POST" });
        const failedWho: unknown = await whoAmI(withToken, page).then(() => undefined, (e: unknown) => e);
        await send(`${csrfBackendUrl}/test/allow`, { method: "POST" });
        expect(failedWho instanceof Error && failedWho.message === "Who am I: HTTP 403" && page.signedIn, `who am I: a 403 leaves the flag: ${String(failedWho)}`);
        page.signedIn = false;

        // #397: onUnauthorized decides when the 401 arrives, by the flag as it is then. The answers
        // are held until the flag has changed.
        {
            let sent = 0;
            const gates: (() => void)[] = [];
            const release = (): void => gates.shift()?.();
            const passing = globalThis.fetch;
            globalThis.fetch = (async (input: string | URL | Request, init?: RequestInit) => {
                sent++;
                const gate = new Promise<void>((resolve) => { gates.push(resolve); });
                const response = await passing(input, init);
                await gate;
                return response;
            }) as typeof fetch;
            const arrival = async (before: boolean, after: boolean, call: () => Promise<{ status: number; handled?: true }>) => {
                page.signedIn = before;
                const start = sent;
                const answer = call();
                for (let i = 0; i < 400 && sent === start; i++) await new Promise((resolve) => setTimeout(resolve, 5));
                page.signedIn = after;
                release();
                const result = await answer;
                return `${result.status} handled ${result.handled === true}, ended ${ended.length}, signed in ${page.signedIn}`;
            };
            // Sent in a session, signed out before the 401 arrives: no session known, the caller gets the arm.
            const signedOutMeanwhile = await arrival(true, false, () => fixed.rest.notes.list({}));
            // Sent without a session, signed in before the 401 arrives: the hook ends the new session.
            const signedInMeanwhile = await arrival(false, true, () => fixed.rest.account.get());
            // Two requests sent in a session: the first 401 ends it in the hook. The second, sent before
            // that call finished, takes its outcome when it arrives: handled, and the hook is not called again.
            page.signedIn = true;
            const start = sent;
            const first = fixed.rest.notes.list({});
            const second = fixed.rest.notes.list({});
            for (let i = 0; i < 400 && sent < start + 2; i++) await new Promise((resolve) => setTimeout(resolve, 5));
            release();
            const firstArm = await first;
            release();
            const secondArm = await second;
            const sharedCall = `${firstArm.status} ${firstArm.handled === true}, ${secondArm.status} ${secondArm.handled === true}, ended ${ended.length}`;
            globalThis.fetch = passing;
            expect(sharedCall === "401 true, 401 true, ended 3", `onUnauthorized, one call for the requests sent before it finished: ${sharedCall}`);
            expect(signedOutMeanwhile === "401 handled false, ended 1, signed in false", `onUnauthorized on arrival, signed out meanwhile: ${signedOutMeanwhile}`);
            expect(signedInMeanwhile === "401 handled true, ended 2, signed in false", `onUnauthorized on arrival, signed in meanwhile: ${signedInMeanwhile}`);
            page.signedIn = false;
        }

        const antiforgery = createAntiforgeryClient(backendUrl, () => "theme=dark; XSRF-TOKEN=token%2B1");
        expect((await antiforgery.rest.status.get()).status === 200, "the antiforgery token: a reading request");
        expect((await antiforgery.rest.session.open({ user: "ann", password: "wrong" })).status === 401, "the antiforgery token: a writing request");
    }

    // #391: a request started from onResponse runs through onResponse too. While every request is
    // answered with 403, the status check is one as well; the example skips its operation.
    {
        const shown: string[] = [];
        const client = createForbiddenClient(backendUrl, {}, (status) => shown.push(status === undefined ? "no status" : status.version));
        const allowed = await client.rest.status.get();
        expect(allowed.status === 200 && shown.length === 0, "onResponse, nested: a 200");
        await send(`${backendUrl}/test/forbid`, { method: "POST" });
        const refused = await client.rest.notes.list({});
        await send(`${backendUrl}/test/allow`, { method: "POST" });
        expect(refused.status === 403 && refused.handled === true && shown.join() === "no status", `onResponse, nested: one status check: ${shown.join()}`);
        // The status check fails as a network error: the example catches it, and the 403 is handed on.
        await send(`${backendUrl}/test/forbid`, { method: "POST" });
        statusUnreachable = true;
        const caught = await client.rest.notes.list({});
        // Without the catch, the request that got the 403 fails with the check's error.
        const throwing: NotebookClient = createNotebookClient({
            baseUrl: backendUrl,
            onResponse: async ({ response, operation }) => {
                if (response.status !== 403 || operation.controller === "status") return;
                await throwing.rest.status.get();
                return handled;
            },
        });
        const failedOriginal: unknown = await throwing.rest.notes.list({}).then(() => undefined, (e: unknown) => e);
        statusUnreachable = false;
        await send(`${backendUrl}/test/allow`, { method: "POST" });
        expect(caught.status === 403 && caught.handled === true && shown.join() === "no status,no status", `onResponse, nested: the check's error is caught: ${shown.join()}`);
        expect(failedOriginal instanceof TypeError && failedOriginal.message === "fetch failed", `onResponse, nested: without a catch the first request fails: ${String(failedOriginal)}`);
        // What the hook gets for the nested request, without a guard: it is called again, with the
        // operation of the status check, and each 403 starts another check (stopped after 3 here).
        const seen: string[] = [];
        const unguarded: NotebookClient = createNotebookClient({
            baseUrl: backendUrl,
            onResponse: async ({ response, operation }) => {
                seen.push(`${operation.controller}.${operation.action} ${response.status}`);
                if (response.status !== 403 || seen.length >= 4) return;
                await unguarded.rest.status.get();
                return handled;
            },
        });
        await send(`${backendUrl}/test/forbid`, { method: "POST" });
        await unguarded.rest.notes.list({});
        await send(`${backendUrl}/test/allow`, { method: "POST" });
        expect(seen.join() === "notes.list 403,status.get 403,status.get 403,status.get 403", `onResponse, nested, without a guard: ${seen.join()}`);
    }

    // A global arm.
    expect((await reportTitle(backendUrl, 1)) === "Report 1", "the 200 arm next to a global arm");
    expect((await reportTitle(backendUrl, 13)) === "Failed: Report 13 cannot be built.", "the global arm");

    // A plain problem or a validation problem, told apart by the member the backend writes.
    expect((await renameLantern(lighthouseBackendUrl, 1, "Harbour")) === "Harbour", "the 200 arm next to the pair");
    const validation = await renameLantern(lighthouseBackendUrl, 1, null as unknown as string);
    expect(validation.includes("required"), `the validation problem: ${validation}`);
    const plain = await renameLantern(lighthouseBackendUrl, 0, "Harbour");
    expect(plain === "Lantern 0 cannot be renamed.", `the plain problem: ${plain}`);

    // A hub.
    const hubSession = await signIn(sessions, "ann", "secret");
    expect(hubSession, "sign in for the hub");
    const changes: Note[] = [];
    const watching = await watchNotes(backendUrl, () => hubSession.accessToken, (note) => changes.push(note));
    expect(watching.count === 1, "the hub method");
    await addNote(notes, "Bread");
    for (let i = 0; i < 600 && changes.length === 0; i++) await new Promise((resolve) => setTimeout(resolve, 50));
    expect(changes[0]?.title === "Bread", "the hub event");
    await watching.stop();

    // The entry point: one adapter with the token, one shared connection per hub.
    expect((await showStatusOnce(backendUrl)).startsWith("Version 1.4.0, "), "the entry point's first call");
    const store: SessionStore = {};
    const entry = createClient(backendUrl, store);
    const anonymous = await entry.rest.notes.list({});
    expect(!anonymous.unexpected && anonymous.status === 401, "the entry point without a session");
    const entrySession = await signIn(sessions, "ann", "secret");
    expect(entrySession, "sign in for the entry point");
    store.current = entrySession;
    const entryChanges: Note[] = [];
    const first = await watchNotesShared(entry, (note) => entryChanges.push(note));
    const second = await watchNotesShared(entry, () => undefined);
    expect(first.count === second.count && entry.hubs.notes.state === "Connected", "one shared connection");
    await addNote(entry.rest.notes, "Eggs");
    for (let i = 0; i < 600 && entryChanges.length === 0; i++) await new Promise((resolve) => setTimeout(resolve, 50));
    expect(entryChanges[0]?.title === "Eggs", "the hub event on the shared connection");
    await send(`${backendUrl}/test/expire-tokens`, { method: "POST" });
    expect((await listWithTimeout(entry.rest.notes, 10_000)).status === 200, "the entry point renews the session");
    expect((await afterSignIn(entry)) === "Connected", "the restart with the renewed token");
    first.unsubscribe();
    second.unsubscribe();
    await entry.stop();

    // #397: the query of a request and of url() is form-encoded (URLSearchParams): a space is "+",
    // and !'()~ are percent-encoded. Model binding reads the spelling of encodeURIComponent alike.
    {
        const queried = await signIn(sessions, "ann", "secret");
        expect(queried, "sign in for the query's encoding");
        const client = createNotebookClient({ baseUrl: backendUrl, accessTokenFactory: () => queried.accessToken });
        const text = "a+b c!'()~";
        const note = await addNote(client.rest.notes, `Tide ${text}`);
        expect(!Array.isArray(note), "the note for the query's encoding");
        const url = client.rest.notes.list.url({ text });
        expect(url === `${backendUrl}/notes?Text=a%2Bb+c%21%27%28%29%7E`, `the query of url(): ${url}`);
        const found = await ok(client.rest.notes.list({ text }));
        expect(urls.at(-1) === url && found.items.map((item) => item.id).join() === `${note.id}`, `the query of the request: ${urls.at(-1)}`);
        const byHand = async (query: string): Promise<string> => {
            const answer = await send(`${backendUrl}/notes?${query}`, { headers: { Authorization: `Bearer ${queried.accessToken}` } });
            return ((await answer.json()) as { items: Note[] }).items.map((item) => item.id).join();
        };
        const spelledByHand = `Text=${encodeURIComponent(text)}`;
        expect(spelledByHand === "Text=a%2Bb%20c!'()~" && (await byHand(spelledByHand)) === `${note.id}`, `the spelling of encodeURIComponent: ${spelledByHand}`);
        // A "+" that is not encoded is a space.
        expect((await byHand("Text=a+b+c")) === "", "an unencoded + is a space");
        // An adapter of one's own without url: the same query, without a base.
        const own = createNotesClient({ request: () => Promise.reject(new Error("not sent")) });
        expect(own.list.url({ text }) === "/notes?Text=a%2Bb+c%21%27%28%29%7E", `the query of url() with an adapter of one's own: ${own.list.url({ text })}`);
        expect((await client.rest.notes.delete(note.id)).status === 204, "the note for the query's encoding, deleted");
    }

    console.log("ALL EXAMPLES RAN");
}

void main();
