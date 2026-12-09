// Runs every example of this folder against the example backends (DocsExamplesTests). Not shown
// in the documentation.
import { backendUrl, csrfBackendUrl, csrfWithoutHubsBackendUrl, lighthouseBackendUrl } from "./backend-url";
import { createAntiforgeryClient, createAuthenticatedClients, createCookieSessionClient, createCookieSessionClientWithHub, createNotebookClients, createReloadingClient, signIn } from "./auth";
import { createNotebookClient } from "./generated/client";
import { afterSignIn, createClient, showStatusOnce, watchNotesShared, type SessionStore } from "./entry";
import { colorOptions, highlight, isNoteColor } from "./enums";
import { attach, describeBody, describeExport, downloadTo, readExport } from "./files";
import { showStatus } from "./first-call";
import { createAttachmentsClient, createNotesClient, createSessionClient, createStatusClient } from "./generated/rest-client";
import { createHttpAdapter } from "./generated/runtime/http-client";
import { NoteColor, type Note, type Session } from "./generated/schema";
import { watchNotes } from "./hub";
import { ApiError, isHandled, ok, type HttpAdapter } from "./generated/runtime/http-adapter";
import { createLibraryAdapter, reportingRefusals, sendingTheToken, type HttpLibrary } from "./own-adapter";
import { renameLantern } from "./problems";
import { yellowNotes } from "./query";
import { addNote, describeUnexpected, findNote, listWithTimeout, noteOrNothing, noteTitle, reportTitle, titleOrReason } from "./responses";

function expect(condition: unknown, what: string): asserts condition {
    if (!condition) throw new Error(`Example failed: ${what}`);
}

async function main(): Promise<void> {
    // Every URL the examples request, to check what the documentation says is sent.
    const urls: string[] = [];
    const send = globalThis.fetch;
    globalThis.fetch = ((input: string | URL | Request, init?: RequestInit) => {
        urls.push(input instanceof Request ? input.url : String(input));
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

    // The values of a string enum.
    expect(colorOptions.join() === "plain,yellow,red", `the values of a string enum: ${colorOptions.join()}`);
    expect(isNoteColor("red") && !isNoteColor("Red"), "a value is a wire name, not a C# name");
    expect(highlight === "yellow" && added.color === NoteColor.Yellow, "a member is its wire name");

    // A query object.
    const yellow = await yellowNotes(notes, "mil");
    expect(yellow.length === 1 && yellow[0]?.id === added.id, "the query object");
    expect(urls.at(-1) === `${backendUrl}/notes?Text=mil&Color=Yellow&Tags=home&Tags=urgent&PageSize=50`, `the query: ${urls.at(-1)}`);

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
        const fixed = createCookieSessionClient(csrfBackendUrl);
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
        const exemptSession = await signIn(createCookieSessionClient(csrfWithoutHubsBackendUrl).rest.session, "ann", "secret");
        expect(exemptSession, "the rule without the hubs: sign in");
        const exemptHub = createNotebookClient({ baseUrl: csrfWithoutHubsBackendUrl, accessTokenFactory: () => exemptSession.accessToken });
        await exemptHub.hubs.notes.start();
        expect(exemptHub.hubs.notes.state === "Connected", "the rule without the hubs: the hub connects without the header");
        await exemptHub.stop();
        await exempt.stop();

        const antiforgery = createAntiforgeryClient(backendUrl, () => "theme=dark; XSRF-TOKEN=token%2B1");
        expect((await antiforgery.rest.status.get()).status === 200, "the antiforgery token: a reading request");
        expect((await antiforgery.rest.session.open({ user: "ann", password: "wrong" })).status === 401, "the antiforgery token: a writing request");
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

    console.log("ALL EXAMPLES RAN");
}

void main();
