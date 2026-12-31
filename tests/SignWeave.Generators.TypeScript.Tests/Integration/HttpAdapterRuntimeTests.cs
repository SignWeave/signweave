using System.Text.Json;
using SignWeave.Core.IR;
using SignWeave.Generators.TypeScript.Emitters;
using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #219, ADR 0034: the adapter SignWeave ships (<c>runtime/http-client.ts</c>), run in Node
/// against a <c>fetch</c> that records each call and answers what the scenario says. One script
/// runs every scenario and prints one JSON object; each test reads its part.
/// </summary>
public sealed class HttpAdapterRuntimeTests
{
    private const string Script = """
        import { createHttpAdapter, type ResponseContext } from "./runtime/http-client";
        import { createFilesClient, createNotesClient } from "./rest-client";
        import { ApiError, handled, isHandled, markHandled, ok, type HttpRequest } from "./runtime/http-adapter";

        interface Call { url: string; method: string; headers: Record<string, string>; body: string | null; signal: boolean; credentials: string | null }

        let calls: Call[] = [];
        let answer: (call: Call, index: number) => Response | Promise<Response> = () => new Response("ok");

        // The fetch every scenario runs against. Like the real one it refuses an aborted signal.
        globalThis.fetch = (async (url: string | URL | Request, init: RequestInit = {}) => {
            const call: Call = {
                url: String(url),
                method: init.method ?? "GET",
                headers: { ...(init.headers as Record<string, string>) },
                body: typeof init.body === "string" ? init.body : init.body instanceof FormData ? "form:" + [...init.body.keys()].join(",") : null,
                signal: init.signal != null,
                credentials: init.credentials ?? null,
            };
            calls.push(call);
            init.signal?.throwIfAborted();
            return answer(call, calls.length - 1);
        }) as typeof fetch;

        function scenario(respond: typeof answer = () => new Response("ok")): void {
            calls = [];
            answer = respond;
        }

        // An operation that requires authorization, as a generated client says it.
        const op = { controller: "notes", action: "list", anonymous: false };

        const tick = (): Promise<void> => new Promise((resolve) => setTimeout(resolve, 5));
        function deferred<T>(): { promise: Promise<T>; resolve: (value: T) => void } {
            let resolve: (value: T) => void = () => undefined;
            const promise = new Promise<T>((r) => { resolve = r; });
            return { promise, resolve };
        }
        const denied = (): Response => new Response("denied", { status: 401 });
        const attempt = (create: () => unknown): string => { try { create(); return "created"; } catch (e) { return failure(e); } };
        const failure = (e: unknown): string => (e instanceof Error ? `${e.name}: ${e.message}` : String(e));
        const unauthorizedUnless = (token: string) => (call: Call): Response =>
            call.headers["Authorization"] === `Bearer ${token}` ? new Response("ok") : new Response("denied", { status: 401 });

        async function main(): Promise<void> {
            const out: Record<string, unknown> = {};

            // The URL: base URL, path and query.
            scenario();
            await createHttpAdapter({ baseUrl: "https://api.example.test/base/" }).request({
                operation: op,
                method: "GET",
                path: "/orders/1",
                query: { text: "x y", tags: ["a", "b"], none: undefined, "k&": "ä=1" },
            });
            await createHttpAdapter({ baseUrl: "" }).request({ operation: op, method: "DELETE", path: "/orders/2", query: { none: undefined } });
            await createHttpAdapter({ baseUrl: "/" }).request({ operation: op, method: "GET", path: "/orders" });
            out["urls"] = calls.map((call) => `${call.method} ${call.url}`);
            out["plainCall"] = calls[2];

            // Headers, sync and async, asked for at every request.
            scenario();
            let asked = 0;
            const sync = createHttpAdapter({ baseUrl: "", headers: () => ({ Authorization: `Bearer s${++asked}`, "X-From": "headers" }) });
            await sync.request({ operation: op, method: "GET", path: "/a" });
            await sync.request({ operation: op, method: "POST", path: "/b", headers: { "Content-Type": "application/json", "X-From": "request" }, body: "{}" });
            const later = createHttpAdapter({ baseUrl: "", headers: async () => { await tick(); return { Authorization: "Bearer async" }; } });
            await later.request({ operation: op, method: "GET", path: "/c" });
            out["headers"] = calls.map((call) => call.headers);
            out["jsonBody"] = calls[1]?.body;

            // credentials
            scenario();
            await createHttpAdapter({ baseUrl: "", credentials: "include" }).request({ operation: op, method: "GET", path: "/a" });
            out["credentials"] = calls[0]?.credentials;

            // The fetch Response is what the caller gets.
            scenario();
            const given = new Response("ok");
            answer = () => given;
            out["sameResponse"] = (await createHttpAdapter({ baseUrl: "" }).request({ operation: op, method: "GET", path: "/a" })) === given;

            // A 401 without onUnauthorized is the caller's.
            scenario(() => new Response("denied", { status: 401 }));
            const plain = await createHttpAdapter({ baseUrl: "" }).request({ operation: op, method: "GET", path: "/a" });
            out["withoutHandler"] = { status: plain.status, calls: calls.length };

            // Several 401s at once: one call, then each request once more with fresh headers.
            {
                let token = "old";
                let renewed = 0;
                scenario(unauthorizedUnless("new"));
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: () => ({ Authorization: `Bearer ${token}` }),
                    onUnauthorized: async () => {
                        renewed++;
                        await tick();
                        token = "new";
                        return true;
                    },
                });
                const responses = await Promise.all(["/a", "/b", "/c"].map((path) => adapter.request({ operation: op, method: "GET", path })));
                out["singleFlight"] = {
                    renewed,
                    statuses: responses.map((r) => r.status),
                    calls: calls.map((call) => `${call.url} ${call.headers["Authorization"]}`),
                };

                // The call is over: the next 401 starts a new one.
                token = "stale";
                scenario(unauthorizedUnless("new"));
                const next = await adapter.request({ operation: op, method: "GET", path: "/d" });
                out["nextRound"] = { renewed, status: next.status, calls: calls.length };
            }

            // A 401 that arrives after the call it would have shared: repeated without another call.
            {
                let token = "old";
                let renewed = 0;
                let release: (response: Response) => void = () => undefined;
                const held = new Promise<Response>((resolve) => { release = resolve; });
                scenario((call) => (call.url === "/slow" && call.headers["Authorization"] === "Bearer old" ? held : unauthorizedUnless("new")(call)));
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: () => ({ Authorization: `Bearer ${token}` }),
                    onUnauthorized: () => { renewed++; token = "new"; return true; },
                });
                const slow = adapter.request({ operation: op, method: "GET", path: "/slow" });
                const fast = await adapter.request({ operation: op, method: "GET", path: "/fast" });
                release(new Response("denied", { status: 401 }));
                out["lateUnauthorized"] = { renewed, fast: fast.status, slow: (await slow).status, calls: calls.length };
            }

            // Repeated at most once: the second 401 is the caller's.
            {
                let renewed = 0;
                scenario(() => new Response("denied", { status: 401 }));
                const adapter = createHttpAdapter({ baseUrl: "", onUnauthorized: () => { renewed++; return true; } });
                const response = await adapter.request({ operation: op, method: "POST", path: "/a", headers: { "Content-Type": "application/json" }, body: "{\"a\":1}" });
                out["onceOnly"] = { renewed, status: response.status, text: await response.text(), bodies: calls.map((call) => call.body) };
            }

            // false hands the 401 over, body unread.
            {
                scenario(() => new Response("denied", { status: 401 }));
                const response = await createHttpAdapter({ baseUrl: "", onUnauthorized: () => false }).request({ operation: op, method: "GET", path: "/a" });
                out["handedOver"] = { status: response.status, text: await response.text(), calls: calls.length };
            }

            // The signal reaches fetch; an aborted request fails and is not repeated.
            {
                scenario();
                const live = new AbortController();
                await createHttpAdapter({ baseUrl: "" }).request({ operation: op, method: "GET", path: "/a", signal: live.signal });
                await createHttpAdapter({ baseUrl: "" }).request({ operation: op, method: "GET", path: "/b" });
                const signals = calls.map((call) => call.signal);

                scenario();
                const before = new AbortController();
                before.abort();
                const aborted = await createHttpAdapter({ baseUrl: "" }).request({ operation: op, method: "GET", path: "/a", signal: before.signal }).then(() => "sent", failure);

                let renewed = 0;
                const during = new AbortController();
                scenario(() => new Response("denied", { status: 401 }));
                const adapter = createHttpAdapter({ baseUrl: "", onUnauthorized: () => { renewed++; during.abort(); return true; } });
                const whileRenewing = await adapter.request({ operation: op, method: "GET", path: "/a", signal: during.signal }).then(() => "sent", failure);
                out["abort"] = { signals, aborted, whileRenewing, renewed, calls: calls.length };
            }

            // A FormData goes out without a Content-Type, whoever set one.
            {
                scenario();
                const form = new FormData();
                form.append("file", new Blob(["hello"]), "a.txt");
                form.append("title", "Greeting");
                const adapter = createHttpAdapter({ baseUrl: "", headers: () => ({ "content-type": "application/json", Authorization: "Bearer t" }) });
                await adapter.request({ operation: op, method: "POST", path: "/upload", headers: { "Content-Type": "text/plain" }, body: form });
                out["form"] = calls[0];
            }

            // onUnauthorized throws: every request that waits fails with the error, and the next 401 calls again.
            {
                let renewed = 0;
                scenario(() => new Response("denied", { status: 401 }));
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    onUnauthorized: async () => {
                        renewed++;
                        await tick();
                        throw new Error("no session");
                    },
                });
                const failures = await Promise.all(["/a", "/b"].map((path) => adapter.request({ operation: op, method: "GET", path }).then(() => "sent", failure)));
                const afterwards = await adapter.request({ operation: op, method: "GET", path: "/c" }).then(() => "sent", failure);
                const throwing = createHttpAdapter({ baseUrl: "", onUnauthorized: () => { throw new Error("at once"); } });
                const first = await throwing.request({ operation: op, method: "GET", path: "/d" }).then(() => "sent", failure);
                const second = await throwing.request({ operation: op, method: "GET", path: "/e" }).then(() => "sent", failure);
                out["throws"] = { renewed, failures, afterwards, synchronous: [first, second], calls: calls.length };
            }

            // A 401 that arrives while a second renewal runs waits for that one (R was sent before both).
            {
                let token = "t1";
                let renewed = 0;
                const heldR = deferred<Response>();
                const second = deferred<boolean>();
                scenario((call) => (call.url === "/r" && call.headers["Authorization"] === "Bearer t1" ? heldR.promise : unauthorizedUnless("t3")(call)));
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: () => ({ Authorization: `Bearer ${token}` }),
                    onUnauthorized: async () => {
                        if (++renewed === 1) { token = "t2"; return true; }
                        const again = await second.promise;
                        token = "t3";
                        return again;
                    },
                });
                const r = adapter.request({ operation: op, method: "GET", path: "/r" });
                const a = (await adapter.request({ operation: op, method: "GET", path: "/a" })).status;
                const b = adapter.request({ operation: op, method: "GET", path: "/b" });
                await tick();
                heldR.resolve(denied());
                await tick();
                const sentWhileWaiting = calls.filter((call) => call.url === "/r").length;
                second.resolve(true);
                out["lateDuringSecond"] = {
                    renewed, a, b: (await b).status, r: (await r).status, sentWhileWaiting,
                    tokens: calls.filter((call) => call.url === "/r").map((call) => call.headers["Authorization"]),
                };
            }

            // false is remembered: it answers every request that was sent before the call finished.
            {
                let renewed = 0;
                const held = [deferred<Response>(), deferred<Response>(), deferred<Response>()];
                scenario((_call, index) => held[index]?.promise ?? denied());
                const adapter = createHttpAdapter({ baseUrl: "", onUnauthorized: () => { renewed++; return false; } });
                const requests = ["/a", "/b", "/c"].map((path) => adapter.request({ operation: op, method: "GET", path }));
                await tick();
                for (const one of held) {
                    one.resolve(denied());
                    await tick();
                }
                const statuses = (await Promise.all(requests)).map((response) => response.status);
                const renewedForTheThree = renewed;
                const afterwards = (await adapter.request({ operation: op, method: "GET", path: "/d" })).status;
                out["falseRemembered"] = { renewedForTheThree, statuses, afterwards, renewed, calls: calls.length };
            }

            // So is a throw.
            {
                let renewed = 0;
                const late = deferred<Response>();
                scenario((call) => (call.url === "/late" ? late.promise : denied()));
                const adapter = createHttpAdapter({ baseUrl: "", onUnauthorized: () => { renewed++; throw new Error("no session"); } });
                const waiting = adapter.request({ operation: op, method: "GET", path: "/late" }).then(() => "sent", failure);
                await tick();
                const first = await adapter.request({ operation: op, method: "GET", path: "/a" }).then(() => "sent", failure);
                late.resolve(denied());
                const second = await waiting;
                const renewedForBoth = renewed;
                const fresh = await adapter.request({ operation: op, method: "GET", path: "/b" }).then(() => "sent", failure);
                out["throwRemembered"] = { first, second, renewedForBoth, fresh, renewed, calls: calls.length };
            }

            // An abort ends the wait for onUnauthorized; the others keep waiting.
            {
                const hanging = deferred<boolean>();
                const controller = new AbortController();
                scenario(() => denied());
                const adapter = createHttpAdapter({ baseUrl: "", onUnauthorized: () => hanging.promise });
                const abortable = adapter.request({ operation: op, method: "GET", path: "/a", signal: controller.signal }).then(() => "sent", failure);
                const other = adapter.request({ operation: op, method: "GET", path: "/b" }).then((response) => `status ${response.status}`, failure);
                await tick();
                controller.abort();
                const whileHanging = await Promise.race([abortable, tick().then(() => "still pending")]);
                hanging.resolve(false);
                out["abortWhileWaiting"] = { whileHanging, afterwards: await abortable, other: await other, calls: calls.length };
            }

            // A request started while onUnauthorized runs goes out as it is and is repeated after it.
            {
                let token = "old";
                let renewed = 0;
                const renewal = deferred<boolean>();
                const heldC = deferred<Response>();
                scenario((call) => (call.url === "/c" && call.headers["Authorization"] === "Bearer old" ? heldC.promise : unauthorizedUnless("new")(call)));
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: () => ({ Authorization: `Bearer ${token}` }),
                    onUnauthorized: async () => { renewed++; const again = await renewal.promise; token = "new"; return again; },
                });
                const a = adapter.request({ operation: op, method: "GET", path: "/a" });
                await tick();
                const b = adapter.request({ operation: op, method: "GET", path: "/b" });
                const c = adapter.request({ operation: op, method: "GET", path: "/c" });
                await tick();
                const duringRenewal = calls.map((call) => `${call.url} ${call.headers["Authorization"]}`);
                renewal.resolve(true);
                const statuses = [(await a).status, (await b).status];
                // The answer to /c comes after the call is over: no call of its own.
                heldC.resolve(denied());
                statuses.push((await c).status);
                out["startedDuringRenewal"] = { renewed, duringRenewal, statuses, all: calls.map((call) => `${call.url} ${call.headers["Authorization"]}`).sort() };
            }

            // A header of the request wins whatever the case, and an undefined value is no header.
            {
                scenario();
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: () => ({ "content-type": "text/plain", authorization: "Bearer a", "X-Tenant": undefined, "X-Kept": "yes" }),
                });
                await adapter.request({ operation: op, method: "POST", path: "/a", headers: { "Content-Type": "application/json", Authorization: "Bearer b" }, body: "{}" });
                out["headerCase"] = calls[0]?.headers;
            }

            // The base URL has no query and no fragment; a path gets its "/".
            {
                scenario();
                await createHttpAdapter({ baseUrl: "https://h.example.test" }).request({ operation: op, method: "GET", path: "o", query: { q: "1" } });
                await createHttpAdapter({ baseUrl: "" }).request({ operation: op, method: "GET", path: "o" });
                out["baseUrl"] = {
                    query: attempt(() => createHttpAdapter({ baseUrl: "https://h.example.test/api?x=1" })),
                    fragment: attempt(() => createHttpAdapter({ baseUrl: "https://h.example.test/api#top" })),
                    urls: calls.map((call) => call.url),
                };
            }

            // The generated client with the shipped adapter: options reach fetch, a download is a FileResponse.
            {
                scenario(() => new Response("id,name\n", { headers: { "Content-Type": "text/csv", "Content-Disposition": "attachment; filename=\"report.csv\"" } }));
                const files = createFilesClient(createHttpAdapter({ baseUrl: "https://api.example.test" }));
                const controller = new AbortController();
                const file = await ok(files.report({ year: "2026" }, { signal: controller.signal }));
                const withSignal = calls[0]?.signal;
                const text = await new Response(file.stream()).text();
                await files.report({ year: "2026" });
                controller.abort();
                const aborted = await files.report({ year: "2026" }, { signal: controller.signal }).then(() => "sent", failure);
                out["client"] = {
                    url: calls[0]?.url, withSignal, withoutSignal: calls[1]?.signal, fileName: file.fileName, contentType: file.contentType, text, aborted,
                };
            }

            // #266: onUnauthorized gets the request as it was sent, the 401 and the operation; an anonymous operation's 401 is the caller's.
            {
                scenario((call) => new Response(JSON.stringify({ sent: call.headers["Authorization"] ?? null }), { status: 401, headers: { "Content-Type": "application/json" } }));
                const seen: unknown[] = [];
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: () => ({ Authorization: "Bearer current" }),
                    onUnauthorized: async ({ request, response, operation }) => {
                        seen.push({
                            operation,
                            sameOperation: operation === request.operation,
                            authorization: request.headers?.["Authorization"] ?? null,
                            own: request.headers?.["X-Own"] ?? null,
                            method: request.method,
                            path: request.path,
                            status: response.status,
                            body: await response.clone().text(),
                        });
                        return false;
                    },
                });
                const login = { controller: "session", action: "open", anonymous: true };
                const anonymous = await adapter.request({ operation: login, method: "POST", path: "/session" });
                const seenForAnonymous = seen.length;
                const handedOver = await adapter.request({ operation: op, method: "GET", path: "/notes", headers: { "X-Own": "yes" } });
                out["context"] = {
                    seenForAnonymous,
                    anonymous: { status: anonymous.status, text: await anonymous.text() },
                    seen,
                    handedOver: { status: handedOver.status, text: await handedOver.text() },
                    calls: calls.length,
                };
            }

            // An adapter of one's own sees the operation of a generated method, and cannot change it for later requests.
            {
                scenario(() => new Response("id\n", { headers: { "Content-Type": "text/csv" } }));
                const operations: unknown[] = [];
                const changes: string[] = [];
                const inner = createHttpAdapter({ baseUrl: "" });
                const own = {
                    request: (input: HttpRequest) => {
                        operations.push({ ...input.operation });
                        try {
                            (input.operation as { anonymous: boolean }).anonymous = false;
                            changes.push("changed");
                        } catch (e) {
                            changes.push(e instanceof Error ? e.name : String(e));
                        }
                        return inner.request(input);
                    },
                };
                await createFilesClient(own).report({ year: "2026" });
                await createFilesClient(own).report({ year: "2026" });
                out["ownAdapter"] = operations;
                out["changedOperation"] = changes;
            }

            // The context has the token that was sent, also when the token is replaced before the 401 is handled.
            {
                let token = "sent";
                scenario(() => {
                    token = "replaced";
                    return denied();
                });
                const tokens: unknown[] = [];
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: () => ({ Authorization: `Bearer ${token}` }),
                    onUnauthorized: ({ request }) => {
                        tokens.push(request.headers?.["Authorization"] ?? null);
                        return false;
                    },
                });
                await adapter.request({ operation: op, method: "GET", path: "/notes" });
                out["sentToken"] = tokens;
            }

            // #357: headers gets the request it is called for, also for the repeat after onUnauthorized.
            {
                let refused = false;
                scenario((call) => {
                    if (!call.url.startsWith("/renew") || refused) return new Response("ok");
                    refused = true;
                    return denied();
                });
                const seen: unknown[] = [];
                const reading = new Set(["GET", "HEAD", "OPTIONS"]);
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: async (request) => {
                        await tick();
                        // As it is now, before the function changes it below.
                        seen.push(JSON.parse(JSON.stringify({ method: request.method, path: request.path, operation: request.operation, own: request.headers ?? null, query: request.query ?? null })));
                        // A copy: changing its headers and query, a collection of the query included, changes nothing that is sent.
                        if (request.headers !== undefined) request.headers["X-Own"] = "changed";
                        if (request.query !== undefined) {
                            request.query["page"] = "9";
                            (request.query["tags"] as string[] | undefined)?.push("x");
                        }
                        return reading.has(request.method) ? {} : { "X-CSRF-Protection": "1" };
                    },
                    onUnauthorized: () => true,
                });
                for (const method of ["GET", "HEAD", "OPTIONS", "POST", "PUT", "PATCH", "DELETE"])
                    await adapter.request({ operation: op, method, path: "/m", query: { page: "1" }, headers: { "X-Own": "yes" } });
                // One request object, sent, refused with 401, repeated, and then sent once more: each copy starts from it as it was.
                const renew = { controller: "notes", action: "renew", anonymous: false };
                const same: HttpRequest = { operation: renew, method: "POST", path: "/renew", query: { page: "1", tags: ["a"] }, headers: { "X-Own": "yes" } };
                const repeated = await adapter.request(same);
                const again = await adapter.request(same);
                await createFilesClient(adapter).report({ year: "2026" });
                out["byMethod"] = {
                    seen,
                    repeated: repeated.status,
                    again: again.status,
                    unchanged: JSON.stringify({ query: same.query, headers: same.headers }),
                    sent: calls.map((call) => `${call.method} ${call.url} ${call.headers["X-CSRF-Protection"] ?? "-"} ${call.headers["X-Own"] ?? "-"}`),
                };
            }

            // #357: the body is the request's own: a FormData the function changes is sent changed.
            {
                scenario();
                const form = new FormData();
                form.append("file", "x");
                let sameBody = false;
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: (request) => {
                        sameBody = request.body === form;
                        if (request.body instanceof FormData) request.body.append("added", "y");
                        return {};
                    },
                });
                await adapter.request({ operation: op, method: "POST", path: "/form", body: form });
                out["sharedBody"] = { sameBody, sent: calls[0]?.body };
            }

            // #362: "handled" hands the 401 on marked, without a repeat; the outcome is shared as false's is.
            {
                let renewed = 0;
                const held = [deferred<Response>(), deferred<Response>(), deferred<Response>()];
                scenario((_call, index) => held[index]?.promise ?? denied());
                const adapter = createHttpAdapter({ baseUrl: "", onUnauthorized: () => { renewed++; return "handled"; } });
                const requests = ["/a", "/b", "/c"].map((path) => adapter.request({ operation: op, method: "GET", path }));
                await tick();
                for (const one of held) {
                    one.resolve(denied());
                    await tick();
                }
                const responses = await Promise.all(requests);
                const renewedForTheThree = renewed;
                const afterwards = await adapter.request({ operation: op, method: "GET", path: "/d" });
                out["handled"] = {
                    renewedForTheThree,
                    statuses: responses.map((response) => response.status),
                    marked: responses.map((response) => isHandled(response)),
                    text: await responses[0]!.text(),
                    afterwards: isHandled(afterwards),
                    renewed,
                    calls: calls.length,
                };
            }

            // #362: the generated client copies the mark into the arm; ok() throws an ApiError that says so.
            {
                scenario(() => denied());
                // The constant handled, the string "handled" above: the same value.
                const notes = createNotesClient(createHttpAdapter({ baseUrl: "", onUnauthorized: async () => handled }));
                const arm = await notes.list();
                const error = await ok(notes.list()).then(() => undefined, (e: unknown) => e);
                const plain = await createNotesClient(createHttpAdapter({ baseUrl: "" })).list();
                // true still repeats once, and the repetition is not marked.
                const repeated = await createNotesClient(createHttpAdapter({ baseUrl: "", onUnauthorized: () => true })).list();
                out["handledArm"] = {
                    arm,
                    isHandled: isHandled(arm),
                    error: error instanceof ApiError ? { status: error.status, handled: error.response.handled ?? null, isHandled: isHandled(error) } : String(error),
                    plain,
                    plainHasMember: "handled" in plain,
                    repeated: { status: repeated.status, handled: isHandled(repeated) },
                };
            }

            // #362: an adapter of one's own marks a download; the arm has its FileResponse, still readable.
            {
                scenario(() => new Response("id,name", { headers: { "Content-Type": "text/csv", "Content-Disposition": "attachment; filename=\"report.csv\"" } }));
                const inner = createHttpAdapter({ baseUrl: "" });
                const own = { request: async (input: HttpRequest) => markHandled(await inner.request(input)) };
                const arm = await createFilesClient(own).report({ year: "2026" });
                out["handledFile"] = {
                    status: arm.status,
                    handled: arm.handled ?? null,
                    fileName: arm.status === 200 && !arm.unexpected ? arm.body.fileName : null,
                    text: arm.status === 200 && !arm.unexpected ? await new Response(arm.body.stream()).text() : null,
                };
            }

            // #362: what isHandled says, and markHandled on a response that cannot be extended.
            {
                const marked = markHandled(new Response("x", { status: 409 }));
                out["isHandled"] = {
                    marked: isHandled(marked),
                    clone: isHandled(marked.clone()),
                    unmarked: isHandled(new Response("x")),
                    arm: isHandled({ status: 409, handled: true }),
                    plainArm: isHandled({ status: 409 }),
                    error: isHandled(new ApiError({ status: 409, handled: true })),
                    plainError: isHandled(new ApiError({ status: 409 })),
                    typeError: isHandled(new TypeError("offline")),
                    nothing: isHandled(undefined),
                    json: JSON.stringify(marked) === JSON.stringify(new Response("x", { status: 409 })),
                    frozen: attempt(() => markHandled(Object.freeze(new Response("x")))),
                };
            }

            // #369: onResponse runs after onUnauthorized and its repetition, for every response, once each.
            {
                const order: string[] = [];
                let token = "old";
                scenario((call) => {
                    if (call.url === "/conflict") return new Response(JSON.stringify({ code: "session-context-changed" }), { status: 409, headers: { "Content-Type": "application/problem+json" } });
                    if (call.url === "/open") return denied();
                    return unauthorizedUnless("new")(call);
                });
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: () => ({ Authorization: `Bearer ${token}` }),
                    onUnauthorized: () => { order.push("unauthorized"); token = "new"; return true; },
                    onResponse: async ({ request, response, operation }) => {
                        const code = response.status === 409 ? (JSON.parse(await response.clone().text()) as { code?: string }).code : undefined;
                        order.push(`response ${operation.action} ${response.status} ${request.headers?.["Authorization"]}${code === undefined ? "" : " " + code}`);
                        return code === "session-context-changed" ? "handled" : undefined;
                    },
                });
                const repeated = await adapter.request({ operation: op, method: "GET", path: "/a" });
                const conflict = await adapter.request({ operation: op, method: "GET", path: "/conflict" });
                const anonymous = await adapter.request({ operation: { controller: "auth", action: "login", anonymous: true }, method: "POST", path: "/open" });
                out["onResponse"] = {
                    order,
                    repeated: { status: repeated.status, handled: isHandled(repeated) },
                    conflict: { status: conflict.status, handled: isHandled(conflict), body: await conflict.text() },
                    anonymous: { status: anonymous.status, handled: isHandled(anonymous) },
                    calls: calls.map((call) => `${call.url} ${call.headers["Authorization"]}`),
                };
            }

            // #369: a 401 onUnauthorized marked reaches onResponse marked; only "handled" marks.
            {
                scenario(() => denied());
                const seen: boolean[] = [];
                const marked = await createHttpAdapter({
                    baseUrl: "",
                    onUnauthorized: () => "handled",
                    onResponse: ({ response }) => { seen.push(isHandled(response)); },
                }).request({ operation: op, method: "GET", path: "/a" });
                scenario();
                const others: boolean[] = [];
                for (const value of [true, false, "yes", null, 0]) {
                    const response = await createHttpAdapter({ baseUrl: "", onResponse: (() => value) as never }).request({ operation: op, method: "GET", path: "/a" });
                    others.push(isHandled(response));
                }
                out["onResponseMarks"] = { seen, marked: isHandled(marked), others };
            }

            // #369: a hook that throws fails the request with its error; an abort ends the wait at once.
            {
                scenario();
                const thrown = await createHttpAdapter({ baseUrl: "", onResponse: () => { throw new RangeError("hook"); } })
                    .request({ operation: op, method: "GET", path: "/a" }).then(() => "resolved", failure);
                const rejected = await createHttpAdapter({ baseUrl: "", onResponse: () => Promise.reject(new SyntaxError("later")) })
                    .request({ operation: op, method: "GET", path: "/a" }).then(() => "resolved", failure);
                const controller = new AbortController();
                const gate = deferred<void>();
                let finished = false;
                const waiting = createHttpAdapter({ baseUrl: "", onResponse: async () => { await gate.promise; finished = true; return "handled" as const; } })
                    .request({ operation: op, method: "GET", path: "/a", signal: controller.signal }).then(() => "resolved", failure);
                await tick();
                controller.abort(new Error("left the page"));
                const aborted = await waiting;
                gate.resolve();
                await tick();
                out["onResponseFails"] = { thrown, rejected, aborted, finished };
            }

            // #369: through the generated client: the 409's typed body is in the arm, marked; ok() throws it.
            {
                scenario(() => new Response(JSON.stringify(["a"]), { status: 200, headers: { "Content-Type": "application/json" } }));
                const notes = createNotesClient(createHttpAdapter({ baseUrl: "", onResponse: () => "handled" }));
                const arm = await notes.list();
                const plain = await createNotesClient(createHttpAdapter({ baseUrl: "", onResponse: () => undefined })).list();
                out["onResponseArm"] = { arm, plain, okBody: await ok(notes.list()) };
            }

            // #402: the option fetch sends every request of its own client, the repeated one too, and nobody else's.
            {
                scenario();
                const plain: string[] = [];
                // As the browser's own fetch: it refuses to be called as a method of another object.
                const platform = (sent: string[], respond: (authorization: string | undefined) => Response) =>
                    function (this: unknown, url: string, init: RequestInit): Promise<Response> {
                        if (this !== undefined && this !== globalThis) throw new TypeError("Illegal invocation");
                        const authorization = (init.headers as Record<string, string>)["Authorization"];
                        sent.push(`${init.method} ${url} ${authorization}`);
                        return Promise.resolve(respond(authorization));
                    };
                const first: string[] = [];
                const second: string[] = [];
                let token = "old";
                const one = createHttpAdapter({
                    baseUrl: "/one",
                    headers: () => ({ Authorization: `Bearer ${token}` }),
                    onUnauthorized: () => { token = "new"; return true; },
                    fetch: platform(first, (authorization) => (authorization === "Bearer new" ? new Response("one") : denied())),
                });
                const two = createHttpAdapter({ baseUrl: "/two", fetch: platform(second, () => new Response("two")) });
                const texts = [
                    await (await one.request({ operation: op, method: "GET", path: "/a" })).text(),
                    await (await two.request({ operation: op, method: "GET", path: "/a" })).text(),
                    await (await createHttpAdapter({ baseUrl: "/three" }).request({ operation: op, method: "GET", path: "/a" })).text(),
                ];
                plain.push(...calls.map((call) => `${call.method} ${call.url}`));
                const offline = createHttpAdapter({ baseUrl: "", fetch: () => Promise.reject(new TypeError("offline")) });
                const failed = await offline.request({ operation: op, method: "GET", path: "/a" }).then(() => "sent", failure);
                out["ownFetch"] = { first, second, global: plain, texts, failed };
            }

            // #402: what a generated method sends reaches it: the JSON body and its content type, the headers, credentials and the signal.
            {
                scenario();
                const seen: RequestInit[] = [];
                const adapter = createHttpAdapter({
                    baseUrl: "https://api.example.test",
                    credentials: "include",
                    headers: () => ({ Authorization: "Bearer t" }),
                    fetch: async (_url, init) => { seen.push(init); return new Response("[]", { headers: { "Content-Type": "application/json" } }); },
                });
                const controller = new AbortController();
                await createNotesClient(adapter).add({ Title: "Milk" }, { signal: controller.signal });
                const form = new FormData();
                form.append("file", "x");
                await adapter.request({ operation: op, method: "POST", path: "/form", body: form });
                out["ownFetchInit"] = {
                    method: seen[0]?.method,
                    body: seen[0]?.body,
                    headers: seen[0]?.headers,
                    credentials: seen[0]?.credentials,
                    sameSignal: seen[0]?.signal === controller.signal,
                    sameForm: seen[1]?.body === form,
                    formHeaders: seen[1]?.headers,
                    noSignal: "signal" in (seen[1] ?? {}),
                    global: calls.length,
                };
            }

            // #402: without the option, the global fetch of the moment of the request.
            {
                scenario();
                const adapter = createHttpAdapter({ baseUrl: "" });
                await adapter.request({ operation: op, method: "GET", path: "/before" });
                const replaced = globalThis.fetch;
                const later: string[] = [];
                globalThis.fetch = (async (url: string | URL | Request) => { later.push(String(url)); return new Response("later"); }) as typeof fetch;
                const text = await (await adapter.request({ operation: op, method: "GET", path: "/after" })).text();
                globalThis.fetch = replaced;
                out["globalFetch"] = { before: calls.map((call) => call.url), later, text };
            }

            // #401: both operations require authorization. getMe may renew the session; logoutAll deals with its 401 itself.
            const getMe = { controller: "session", action: "getMe", anonymous: false };
            const logoutAll = { controller: "session", action: "logoutAll", anonymous: false };
            const takesPart = ({ operation }: ResponseContext): boolean => operation.action !== "logoutAll";
            const eligible = { shouldRefresh: takesPart };
            const as = (operation: typeof getMe, signal?: AbortSignal): HttpRequest => ({ operation, method: "POST", path: `/${operation.action}`, ...(signal && { signal }) });
            const sentTo = (path: string): number => calls.filter((call) => call.url === path).length;
            const settled = (request: Promise<{ status: number }>): Promise<string> => Promise.race([request.then((r) => `status ${r.status}`, failure), tick().then(() => "pending")]);

            // Two requests on their way, each answered with 401 when the scenario says so. Without the
            // option, the hook's decision by operation is that of both; with it, each has its own.
            {
                const run = async (first: typeof getMe, second: typeof getMe, options: (hooked: string[]) => Partial<Parameters<typeof createHttpAdapter>[0]>) => {
                    let alive = false;
                    const held: Record<string, ReturnType<typeof deferred<Response>>> = { "/getMe": deferred<Response>(), "/logoutAll": deferred<Response>() };
                    const answered = new Set<string>();
                    scenario((call) => {
                        // The first answer to each is the 401 that is held; a repetition gets what the session allows.
                        if (!answered.has(call.url)) { answered.add(call.url); return held[call.url]!.promise; }
                        return alive ? new Response("ok") : denied();
                    });
                    const hooked: string[] = [];
                    const adapter = createHttpAdapter({ baseUrl: "", ...options(hooked) });
                    const requests = [adapter.request(as(first)), adapter.request(as(second))];
                    await tick();
                    alive = true;
                    held[`/${first.action}`]!.resolve(denied());
                    const firstStatus = (await requests[0]!).status;
                    held[`/${second.action}`]!.resolve(denied());
                    const secondStatus = (await requests[1]!).status;
                    return { hooked: hooked.join(), getMe: sentTo("/getMe"), logoutAll: sentTo("/logoutAll"), statuses: [firstStatus, secondStatus] };
                };
                const inTheHook = (hooked: string[]) => ({ onUnauthorized: ({ operation }: ResponseContext) => { hooked.push(operation.action); return operation.action !== "logoutAll"; } });
                const inTheOption = (hooked: string[]) => ({ ...eligible, onUnauthorized: ({ operation }: ResponseContext) => { hooked.push(operation.action); return true; } });
                out["byOperation"] = {
                    hookGetMeFirst: await run(getMe, logoutAll, inTheHook),
                    hookLogoutAllFirst: await run(logoutAll, getMe, inTheHook),
                    getMeFirst: await run(getMe, logoutAll, inTheOption),
                    logoutAllFirst: await run(logoutAll, getMe, inTheOption),
                };
            }

            // An excluded 401 while a call runs: handed on at once. Two eligible requests share that call.
            {
                let alive = false;
                let renewed = 0;
                const renewal = deferred<boolean>();
                scenario((call) => (alive && call.url !== "/logoutAll" ? new Response("ok") : denied()));
                const seen: string[] = [];
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    ...eligible,
                    onUnauthorized: async () => { renewed++; const again = await renewal.promise; alive = true; return again; },
                    onResponse: ({ response, operation }) => { seen.push(`${operation.action} ${response.status}`); },
                });
                const me = adapter.request(as(getMe));
                const list = adapter.request(as(op));
                await tick();
                const excluded = adapter.request(as(logoutAll));
                const whileRunning = [await settled(me), await settled(list), await settled(excluded)];
                renewal.resolve(true);
                const text = await (await excluded).text();
                out["excludedWhileRunning"] = {
                    whileRunning, text, renewed,
                    statuses: [(await me).status, (await list).status],
                    sent: [sentTo("/getMe"), sentTo("/list"), sentTo("/logoutAll")],
                    seen,
                };
            }

            // Late 401s: the call that marked its 401s is over. An eligible one takes its outcome, an
            // excluded one does not, and does not change it for the next eligible one.
            {
                let hooked = 0;
                const held: Record<string, ReturnType<typeof deferred<Response>>> = { "/logoutAll": deferred<Response>(), "/getMe": deferred<Response>() };
                scenario((call) => held[call.url]?.promise ?? denied());
                const adapter = createHttpAdapter({ baseUrl: "", ...eligible, onUnauthorized: () => { hooked++; return handled; } });
                const lateExcluded = adapter.request(as(logoutAll));
                const lateEligible = adapter.request(as(getMe));
                await tick();
                const first = await adapter.request(as(op));
                held["/logoutAll"]!.resolve(denied());
                const excluded = await lateExcluded;
                held["/getMe"]!.resolve(denied());
                const taken = await lateEligible;
                out["lateBoth"] = {
                    hooked, calls: calls.length,
                    first: `${first.status} ${isHandled(first)}`, excluded: `${excluded.status} ${isHandled(excluded)}`, eligible: `${taken.status} ${isHandled(taken)}`,
                };
            }

            // When the option is asked: for the first 401 of an operation that is not anonymous, and only where onUnauthorized is set.
            {
                const asked: string[] = [];
                const ask = {
                    shouldRefresh: (context: ResponseContext): boolean => {
                        asked.push(`${context.operation.action} ${context.response.status} ${context.request.headers?.["Authorization"]} ${"repeated" in context}`);
                        return true;
                    },
                };
                const headers = { headers: () => ({ Authorization: "Bearer t" }) };
                scenario((call) => new Response(null, { status: call.url === "/forbidden" ? 403 : 401 }));
                const adapter = createHttpAdapter({ baseUrl: "", ...headers, ...ask, onUnauthorized: () => true });
                const twice = await adapter.request(as(getMe));
                await adapter.request({ operation: { controller: "session", action: "open", anonymous: true }, method: "POST", path: "/open" });
                await adapter.request({ operation: { controller: "notes", action: "forbidden", anonymous: false }, method: "GET", path: "/forbidden" });
                const withHook = asked.length;
                await createHttpAdapter({ baseUrl: "", ...headers, ...ask }).request(as(getMe));
                out["asked"] = { asked, withHook, status: twice.status, sent: sentTo("/getMe") };
            }

            // A predicate that throws fails its own request only, and lets go of its response.
            {
                let alive = false;
                let hooked = 0;
                let released = 0;
                const renewal = deferred<boolean>();
                scenario((call) => {
                    if (call.url === "/logoutAll") return new Response(new ReadableStream({ cancel() { released++; } }), { status: 401 });
                    return alive ? new Response("ok") : denied();
                });
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    shouldRefresh: ({ operation }) => { if (operation.action === "logoutAll") throw new RangeError("which one?"); return true; },
                    onUnauthorized: async () => { hooked++; const again = await renewal.promise; alive = true; return again; },
                });
                const before = await adapter.request(as(logoutAll)).then(() => "sent", failure);
                const me = adapter.request(as(getMe));
                await tick();
                const during = await adapter.request(as(logoutAll)).then(() => "sent", failure);
                renewal.resolve(true);
                out["predicateThrows"] = { before, during, released, hooked, me: (await me).status, sent: [sentTo("/getMe"), sentTo("/logoutAll")] };
            }

            // A hook that throws fails the eligible request, not the excluded one, neither at the time nor late.
            {
                const late = deferred<Response>();
                let sentAll = 0;
                scenario((call) => (call.url === "/logoutAll" && ++sentAll === 1 ? late.promise : denied()));
                const adapter = createHttpAdapter({ baseUrl: "", ...eligible, onUnauthorized: () => { throw new Error("no session"); } });
                const waiting = adapter.request(as(logoutAll));
                await tick();
                const me = await adapter.request(as(getMe)).then(() => "sent", failure);
                late.resolve(denied());
                out["hookThrows"] = { me, late: (await waiting).status, next: (await adapter.request(as(logoutAll))).status };
            }

            // An abort ends the wait of an eligible request as before. An excluded one waits for nothing: it has its answer.
            {
                const hanging = deferred<boolean>();
                const controller = new AbortController();
                scenario(() => denied());
                const adapter = createHttpAdapter({ baseUrl: "", ...eligible, onUnauthorized: () => hanging.promise });
                const me = adapter.request(as(getMe, controller.signal));
                await tick();
                const excluded = await settled(adapter.request(as(logoutAll, controller.signal)));
                controller.abort();
                const aborted = await settled(me);
                hanging.resolve(true);
                await tick();
                out["excludedAbort"] = { excluded, aborted, calls: calls.length };
            }

            // repeated: only where the response answers a request that was sent again; the hook before never sees it.
            {
                const seen: string[] = [];
                const contexts: boolean[] = [];
                const run = async (name: string, answers: number[], operation: typeof getMe, options: Partial<Parameters<typeof createHttpAdapter>[0]>): Promise<void> => {
                    scenario((_call, index) => (answers[index] === 0 ? Promise.reject(new TypeError("offline")) : new Response(null, { status: answers[index]! })));
                    const adapter = createHttpAdapter({
                        baseUrl: "",
                        ...options,
                        onResponse: (context) => { seen.push(`${name}: ${context.response.status} ${"repeated" in context ? context.repeated : "-"}`); },
                    });
                    const result = await adapter.request(as(operation)).then((r) => String(r.status), failure);
                    if (calls.length !== answers.length || result !== String(answers.at(-1))) seen.push(`${name}: ${result} after ${calls.length}`);
                };
                const hook = (outcome: boolean | "handled") => ({ onUnauthorized: (context: ResponseContext) => { contexts.push("repeated" in context); return outcome; } });
                await run("a success", [200], getMe, hook(true));
                await run("without a hook", [401], getMe, {});
                await run("anonymous", [401], { ...getMe, anonymous: true }, hook(true));
                await run("excluded", [401], logoutAll, { ...eligible, ...hook(true) });
                await run("false", [401], getMe, hook(false));
                await run("handled", [401], getMe, hook("handled"));
                await run("repeated, 200", [401, 200], getMe, hook(true));
                await run("repeated, 401", [401, 401], getMe, { ...eligible, ...hook(true) });
                await run("repeated, 409", [401, 409], getMe, hook(true));
                // The second request fails: there is no response to call onResponse for.
                await run("repeated, no answer", [401, 0], getMe, hook(true));
                out["repeated"] = { seen, contexts };
            }

            // #432: what a page knows of its session: the token that is current, and an id that is new at each sign-in.
            type Page = { token: string | undefined; id: string | undefined };
            type Options = Omit<Parameters<typeof createHttpAdapter>[0], "baseUrl">;
            const bearer = (token: string | undefined): string => `Bearer ${token}`;
            // The rule of the guide: a token that was replaced since the request was sent is no reason to renew.
            const replacedMeanwhile = (page: Page, { request }: ResponseContext): boolean =>
                page.token !== undefined && request.headers?.["Authorization"] !== bearer(page.token);

            // #432: ann's write is answered with 401 after bob has signed in.
            {
                const late = async (options: (page: Page) => Partial<Options>, switched: (page: Page, adapter: ReturnType<typeof createHttpAdapter>) => void): Promise<unknown> => {
                    const page: Page = { token: "ann-1", id: "ann" };
                    const held = deferred<Response>();
                    const seen: string[] = [];
                    let hooked = 0;
                    scenario((call) => (call.headers["Authorization"] === "Bearer ann-1" ? held.promise : new Response("ok")));
                    const adapter = createHttpAdapter({
                        baseUrl: "",
                        headers: () => ({ Authorization: bearer(page.token) }),
                        onUnauthorized: (context) => { hooked++; return replacedMeanwhile(page, context); },
                        onResponse: ({ response, repeated }) => { seen.push(`${response.status} ${repeated ?? "-"}`); },
                        ...options(page),
                    });
                    const write = adapter.request({ operation: op, method: "PATCH", path: "/notes/1", body: "ann's" });
                    await tick();
                    switched(page, adapter);
                    held.resolve(denied());
                    const response = await write;
                    return { sent: calls.map((call) => call.headers["Authorization"]), hooked, status: response.status, text: await response.text(), seen, handled: isHandled(response) };
                };
                const signInAsBob = (page: Page): void => { page.token = "bob-1"; page.id = "bob"; };
                out["lateWrite"] = {
                    unsaid: await late(() => ({}), signInAsBob),
                    said: await late(() => ({}), (page, adapter) => { signInAsBob(page); adapter.sessionChanged(); }),
                    byKey: await late((page) => ({ sessionKey: () => page.id }), signInAsBob),
                    // The key alone says that nothing has changed: a call of sessionChanged counts all the same.
                    saidNextToKey: await late(() => ({ sessionKey: () => "same" }), (page, adapter) => { signInAsBob(page); adapter.sessionChanged(); }),
                    // A renewal is no other session.
                    renewed: await late((page) => ({ sessionKey: () => page.id }), (page) => { page.token = "ann-2"; }),
                };
            }

            // #432: bob signs in while ann's session is being renewed. Her requests are not repeated, and his
            // are renewed by a call of their own, whose place the end of hers does not take.
            for (const [name, byKey] of [["renewalSaid", false], ["renewalByKey", true]] as const) {
                const page: Page = { token: "ann-1", id: "ann" };
                const valid = new Set<string>();
                const renewals: Record<string, ReturnType<typeof deferred<string>>> = { "ann-1": deferred<string>(), "bob-1": deferred<string>(), "bob-2": deferred<string>() };
                const hooked: string[] = [];
                scenario((call) => (valid.has(call.headers["Authorization"] ?? "") ? new Response("ok") : denied()));
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: () => ({ Authorization: bearer(page.token) }),
                    ...(byKey && { sessionKey: () => page.id }),
                    onUnauthorized: async (context) => {
                        const token = page.token ?? "";
                        hooked.push(`${context.operation.action} ${token}`);
                        const next = await renewals[token]!.promise;
                        // Without a look at the store, on purpose: the answer must do no harm all the same.
                        if (page.token === token) { page.token = next; valid.add(bearer(next)); }
                        return true;
                    },
                });
                const annes = [adapter.request(as(getMe)), adapter.request(as(op))];
                await tick();
                page.token = "bob-1";
                page.id = "bob";
                if (!byKey) adapter.sessionChanged();
                const bobs = adapter.request(as(getMe));
                await tick();
                renewals["bob-1"]!.resolve("bob-2");
                const bob = await bobs;
                // Sent after bob's call has finished, and refused after ann's has as well: bob's next call.
                valid.clear();
                const next = adapter.request(as(getMe));
                renewals["ann-1"]!.resolve("ann-2");
                const ann = await Promise.all(annes);
                await tick();
                renewals["bob-2"]!.resolve("bob-3");
                out[name] = {
                    hooked,
                    ann: await Promise.all(ann.map(async (response) => `${response.status} ${await response.text()}`)),
                    bob: [bob.status, (await next).status],
                    sent: calls.map((call) => `${call.url} ${call.headers["Authorization"]}`),
                };
            }

            // #432: a hook that ends the session says so itself. Its outcome is still that of the
            // requests of that session, the late ones included, and not that of the next session's.
            {
                const page: Page = { token: "ann-1", id: "ann" };
                const held = deferred<Response>();
                let hooked = 0;
                scenario((call) => (call.url === "/getMe" ? held.promise : denied()));
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: () => ({ Authorization: bearer(page.token) }),
                    onUnauthorized: () => { hooked++; page.token = undefined; adapter.sessionChanged(); return handled; },
                });
                const late = adapter.request(as(getMe));
                const first = await adapter.request(as(op));
                held.resolve(denied());
                const second = await late;
                const before = hooked;
                const next = await adapter.request(as(op));
                out["endedByHook"] = { first: `${first.status} ${isHandled(first)}`, late: `${second.status} ${isHandled(second)}`, before, next: `${next.status} ${isHandled(next)}`, hooked, calls: calls.length };
            }

            // #432: the calls of two sessions run at once, and end in the order in which they began. Of
            // ann's requests one is refused before she signs out, one while her call still runs, and one
            // after bob's call is over; of bob's, one starts his call and one is refused after hers has ended.
            {
                const page: Page = { token: "ann-1", id: "ann" };
                const outcomes: Record<string, ReturnType<typeof deferred<boolean | "handled">>> = { "ann-1": deferred<boolean | "handled">(), "bob-1": deferred<boolean | "handled">() };
                const held: Record<string, ReturnType<typeof deferred<Response>>> = { "/during": deferred<Response>(), "/after": deferred<Response>() };
                const hooked: string[] = [];
                scenario((call) => held[call.url]?.promise ?? (call.headers["Authorization"] === "Bearer bob-2" ? new Response("ok") : denied()));
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: () => ({ Authorization: bearer(page.token) }),
                    onUnauthorized: () => { hooked.push(page.token ?? "-"); return outcomes[page.token ?? ""]!.promise; },
                });
                const send = (path: string): Promise<{ status: number }> => adapter.request({ operation: op, method: "GET", path });
                const annes = ["/before", "/during", "/after"].map(send);
                await tick();
                page.token = "bob-1";
                adapter.sessionChanged();
                const bobs = [send("/first")];
                await tick();
                held["/during"]!.resolve(denied());
                const waiting = await settled(annes[1]!);
                outcomes["ann-1"]!.resolve("handled");
                await tick();
                bobs.push(send("/second"));
                await tick();
                page.token = "bob-2";
                outcomes["bob-1"]!.resolve(true);
                const bob = await Promise.all(bobs);
                held["/after"]!.resolve(denied());
                const ann = await Promise.all(annes);
                const say = (response: { status: number }): string => `${response.status} ${isHandled(response)}`;
                out["bothAtOnce"] = { hooked, waiting, ann: ann.map(say), bob: bob.map(say) };
            }

            // A request whose headers waited until a call was over was sent after it: its 401 starts a call of its own.
            {
                const gate = deferred<void>();
                let hooked = 0;
                scenario((call, index) => (index === 0 || call.url === "/list" ? denied() : new Response("ok")));
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: async ({ path }) => { if (path === "/list") await gate.promise; return {}; },
                    onUnauthorized: () => ++hooked === 1,
                });
                const waits = adapter.request(as(op));
                const first = await adapter.request(as(getMe));
                gate.resolve();
                out["sentAfterTheCall"] = { first: first.status, second: (await waits).status, hooked };
            }

            // #432: headers waits for a token, and the user signs out and in meanwhile.
            {
                const wait = async (heldAt: number): Promise<unknown> => {
                    const seen: string[] = [];
                    const page: Page = { token: "ann-1", id: "ann" };
                    const gate = deferred<void>();
                    let asked = 0;
                    let hooked = 0;
                    scenario((call) => (call.headers["Authorization"] === "Bearer ann-2" ? new Response("ok") : denied()));
                    const adapter = createHttpAdapter({
                        baseUrl: "",
                        headers: async () => { if (++asked === heldAt) await gate.promise; return { Authorization: bearer(page.token) }; },
                        onUnauthorized: () => { hooked++; if (page.token === "ann-1") page.token = "ann-2"; return true; },
                        onResponse: ({ request, response, repeated }) => { seen.push(`${request.headers?.["Authorization"]} ${response.status} ${repeated ?? "-"}`); },
                    });
                    const request = adapter.request(as(getMe));
                    await tick();
                    page.token = "bob-1";
                    adapter.sessionChanged();
                    gate.resolve();
                    const response = await request;
                    return { status: response.status, text: await response.text(), asked, hooked, sent: calls.map((call) => call.headers["Authorization"]), seen };
                };
                out["headersWait"] = { first: await wait(1), second: await wait(2) };
            }

            // #432: a request that its caller has aborted fails with that, also when it would not have been repeated.
            {
                const gate = deferred<void>();
                const controller = new AbortController();
                let asked = 0;
                let released = 0;
                scenario(() => new Response(new ReadableStream({ cancel() { released++; } }), { status: 401 }));
                const adapter = createHttpAdapter({
                    baseUrl: "",
                    headers: async () => { if (++asked === 2) await gate.promise; return {}; },
                    onUnauthorized: () => true,
                });
                const request = adapter.request(as(getMe, controller.signal));
                await tick();
                controller.abort();
                adapter.sessionChanged();
                gate.resolve();
                out["abortedBefore"] = { outcome: (await settled(request)).split(":")[0], asked, released, calls: calls.length };
            }

            // #432: when the key is asked, and which values are the same.
            {
                const order: string[] = [];
                const same = async (before: string | number | null | undefined, after: string | number | null | undefined): Promise<boolean> => {
                    let key = before;
                    scenario((_call, index) => { key = after; return index === 0 ? denied() : new Response("ok"); });
                    const adapter = createHttpAdapter({ baseUrl: "", sessionKey: () => key, onUnauthorized: () => true });
                    return (await adapter.request(as(getMe))).status === 200;
                };
                const values = {
                    text: await same("a", "a"), other: await same("a", "b"), number: await same(1, 1), next: await same(1, 2), kind: await same(1, "1"),
                    nobody: await same(undefined, null), signedOut: await same("a", undefined), signedIn: await same(null, "a"), empty: await same("", undefined), zero: await same(0, null),
                };
                scenario((_call, index) => { order.push("fetch"); return index === 0 ? denied() : new Response("ok"); });
                await createHttpAdapter({
                    baseUrl: "",
                    sessionKey: () => { order.push("key"); return 1; },
                    headers: () => { order.push("headers"); return {}; },
                    onUnauthorized: () => { order.push("hook"); return true; },
                }).request(as(getMe));

                // A key that throws fails its request: before it is sent, or at its 401, whose response is let go.
                let broken = true;
                let released = 0;
                scenario(() => { broken = true; return new Response(new ReadableStream({ cancel() { released++; } }), { status: 401 }); });
                const adapter = createHttpAdapter({ baseUrl: "", sessionKey: () => { if (broken) throw new RangeError("no store"); return 1; }, onUnauthorized: () => true });
                const before = await adapter.request(as(getMe)).then(() => "sent", failure);
                const unsent = calls.length;
                broken = false;
                const at401 = await adapter.request(as(getMe)).then(() => "sent", failure);
                out["keys"] = { values, order, before, unsent, at401, released };
            }

            console.log(JSON.stringify(out));
        }

        main().catch((e: unknown) => {
            console.error(e);
            throw e;
        });
        """;

    private static readonly Lazy<JsonElement> Results = new(Run);

    private static JsonElement Run()
    {
        var compilation = SourceCompilation.Build("""
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            [ApiController, Route("files")]
            public sealed class FilesController : ControllerBase
            {
                [HttpGet("report")] public FileContentHttpResult Report([FromQuery] string year) => default!;
            }

            // #362: an operation that requires authorization, whose 401 onUnauthorized sees.
            [ApiController, Route("notes"), Authorize]
            public sealed class NotesController : ControllerBase
            {
                [HttpGet] public ActionResult<string[]> List() => default!;
                [HttpPost] public ActionResult<string[]> Add([FromBody] NewNote note) => default!;
            }

            public sealed record NewNote(string Title);
            """);
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "typescript",
            // Not what these tests are about: the operations keep the result their action declares.
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        }).Model;
        var files = TypeScriptGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = "0.1.0-test", EmitBanner = false });

        var output = TypeScriptCheck.Run([.. files.Select(file => (file.RelativePath, file.Contents)), ("main.ts", Script)], "main.ts");
        return JsonDocument.Parse(output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[^1]).RootElement.Clone();
    }

    private static JsonElement Result(string name) => Results.Value.GetProperty(name);

    private static string[] Strings(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    [TypeScriptFact]
    public void The_Url_Is_The_Base_Url_The_Path_And_The_Query()
    {
        Assert.Equal(
            [
                // A collection is one pair per value; an undefined value is left out.
                "GET https://api.example.test/base/orders/1?text=x+y&tags=a&tags=b&k%26=%C3%A4%3D1",
                "DELETE /orders/2",
                "GET /orders",
            ],
            Strings(Result("urls")));
    }

    [TypeScriptFact]
    public void A_Request_Without_Body_Signal_Or_Credentials_Passes_None_To_Fetch()
    {
        var call = Result("plainCall");

        Assert.Equal(JsonValueKind.Null, call.GetProperty("body").ValueKind);
        Assert.False(call.GetProperty("signal").GetBoolean());
        Assert.Equal(JsonValueKind.Null, call.GetProperty("credentials").ValueKind);
    }

    [TypeScriptFact]
    public void Headers_Are_Asked_For_At_Every_Request_Sync_Or_Async()
    {
        var headers = Result("headers");

        Assert.Equal("Bearer s1", headers[0].GetProperty("Authorization").GetString());
        Assert.Equal("Bearer s2", headers[1].GetProperty("Authorization").GetString());
        Assert.Equal("Bearer async", headers[2].GetProperty("Authorization").GetString());
    }

    [TypeScriptFact]
    public void A_Header_Of_The_Request_Wins_And_A_Json_Body_Keeps_Its_Content_Type()
    {
        var post = Result("headers")[1];

        Assert.Equal("request", post.GetProperty("X-From").GetString());
        Assert.Equal("application/json", post.GetProperty("Content-Type").GetString());
        Assert.Equal("{}", Result("jsonBody").GetString());
    }

    [TypeScriptFact]
    public void Credentials_Are_Passed_To_Fetch()
        => Assert.Equal("include", Result("credentials").GetString());

    [TypeScriptFact]
    public void The_Fetch_Response_Is_Returned_As_It_Is()
        => Assert.True(Result("sameResponse").GetBoolean());

    [TypeScriptFact]
    public void Without_OnUnauthorized_A_401_Is_The_Callers()
    {
        Assert.Equal(401, Result("withoutHandler").GetProperty("status").GetInt32());
        Assert.Equal(1, Result("withoutHandler").GetProperty("calls").GetInt32());
    }

    [TypeScriptFact]
    public void Concurrent_401s_Share_One_Call_And_Each_Request_Is_Repeated_With_Fresh_Headers()
    {
        var result = Result("singleFlight");

        Assert.Equal(1, result.GetProperty("renewed").GetInt32());
        Assert.Equal([200, 200, 200], result.GetProperty("statuses").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal(
            ["/a Bearer old", "/b Bearer old", "/c Bearer old", "/a Bearer new", "/b Bearer new", "/c Bearer new"],
            Strings(result.GetProperty("calls")));
    }

    [TypeScriptFact]
    public void A_401_After_The_Shared_Call_Is_Over_Starts_A_New_One()
    {
        var result = Result("nextRound");

        Assert.Equal(2, result.GetProperty("renewed").GetInt32());
        Assert.Equal(200, result.GetProperty("status").GetInt32());
        Assert.Equal(2, result.GetProperty("calls").GetInt32());
    }

    [TypeScriptFact]
    public void A_Request_Sent_Before_A_Renewal_And_Refused_After_It_Is_Repeated_Without_Another_Call()
    {
        var result = Result("lateUnauthorized");

        Assert.Equal(1, result.GetProperty("renewed").GetInt32());
        Assert.Equal(200, result.GetProperty("fast").GetInt32());
        Assert.Equal(200, result.GetProperty("slow").GetInt32());
        Assert.Equal(4, result.GetProperty("calls").GetInt32());
    }

    [TypeScriptFact]
    public void A_Request_Is_Repeated_At_Most_Once()
    {
        var result = Result("onceOnly");

        Assert.Equal(1, result.GetProperty("renewed").GetInt32());
        Assert.Equal(401, result.GetProperty("status").GetInt32());
        Assert.Equal("denied", result.GetProperty("text").GetString());
        // The same body both times.
        Assert.Equal(["{\"a\":1}", "{\"a\":1}"], Strings(result.GetProperty("bodies")));
    }

    [TypeScriptFact]
    public void False_Hands_The_401_To_The_Caller()
    {
        var result = Result("handedOver");

        Assert.Equal(401, result.GetProperty("status").GetInt32());
        Assert.Equal("denied", result.GetProperty("text").GetString());
        Assert.Equal(1, result.GetProperty("calls").GetInt32());
    }

    [TypeScriptFact]
    public void The_Signal_Reaches_Fetch_And_An_Aborted_Request_Fails()
    {
        var result = Result("abort");

        Assert.Equal([true, false], result.GetProperty("signals").EnumerateArray().Select(e => e.GetBoolean()));
        Assert.StartsWith("AbortError", result.GetProperty("aborted").GetString());
    }

    [TypeScriptFact]
    public void A_Request_Aborted_While_OnUnauthorized_Runs_Is_Not_Repeated()
    {
        var result = Result("abort");

        Assert.Equal(1, result.GetProperty("renewed").GetInt32());
        Assert.StartsWith("AbortError", result.GetProperty("whileRenewing").GetString());
        Assert.Equal(1, result.GetProperty("calls").GetInt32());
    }

    [TypeScriptFact]
    public void A_FormData_Is_Passed_On_Without_A_Content_Type()
    {
        var call = Result("form");

        Assert.Equal("form:file,title", call.GetProperty("body").GetString());
        Assert.Equal(["Authorization"], call.GetProperty("headers").EnumerateObject().Select(p => p.Name));
    }

    [TypeScriptFact]
    public void When_OnUnauthorized_Throws_Every_Waiting_Request_Fails_With_The_Error()
    {
        var result = Result("throws");

        Assert.Equal(["Error: no session", "Error: no session"], Strings(result.GetProperty("failures")));
        // Nothing is kept: the next 401 calls again.
        Assert.Equal("Error: no session", result.GetProperty("afterwards").GetString());
        Assert.Equal(2, result.GetProperty("renewed").GetInt32());
        Assert.Equal(["Error: at once", "Error: at once"], Strings(result.GetProperty("synchronous")));
        // No request was repeated.
        Assert.Equal(5, result.GetProperty("calls").GetInt32());
    }

    [TypeScriptFact]
    public void A_401_That_Arrives_While_A_Later_Call_Runs_Waits_For_That_Call()
    {
        var result = Result("lateDuringSecond");

        Assert.Equal(2, result.GetProperty("renewed").GetInt32());
        // Not repeated before the running call is over, and then with its token.
        Assert.Equal(1, result.GetProperty("sentWhileWaiting").GetInt32());
        Assert.Equal(["Bearer t1", "Bearer t3"], Strings(result.GetProperty("tokens")));
        Assert.Equal(200, result.GetProperty("r").GetInt32());
        Assert.Equal(200, result.GetProperty("b").GetInt32());
        Assert.Equal(401, result.GetProperty("a").GetInt32());
    }

    [TypeScriptFact]
    public void False_Answers_Every_Request_That_Was_Sent_Before_The_Call_Finished()
    {
        var result = Result("falseRemembered");

        Assert.Equal(1, result.GetProperty("renewedForTheThree").GetInt32());
        Assert.Equal([401, 401, 401], result.GetProperty("statuses").EnumerateArray().Select(e => e.GetInt32()));
        // A request sent afterwards starts a new call.
        Assert.Equal(401, result.GetProperty("afterwards").GetInt32());
        Assert.Equal(2, result.GetProperty("renewed").GetInt32());
        Assert.Equal(4, result.GetProperty("calls").GetInt32());
    }

    [TypeScriptFact]
    public void A_Throw_Fails_Every_Request_That_Was_Sent_Before_The_Call_Finished()
    {
        var result = Result("throwRemembered");

        Assert.Equal("Error: no session", result.GetProperty("first").GetString());
        Assert.Equal("Error: no session", result.GetProperty("second").GetString());
        Assert.Equal(1, result.GetProperty("renewedForBoth").GetInt32());
        Assert.Equal("Error: no session", result.GetProperty("fresh").GetString());
        Assert.Equal(2, result.GetProperty("renewed").GetInt32());
        Assert.Equal(3, result.GetProperty("calls").GetInt32());
    }

    [TypeScriptFact]
    public void An_Abort_Ends_The_Wait_For_OnUnauthorized()
    {
        var result = Result("abortWhileWaiting");

        Assert.StartsWith("AbortError", result.GetProperty("whileHanging").GetString());
        // Also when the call then resolves to false: the abort is the answer, not the 401.
        Assert.StartsWith("AbortError", result.GetProperty("afterwards").GetString());
        Assert.Equal("status 401", result.GetProperty("other").GetString());
        Assert.Equal(2, result.GetProperty("calls").GetInt32());
    }

    [TypeScriptFact]
    public void A_Request_Started_While_OnUnauthorized_Runs_Is_Sent_At_Once_And_Repeated_After_It()
    {
        var result = Result("startedDuringRenewal");

        Assert.Equal(1, result.GetProperty("renewed").GetInt32());
        Assert.Equal(["/a Bearer old", "/b Bearer old", "/c Bearer old"], Strings(result.GetProperty("duringRenewal")));
        Assert.Equal([200, 200, 200], result.GetProperty("statuses").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal(
            ["/a Bearer new", "/a Bearer old", "/b Bearer new", "/b Bearer old", "/c Bearer new", "/c Bearer old"],
            Strings(result.GetProperty("all")));
    }

    [TypeScriptFact]
    public void A_Header_Of_The_Request_Wins_Whatever_The_Case_And_An_Undefined_Value_Is_Not_Sent()
    {
        var headers = Result("headerCase").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString());

        Assert.Equal(
            new Dictionary<string, string?> { ["Content-Type"] = "application/json", ["Authorization"] = "Bearer b", ["X-Kept"] = "yes" },
            headers);
    }

    [TypeScriptFact]
    public void A_Base_Url_With_A_Query_Or_A_Fragment_Is_Refused_And_A_Path_Gets_Its_Slash()
    {
        var result = Result("baseUrl");

        Assert.StartsWith("TypeError: ", result.GetProperty("query").GetString());
        Assert.Contains("query", result.GetProperty("query").GetString());
        Assert.StartsWith("TypeError: ", result.GetProperty("fragment").GetString());
        Assert.Equal(["https://h.example.test/o?q=1", "/o"], Strings(result.GetProperty("urls")));
    }

    [TypeScriptFact]
    public void OnUnauthorized_Is_Not_Called_For_An_Anonymous_Operation_Whose_401_Reaches_The_Caller_Unread()
    {
        var result = Result("context");

        Assert.Equal(0, result.GetProperty("seenForAnonymous").GetInt32());
        Assert.Equal(401, result.GetProperty("anonymous").GetProperty("status").GetInt32());
        // The token goes with an anonymous operation too.
        Assert.Equal("{\"sent\":\"Bearer current\"}", result.GetProperty("anonymous").GetProperty("text").GetString());
        Assert.Equal(2, result.GetProperty("calls").GetInt32());
    }

    [TypeScriptFact]
    public void OnUnauthorized_Gets_The_Request_As_Sent_The_401_And_The_Operation()
    {
        var seen = Assert.Single(Result("context").GetProperty("seen").EnumerateArray());

        Assert.Equal("""{"controller":"notes","action":"list","anonymous":false}""", seen.GetProperty("operation").GetRawText());
        Assert.True(seen.GetProperty("sameOperation").GetBoolean());
        // The headers that went out: the adapter's token and the request's own.
        Assert.Equal("Bearer current", seen.GetProperty("authorization").GetString());
        Assert.Equal("yes", seen.GetProperty("own").GetString());
        Assert.Equal("GET", seen.GetProperty("method").GetString());
        Assert.Equal("/notes", seen.GetProperty("path").GetString());
        Assert.Equal(401, seen.GetProperty("status").GetInt32());
        Assert.Equal("{\"sent\":\"Bearer current\"}", seen.GetProperty("body").GetString());
    }

    [TypeScriptFact]
    public void After_The_Callback_Read_A_Clone_False_Hands_Over_The_401_With_Its_Body()
    {
        var handedOver = Result("context").GetProperty("handedOver");

        Assert.Equal(401, handedOver.GetProperty("status").GetInt32());
        Assert.Equal("{\"sent\":\"Bearer current\"}", handedOver.GetProperty("text").GetString());
    }

    [TypeScriptFact]
    public void An_Adapter_Of_Ones_Own_Gets_The_Operation_Of_A_Generated_Method()
        => Assert.Equal(
            """[{"controller":"files","action":"report","anonymous":true},{"controller":"files","action":"report","anonymous":true}]""",
            Result("ownAdapter").GetRawText());

    [TypeScriptFact]
    public void The_Operation_Of_A_Generated_Method_Cannot_Be_Changed()
        => Assert.Equal(["TypeError", "TypeError"], Strings(Result("changedOperation")));

    [TypeScriptFact]
    public void The_Context_Has_The_Token_That_Was_Sent_Not_The_Current_One()
        => Assert.Equal(["Bearer sent"], Strings(Result("sentToken")));

    [TypeScriptFact]
    public void Headers_Get_The_Request_So_A_Header_Can_Go_With_The_Writing_Methods_Only()
        => Assert.Equal(
            [
                "GET /m?page=1 - yes",
                "HEAD /m?page=1 - yes",
                "OPTIONS /m?page=1 - yes",
                "POST /m?page=1 1 yes",
                "PUT /m?page=1 1 yes",
                "PATCH /m?page=1 1 yes",
                "DELETE /m?page=1 1 yes",
                // The 401 and the repeat after onUnauthorized, then the same request object once more:
                // asked again each time, and what the function changed in a copy is not sent.
                "POST /renew?page=1&tags=a 1 yes",
                "POST /renew?page=1&tags=a 1 yes",
                "POST /renew?page=1&tags=a 1 yes",
                "GET /files/report?year=2026 - -",
            ],
            Strings(Result("byMethod").GetProperty("sent")));

    [TypeScriptFact]
    public void Headers_Get_A_Copy_Of_The_Request_As_The_Client_Built_It_With_Its_Operation()
    {
        var result = Result("byMethod");
        var seen = result.GetProperty("seen").EnumerateArray().ToArray();

        Assert.Equal(200, result.GetProperty("repeated").GetInt32());
        Assert.Equal(200, result.GetProperty("again").GetInt32());
        Assert.Equal(
            ["GET", "HEAD", "OPTIONS", "POST", "PUT", "PATCH", "DELETE", "POST", "POST", "POST", "GET"],
            seen.Select(s => s.GetProperty("method").GetString()));
        Assert.All(seen[..7], s =>
        {
            Assert.Equal("""{"X-Own":"yes"}""", s.GetProperty("own").GetRawText());
            Assert.Equal("""{"page":"1"}""", s.GetProperty("query").GetRawText());
            Assert.Equal("""{"controller":"notes","action":"list","anonymous":false}""", s.GetProperty("operation").GetRawText());
        });
        // One request object: the first copy was changed, the copy for the repeat and the one for
        // the next send are the request as it was, and so is the request object itself.
        Assert.All(seen[7..10], s =>
        {
            Assert.Equal("/renew", s.GetProperty("path").GetString());
            Assert.Equal("""{"X-Own":"yes"}""", s.GetProperty("own").GetRawText());
            Assert.Equal("""{"page":"1","tags":["a"]}""", s.GetProperty("query").GetRawText());
            Assert.Equal("""{"controller":"notes","action":"renew","anonymous":false}""", s.GetProperty("operation").GetRawText());
        });
        Assert.Equal("""{"query":{"page":"1","tags":["a"]},"headers":{"X-Own":"yes"}}""", result.GetProperty("unchanged").GetString());
        // A generated method's call: its operation and its query.
        Assert.Equal("""{"controller":"files","action":"report","anonymous":true}""", seen[10].GetProperty("operation").GetRawText());
        Assert.Equal("""{"year":"2026"}""", seen[10].GetProperty("query").GetRawText());
    }

    [TypeScriptFact]
    public void The_Body_Headers_Gets_Is_The_One_That_Is_Sent()
    {
        var result = Result("sharedBody");

        Assert.True(result.GetProperty("sameBody").GetBoolean());
        // What the documentation warns of: a FormData changed by the function is sent changed.
        Assert.Equal("form:file,added", result.GetProperty("sent").GetString());
    }

    /// <summary>
    /// #266: a callback without parameters, one that destructures the context and one that
    /// names it compile, with and without <c>exactOptionalPropertyTypes</c>.
    /// </summary>
    [TypeScriptTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Every_Way_To_Write_OnUnauthorized_Type_Checks(bool exactOptionalPropertyTypes)
    {
        const string Patterns = """
            import type { HttpOperation, HttpRequest, HttpResponse } from "./runtime/http-adapter";
            import { createHttpAdapter } from "./runtime/http-client";

            declare function renew(): Promise<boolean>;
            declare let current: string;

            export const adapters = [
                createHttpAdapter({ baseUrl: "", onUnauthorized: () => false }),
                createHttpAdapter({ baseUrl: "", onUnauthorized: async () => renew() }),
                createHttpAdapter({ baseUrl: "", onUnauthorized: ({ operation }) => !operation.anonymous && operation.controller !== "session" }),
                createHttpAdapter({
                    baseUrl: "",
                    onUnauthorized: async ({ request, response }) => {
                        if (request.headers?.["Authorization"] !== `Bearer ${current}`) return true;
                        const body = await response.clone().text();
                        return body === "" ? renew() : false;
                    },
                }),
                createHttpAdapter({
                    baseUrl: "",
                    onUnauthorized: (context: { request: HttpRequest; response: HttpResponse; operation: HttpOperation }) => context.operation.action === "list",
                }),
            ];

            // An adapter reads the operation; it cannot change it.
            export function anonymous(input: HttpRequest): boolean {
                const operation: HttpOperation = input.operation;
                // @ts-expect-error The members are readonly.
                input.operation.anonymous = true;
                return operation.anonymous;
            }

            // A request a test of an adapter builds by hand names its operation.
            export const request: HttpRequest = { operation: { controller: "notes", action: "list", anonymous: false }, method: "GET", path: "/notes" };
            // @ts-expect-error operation is required.
            export const withoutOperation: HttpRequest = { method: "GET", path: "/notes" };
            """;
        var runtime = Runtime().Select(file => (file.RelativePath, file.Contents));

        TypeScriptCheck.AssertTypeChecks(
            [.. runtime, ("callbacks.ts", Patterns)],
            $$"""{ "exactOptionalPropertyTypes": {{(exactOptionalPropertyTypes ? "true" : "false")}} }""");
    }

    /// <summary>
    /// The obvious ways to write <c>headers</c> compile, with and without
    /// <c>exactOptionalPropertyTypes</c>: TypeScript reads the two branches of a conditional as
    /// one object type whose member may be undefined.
    /// </summary>
    [TypeScriptTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_Obvious_Ways_To_Write_Headers_Type_Check(bool exactOptionalPropertyTypes)
    {
        const string Patterns = """
            import type { HttpRequest } from "./runtime/http-adapter";
            import { createHttpAdapter, type HttpAdapterOptions } from "./runtime/http-client";

            declare const token: string | undefined;
            declare function freshToken(): Promise<string | null>;

            export const adapters = [
                createHttpAdapter({ baseUrl: "", headers: () => (token ? { Authorization: `Bearer ${token}` } : {}) }),
                createHttpAdapter({ baseUrl: "", headers: () => ({ Authorization: token ? `Bearer ${token}` : undefined }) }),
                createHttpAdapter({ baseUrl: "", headers: () => ({ Authorization: `Bearer ${token ?? ""}`, "X-Tenant": "a" }) }),
                createHttpAdapter({
                    baseUrl: "",
                    headers: async () => {
                        const value = await freshToken();
                        return value ? { Authorization: `Bearer ${value}` } : {};
                    },
                }),
                createHttpAdapter({
                    baseUrl: "",
                    headers: () => {
                        const headers: Record<string, string> = {};
                        if (token) headers["Authorization"] = `Bearer ${token}`;
                        return headers;
                    },
                }),
                // #357: with the request it is called for.
                createHttpAdapter({ baseUrl: "", headers: (request) => (request.method === "GET" ? {} : { "X-CSRF-Protection": "1" }) }),
                createHttpAdapter({ baseUrl: "", headers: ({ method, operation }) => ({ "X-CSRF-Protection": method !== "GET" && !operation.anonymous ? "1" : undefined }) }),
                createHttpAdapter({
                    baseUrl: "",
                    headers: async (request: HttpRequest) => {
                        const value = await freshToken();
                        return ["GET", "HEAD", "OPTIONS"].includes(request.method) || !value ? {} : { "X-XSRF-TOKEN": value };
                    },
                }),
            ];

            // The option's type, as the entry point forwards it; a function without the parameter is one.
            export const withoutRequest: HttpAdapterOptions["headers"] = () => ({ "X-Tenant": "a" });
            export const withRequest: HttpAdapterOptions["headers"] = (request) => ({ "X-Path": request.path });
            // @ts-expect-error The request is the only argument.
            export const twoArguments: HttpAdapterOptions["headers"] = (request: HttpRequest, extra: string) => ({ [request.path]: extra });

            // A caller of the option passes the request on: the call without it compiled before #357 and fails now (TS2554).
            declare const given: HttpAdapterOptions;
            // @ts-expect-error Expected 1 argument.
            export const callerBefore = createHttpAdapter({ ...given, headers: async () => ({ ...(await given.headers?.()), "X-Tenant": "a" }) });
            export const callerAdapted = createHttpAdapter({ ...given, headers: async (request) => ({ ...(await given.headers?.(request)), "X-Tenant": "a" }) });
            """;
        var runtime = Runtime().Select(file => (file.RelativePath, file.Contents));

        TypeScriptCheck.AssertTypeChecks(
            [.. runtime, ("patterns.ts", Patterns)],
            $$"""{ "exactOptionalPropertyTypes": {{(exactOptionalPropertyTypes ? "true" : "false")}} }""");
    }

    private static IEnumerable<EmittedFile> Runtime()
        => RestClientEmitter.Emit(
                new Model
                {
                    Header = new ModelHeader { GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
                    Types = [],
                    Hubs = [],
                    Rest = [],
                    Serialization = new SerializationContext
                    {
                        Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.AsWritten },
                        SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.AsWritten },
                    },
                },
                new GeneratorOptions { GeneratorVersion = "0.1.0-test", EmitBanner = false })
            .Where(file => file.RelativePath.StartsWith("runtime/", StringComparison.Ordinal));

    [TypeScriptFact]
    public void A_Generated_Client_Passes_Its_Options_On_And_Downloads_A_FileResponse()
    {
        var result = Result("client");

        Assert.Equal("https://api.example.test/files/report?year=2026", result.GetProperty("url").GetString());
        Assert.True(result.GetProperty("withSignal").GetBoolean());
        Assert.False(result.GetProperty("withoutSignal").GetBoolean());
        Assert.Equal("report.csv", result.GetProperty("fileName").GetString());
        Assert.Equal("text/csv", result.GetProperty("contentType").GetString());
        Assert.Equal("id,name\n", result.GetProperty("text").GetString());
        Assert.StartsWith("AbortError", result.GetProperty("aborted").GetString());
    }

    [TypeScriptFact]
    public void Handled_Hands_The_401_On_Marked_Without_A_Repeat_And_Is_Shared_As_False_Is()
    {
        // #362: one call for the three 401s sent before it finished, each marked; the next one calls again.
        var result = Result("handled");

        Assert.Equal(1, result.GetProperty("renewedForTheThree").GetInt32());
        Assert.Equal([401, 401, 401], result.GetProperty("statuses").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal([true, true, true], result.GetProperty("marked").EnumerateArray().Select(e => e.GetBoolean()));
        Assert.Equal("denied", result.GetProperty("text").GetString());
        Assert.True(result.GetProperty("afterwards").GetBoolean());
        Assert.Equal(2, result.GetProperty("renewed").GetInt32());
        Assert.Equal(4, result.GetProperty("calls").GetInt32());
    }

    [TypeScriptFact]
    public void The_Generated_Client_Copies_The_Mark_Into_The_Arm_And_Nothing_Else_Changes()
    {
        var result = Result("handledArm");

        Assert.Equal("""{"status":401,"handled":true}""", result.GetProperty("arm").GetRawText());
        Assert.True(result.GetProperty("isHandled").GetBoolean());
        Assert.Equal("""{"status":401,"handled":true,"isHandled":true}""", result.GetProperty("error").GetRawText());
        // Without a hook the arm is what it was, without the member.
        Assert.Equal("""{"status":401}""", result.GetProperty("plain").GetRawText());
        Assert.False(result.GetProperty("plainHasMember").GetBoolean());
        // true repeats once; the repetition is not marked.
        Assert.Equal("""{"status":401,"handled":false}""", result.GetProperty("repeated").GetRawText());
    }

    [TypeScriptFact]
    public void A_Marked_Download_Keeps_Its_FileResponse_Readable()
    {
        var result = Result("handledFile");

        Assert.Equal(200, result.GetProperty("status").GetInt32());
        Assert.True(result.GetProperty("handled").GetBoolean());
        Assert.Equal("report.csv", result.GetProperty("fileName").GetString());
        Assert.Equal("id,name", result.GetProperty("text").GetString());
    }

    [TypeScriptFact]
    public void IsHandled_Knows_A_Marked_Response_An_Arm_And_An_ApiError_And_Nothing_Else()
    {
        var result = Result("isHandled");

        Assert.True(result.GetProperty("marked").GetBoolean());
        // A clone is the hook's; the mark stays on the response the client reads.
        Assert.False(result.GetProperty("clone").GetBoolean());
        Assert.False(result.GetProperty("unmarked").GetBoolean());
        Assert.True(result.GetProperty("arm").GetBoolean());
        Assert.False(result.GetProperty("plainArm").GetBoolean());
        Assert.True(result.GetProperty("error").GetBoolean());
        Assert.False(result.GetProperty("plainError").GetBoolean());
        Assert.False(result.GetProperty("typeError").GetBoolean());
        Assert.False(result.GetProperty("nothing").GetBoolean());
        Assert.True(result.GetProperty("json").GetBoolean());
        Assert.Equal("TypeError: The response cannot be marked as handled: it cannot be extended (a frozen object).", result.GetProperty("frozen").GetString());
    }

    [TypeScriptFact]
    public void OnResponse_Sees_Every_Response_After_OnUnauthorized_And_Marks_What_It_Handles()
    {
        var result = Result("onResponse");

        Assert.Equal(
            [
                "unauthorized",
                // The repetition's response, with the headers the repetition went out with.
                "response list 200 Bearer new",
                "response list 409 Bearer new session-context-changed",
                // An anonymous operation's 401 is not onUnauthorized's, but onResponse sees it.
                "response login 401 Bearer new",
            ],
            Strings(result.GetProperty("order")));
        Assert.Equal("""{"status":200,"handled":false}""", result.GetProperty("repeated").GetRawText());
        // The hook read a clone: the response itself is unread, and marked.
        Assert.Equal("""{"status":409,"handled":true,"body":"{\"code\":\"session-context-changed\"}"}""", result.GetProperty("conflict").GetRawText());
        Assert.Equal("""{"status":401,"handled":false}""", result.GetProperty("anonymous").GetRawText());
        Assert.Equal(["/a Bearer old", "/a Bearer new", "/conflict Bearer new", "/open Bearer new"], Strings(result.GetProperty("calls")));
    }

    [TypeScriptFact]
    public void OnResponse_Sees_The_Mark_Of_OnUnauthorized_And_Only_Handled_Marks()
    {
        var result = Result("onResponseMarks");

        Assert.Equal("[true]", result.GetProperty("seen").GetRawText());
        Assert.True(result.GetProperty("marked").GetBoolean());
        // true, false, another string, null, 0: none of them marks.
        Assert.Equal("[false,false,false,false,false]", result.GetProperty("others").GetRawText());
    }

    [TypeScriptFact]
    public void An_OnResponse_That_Fails_Fails_The_Request_And_An_Abort_Ends_The_Wait()
    {
        var result = Result("onResponseFails");

        Assert.Equal("RangeError: hook", result.GetProperty("thrown").GetString());
        Assert.Equal("SyntaxError: later", result.GetProperty("rejected").GetString());
        Assert.Equal("Error: left the page", result.GetProperty("aborted").GetString());
        // The hook itself is not cancelled; it runs to its end.
        Assert.True(result.GetProperty("finished").GetBoolean());
    }

    [TypeScriptFact]
    public void A_Success_OnResponse_Marks_Keeps_Its_Body_And_Ok_Still_Returns_It()
    {
        var result = Result("onResponseArm");

        Assert.Equal("""{"status":200,"body":["a"],"handled":true}""", result.GetProperty("arm").GetRawText());
        Assert.Equal("""{"status":200,"body":["a"]}""", result.GetProperty("plain").GetRawText());
        Assert.Equal("""["a"]""", result.GetProperty("okBody").GetRawText());
    }

    [TypeScriptFact]
    public void The_Option_Fetch_Sends_The_Requests_Of_Its_Own_Client_The_Repeated_One_Included()
    {
        // #402
        var result = Result("ownFetch");

        Assert.Equal(["GET /one/a Bearer old", "GET /one/a Bearer new"], Strings(result.GetProperty("first")));
        Assert.Equal(["GET /two/a undefined"], Strings(result.GetProperty("second")));
        // The client without the option, and it alone, uses the global one.
        Assert.Equal(["GET /three/a"], Strings(result.GetProperty("global")));
        Assert.Equal(["one", "two", "ok"], Strings(result.GetProperty("texts")));
        Assert.Equal("TypeError: offline", result.GetProperty("failed").GetString());
    }

    [TypeScriptFact]
    public void The_Option_Fetch_Gets_What_A_Generated_Method_Sends()
    {
        // #402
        var result = Result("ownFetchInit");

        Assert.Equal("POST", result.GetProperty("method").GetString());
        Assert.Equal("""{"Title":"Milk"}""", result.GetProperty("body").GetString());
        Assert.Equal("""{"Authorization":"Bearer t","Content-Type":"application/json"}""", result.GetProperty("headers").GetRawText());
        Assert.Equal("include", result.GetProperty("credentials").GetString());
        Assert.True(result.GetProperty("sameSignal").GetBoolean());
        Assert.True(result.GetProperty("sameForm").GetBoolean());
        Assert.Equal("""{"Authorization":"Bearer t"}""", result.GetProperty("formHeaders").GetRawText());
        Assert.False(result.GetProperty("noSignal").GetBoolean());
        Assert.Equal(0, result.GetProperty("global").GetInt32());
    }

    [TypeScriptFact]
    public void Without_The_Option_The_Global_Fetch_Is_Looked_Up_At_Each_Request()
    {
        // #402: a global replaced after the adapter was created (a mock, an instrumentation) counts.
        var result = Result("globalFetch");

        Assert.Equal(["/before"], Strings(result.GetProperty("before")));
        Assert.Equal(["/after"], Strings(result.GetProperty("later")));
        Assert.Equal("later", result.GetProperty("text").GetString());
    }

    [TypeScriptFact]
    public void A_Decision_By_Operation_In_OnUnauthorized_Is_That_Of_Every_Request_On_Its_Way()
    {
        // #401: what the documentation warns of. The hook is called for the first 401 only.
        var result = Result("byOperation");

        Assert.Equal("""{"hooked":"getMe","getMe":2,"logoutAll":2,"statuses":[200,200]}""", result.GetProperty("hookGetMeFirst").GetRawText());
        Assert.Equal("""{"hooked":"logoutAll","getMe":1,"logoutAll":1,"statuses":[401,401]}""", result.GetProperty("hookLogoutAllFirst").GetRawText());
    }

    [TypeScriptFact]
    public void An_Excluded_Request_Is_Sent_Once_And_An_Eligible_One_Is_Repeated_Whichever_401_Comes_First()
    {
        // #401: the excluded 401 that comes second is a late one, too: the call it takes no outcome of is over.
        var result = Result("byOperation");

        Assert.Equal("""{"hooked":"getMe","getMe":2,"logoutAll":1,"statuses":[200,401]}""", result.GetProperty("getMeFirst").GetRawText());
        Assert.Equal("""{"hooked":"getMe","getMe":2,"logoutAll":1,"statuses":[401,200]}""", result.GetProperty("logoutAllFirst").GetRawText());
    }

    [TypeScriptFact]
    public void An_Excluded_401_Does_Not_Wait_For_The_Call_That_Runs_Which_The_Eligible_Requests_Share()
    {
        // #401
        var result = Result("excludedWhileRunning");

        Assert.Equal(["pending", "pending", "status 401"], Strings(result.GetProperty("whileRunning")));
        Assert.Equal("denied", result.GetProperty("text").GetString());
        Assert.Equal(1, result.GetProperty("renewed").GetInt32());
        Assert.Equal([200, 200], result.GetProperty("statuses").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal([2, 2, 1], result.GetProperty("sent").EnumerateArray().Select(e => e.GetInt32()));
        // onResponse sees the excluded 401 before the call is over.
        Assert.Equal(["logoutAll 401", "getMe 200", "list 200"], Strings(result.GetProperty("seen")));
    }

    [TypeScriptFact]
    public void A_Late_Eligible_401_Takes_The_Outcome_Of_The_Last_Call_And_A_Late_Excluded_One_Does_Not()
    {
        // #401
        var result = Result("lateBoth");

        Assert.Equal(1, result.GetProperty("hooked").GetInt32());
        Assert.Equal(3, result.GetProperty("calls").GetInt32());
        Assert.Equal("401 true", result.GetProperty("first").GetString());
        Assert.Equal("401 false", result.GetProperty("excluded").GetString());
        Assert.Equal("401 true", result.GetProperty("eligible").GetString());
    }

    [TypeScriptFact]
    public void The_Predicate_Is_Asked_For_The_First_401_Of_An_Operation_That_Is_Not_Anonymous_Next_To_A_Hook()
    {
        // #401: not for the second 401, an anonymous operation or a 403, and not without onUnauthorized.
        // It gets the context the hook gets: the token that went out, and no repeated.
        var result = Result("asked");

        Assert.Equal(["getMe 401 Bearer t false"], Strings(result.GetProperty("asked")));
        Assert.Equal(1, result.GetProperty("withHook").GetInt32());
        Assert.Equal(401, result.GetProperty("status").GetInt32());
        // Two for the request that was repeated, one for the client without a hook.
        Assert.Equal(3, result.GetProperty("sent").GetInt32());
    }

    [TypeScriptFact]
    public void A_Predicate_That_Throws_Fails_Its_Own_Request_Only()
    {
        // #401
        var result = Result("predicateThrows");

        Assert.Equal("RangeError: which one?", result.GetProperty("before").GetString());
        Assert.Equal("RangeError: which one?", result.GetProperty("during").GetString());
        // Its response is let go, as for a hook that throws.
        Assert.Equal(2, result.GetProperty("released").GetInt32());
        // The other request: one call, repeated.
        Assert.Equal(1, result.GetProperty("hooked").GetInt32());
        Assert.Equal(200, result.GetProperty("me").GetInt32());
        Assert.Equal([2, 2], result.GetProperty("sent").EnumerateArray().Select(e => e.GetInt32()));
    }

    [TypeScriptFact]
    public void A_Hook_That_Throws_Does_Not_Fail_An_Excluded_Request()
        => Assert.Equal("""{"me":"Error: no session","late":401,"next":401}""", Result("hookThrows").GetRawText());

    [TypeScriptFact]
    public void An_Abort_Ends_The_Wait_Of_An_Eligible_Request_And_An_Excluded_One_Has_Its_401_Already()
    {
        // #401
        var result = Result("excludedAbort");

        Assert.Equal("status 401", result.GetProperty("excluded").GetString());
        Assert.StartsWith("AbortError", result.GetProperty("aborted").GetString());
        // Nothing is repeated after the call resolved to true.
        Assert.Equal(2, result.GetProperty("calls").GetInt32());
    }

    [TypeScriptFact]
    public void Repeated_Is_In_The_Context_Of_OnResponse_Only_After_A_Second_Request_Was_Sent()
    {
        // #401
        var result = Result("repeated");

        Assert.Equal(
            [
                "a success: 200 -",
                "without a hook: 401 -",
                "anonymous: 401 -",
                "excluded: 401 -",
                "false: 401 -",
                "handled: 401 -",
                "repeated, 200: 200 true",
                "repeated, 401: 401 true",
                "repeated, 409: 409 true",
                // Sent again and failed: the request fails, and onResponse is not called.
                "repeated, no answer: TypeError: offline after 2",
            ],
            Strings(result.GetProperty("seen")));
        // onUnauthorized never sees it.
        Assert.Equal([false, false, false, false, false, false], result.GetProperty("contexts").EnumerateArray().Select(e => e.GetBoolean()));
    }

    [TypeScriptFact]
    public void A_Request_Of_The_Session_Before_Is_Not_Repeated_As_The_User_Who_Is_Signed_In_Now()
    {
        // #432: the hook has the rule of the guide, which sends a request again when the token was replaced.
        var result = Result("lateWrite");
        const string Kept = """{"sent":["Bearer ann-1"],"hooked":0,"status":401,"text":"denied","seen":["401 -"],"handled":false}""";

        Assert.Equal(Kept, result.GetProperty("said").GetRawText());
        Assert.Equal(Kept, result.GetProperty("byKey").GetRawText());
        Assert.Equal(Kept, result.GetProperty("saidNextToKey").GetRawText());
        // Said nothing: the adapter cannot know, and ann's write is bob's, as it was before the option.
        Assert.Equal(
            """{"sent":["Bearer ann-1","Bearer bob-1"],"hooked":1,"status":200,"text":"ok","seen":["200 true"],"handled":false}""",
            result.GetProperty("unsaid").GetRawText());
    }

    [TypeScriptFact]
    public void A_Renewed_Token_Is_The_Same_Session()
        => Assert.Equal(
            """{"sent":["Bearer ann-1","Bearer ann-2"],"hooked":1,"status":200,"text":"ok","seen":["200 true"],"handled":false}""",
            Result("lateWrite").GetProperty("renewed").GetRawText());

    [TypeScriptTheory]
    [InlineData("renewalSaid")]
    [InlineData("renewalByKey")]
    public void Two_Sessions_Share_No_Call_And_No_Outcome_Of_OnUnauthorized(string scenario)
    {
        // #432
        var result = Result(scenario);

        // One call for ann's two requests, one for each of bob's.
        Assert.Equal(["getMe ann-1", "getMe bob-1", "getMe bob-2"], Strings(result.GetProperty("hooked")));
        // The call of ann's resolved to true; her requests keep their 401, with its body.
        Assert.Equal(["401 denied", "401 denied"], Strings(result.GetProperty("ann")));
        Assert.Equal([200, 200], result.GetProperty("bob").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal(
            ["/getMe Bearer ann-1", "/list Bearer ann-1", "/getMe Bearer bob-1", "/getMe Bearer bob-2", "/getMe Bearer bob-2", "/getMe Bearer bob-3"],
            Strings(result.GetProperty("sent")));
    }

    [TypeScriptFact]
    public void A_Hook_That_Ends_The_Session_Itself_Still_Marks_The_Late_401s_Of_That_Session()
        // #432: the request of the next session starts a call of its own.
        => Assert.Equal(
            """{"first":"401 true","late":"401 true","before":1,"next":"401 true","hooked":2,"calls":3}""",
            Result("endedByHook").GetRawText());

    [TypeScriptFact]
    public void A_Session_That_Begins_While_Headers_Waits_Is_Noticed_Too()
    {
        // #432: at the first request, which is sent and then counts for the session it was started in, and at the repetition, which is not sent.
        var result = Result("headersWait");

        Assert.Equal("""{"status":401,"text":"denied","asked":1,"hooked":0,"sent":["Bearer bob-1"],"seen":["Bearer bob-1 401 -"]}""", result.GetProperty("first").GetRawText());
        Assert.Equal("""{"status":401,"text":"denied","asked":2,"hooked":1,"sent":["Bearer ann-1"],"seen":["Bearer ann-1 401 -"]}""", result.GetProperty("second").GetRawText());
    }

    [TypeScriptFact]
    public void A_Request_Aborted_Before_A_Repetition_That_Does_Not_Take_Place_Fails_With_The_Abort()
        => Assert.Equal("""{"outcome":"AbortError","asked":2,"released":1,"calls":1}""", Result("abortedBefore").GetRawText());

    [TypeScriptFact]
    public void The_Calls_Of_Two_Sessions_Run_At_Once_And_Each_Outcome_Is_That_Of_Its_Session()
        // #432: ann's outcome marks all her 401s, whenever they arrive, and the end of her call leaves bob's running.
        => Assert.Equal(
            """{"hooked":["ann-1","bob-1"],"waiting":"pending","ann":["401 true","401 true","401 true"],"bob":["200 false","200 false"]}""",
            Result("bothAtOnce").GetRawText());

    [TypeScriptFact]
    public void A_Request_Whose_Headers_Waited_Until_A_Call_Was_Over_Starts_A_New_One()
        => Assert.Equal("""{"first":200,"second":401,"hooked":2}""", Result("sentAfterTheCall").GetRawText());

    [TypeScriptFact]
    public void The_Key_Is_Compared_By_Value_And_Asked_Before_The_Headers()
    {
        // #432
        var result = Result("keys");

        Assert.Equal(
            """{"text":true,"other":false,"number":true,"next":false,"kind":false,"nobody":true,"signedOut":false,"signedIn":false,"empty":false,"zero":false}""",
            result.GetProperty("values").GetRawText());
        Assert.Equal(["key", "headers", "fetch", "key", "hook", "key", "headers", "key", "fetch"], Strings(result.GetProperty("order")));
        Assert.Equal("RangeError: no store", result.GetProperty("before").GetString());
        Assert.Equal(0, result.GetProperty("unsent").GetInt32());
        Assert.Equal("RangeError: no store", result.GetProperty("at401").GetString());
        Assert.Equal(1, result.GetProperty("released").GetInt32());
    }
}
