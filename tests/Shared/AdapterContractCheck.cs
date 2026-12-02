namespace SignWeave.Tests.Shared;

/// <summary>
/// #219, ADR 0034: TypeScript that uses the generated output of the sample backend the way a
/// consumer does, for the type check of each adapter of the TypeScript family. It compiles only
/// if the adapter contract grew additively, every method takes the per-call options, and a
/// download is a <c>FileResponse</c>.
/// </summary>
internal static class AdapterContractCheck
{
    /// <summary>
    /// <c>consumer.ts</c>, next to the output of any of the three adapters. Since #266 a request
    /// names its operation, so a request built by hand has one, and an adapter may decide on it.
    /// </summary>
    public const string Consumer = """
        import { createFilesClient, createPingClient } from "./rest-client";
        import { ok, type FileResponse, type HttpAdapter, type HttpRequest, type HttpResponse, type RequestOptions } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        // The contract as it was before it had a signal and a body stream (ADR 0026), with the
        // clone() it requires since #263: an adapter written against it is still an HttpAdapter.
        interface EarlierRequest {
            method: string;
            path: string;
            query?: Record<string, string | readonly string[] | undefined>;
            headers?: Record<string, string>;
            body?: string | FormData;
        }
        interface EarlierResponse {
            readonly status: number;
            readonly headers: { get(name: string): string | null };
            text(): Promise<string>;
            blob(): Promise<Blob>;
            clone(): EarlierResponse;
        }
        // A body that can be read once, as a real response's: a clone reads a copy of it.
        function earlierResponse(status: number, body: string): EarlierResponse {
            let read = false;
            const once = async (): Promise<string> => {
                if (read) throw new TypeError("Body has already been consumed.");
                read = true;
                return body;
            };
            return {
                status,
                headers: { get: () => null },
                text: once,
                blob: async () => new Blob([await once()]),
                clone: () => earlierResponse(status, body),
            };
        }
        const earlier = {
            async request(input: EarlierRequest): Promise<EarlierResponse> {
                return earlierResponse(input.method.length, input.path);
            },
        };
        export const handWritten: HttpAdapter = earlier;

        // A response without clone() is no HttpResponse since #263.
        // @ts-expect-error clone() is required.
        export const withoutClone: HttpResponse = { status: 200, headers: { get: () => null }, text: async () => "", blob: async () => new Blob() };

        /** Reads a clone first and the response itself after it: both have the whole body. */
        export async function cloneLeavesTheBody(response: HttpResponse): Promise<string> {
            const copy = await response.clone().text();
            const original = await response.text();
            return copy === original ? "kept " + original : `lost: ${JSON.stringify(copy)} / ${JSON.stringify(original)}`;
        }

        // A fetch Response is an HttpResponse, so an adapter on fetch returns it as it is.
        export const response: HttpResponse = new Response();
        export const onFetch: HttpAdapter = {
            request: (input: HttpRequest): Promise<HttpResponse> => fetch(input.path, { method: input.method, signal: input.signal ?? null }),
        };

        export const shipped: HttpAdapter = createHttpAdapter({
            baseUrl: "",
            headers: async () => ({ Authorization: "Bearer token" }),
            credentials: "include",
            onUnauthorized: () => true,
        });
        export const plain: HttpAdapter = createHttpAdapter({ baseUrl: "https://api.example.test", headers: () => ({}), onUnauthorized: async () => false });
        // The context of a 401 (#266): the request as sent, the response, the operation.
        export const deciding: HttpAdapter = createHttpAdapter({
            baseUrl: "",
            onUnauthorized: async ({ request, response, operation }) =>
                !operation.anonymous && request.headers?.["Authorization"] !== undefined && (await response.clone().text()) === "",
        });

        // An adapter of one's own decides on the operation: no token for an anonymous one.
        export const ownDecision: HttpAdapter = {
            request: (input: HttpRequest): Promise<HttpResponse> =>
                fetch(input.path, input.operation.anonymous ? { method: input.method } : { method: input.method, headers: { Authorization: "Bearer token" } }),
        };
        const operation: HttpRequest["operation"] = { controller: "ping", action: "ping", anonymous: true };
        export const byHand: HttpRequest = { operation, method: "GET", path: "/ping" };

        export async function calls(signal: AbortSignal): Promise<void> {
            const options: RequestOptions = {};
            await createPingClient(handWritten).ping();
            await createPingClient(onFetch).ping(options);
            await createPingClient(plain).forget("id", { signal });

            const files = createFilesClient(shipped);
            const report: FileResponse = await ok(files.report({ signal }));
            const name: string | undefined = report.fileName;
            const type: string | null = report.contentType;
            const size: number | undefined = report.size;
            const stream: ReadableStream<Uint8Array> = report.stream();
            void [name, type, size, stream];

            const image = await files.image("logo", { signal });
            if (!image.unexpected && image.status === 200) {
                const blob: Blob = await image.body.blob();
                void blob;
            }
        }
        """;

    /// <summary>
    /// <c>clone-check.ts</c>, run next to <see cref="Consumer"/>: reading a clone of a response
    /// leaves the response's own body to be read (#263), for a fetch <c>Response</c>, for the
    /// response of the hand-written adapter, and through a generated client after a wrapper read
    /// the clone. Prints one line per case.
    /// </summary>
    public const string CloneCheck = """
        import { cloneLeavesTheBody, handWritten } from "./consumer";
        import { createPingClient } from "./rest-client";
        import { ok, type HttpAdapter } from "./runtime/http-adapter";

        async function main(): Promise<void> {
            console.log("fetch: " + await cloneLeavesTheBody(new Response("body")));
            console.log("hand-written: " + await cloneLeavesTheBody(await handWritten.request({ operation: { controller: "body", action: "get", anonymous: true }, method: "GET", path: "/body" })));

            let seen = "";
            const inner: HttpAdapter = { request: async () => new Response('{"note":"pong"}', { headers: { "Content-Type": "application/json" } }) };
            const peeking: HttpAdapter = {
                async request(input) {
                    const response = await inner.request(input);
                    seen = await response.clone().text();
                    return response;
                },
            };
            const answer = await ok(createPingClient(peeking).ping());
            console.log(`wrapper: ${seen} / ${JSON.stringify(answer)}`);

            // A clone is taken before the body is read: a fetch Response refuses one after.
            const read = new Response("body");
            await read.text();
            try {
                read.clone();
                console.log("clone after reading: taken");
            } catch (e) {
                console.log("clone after reading: " + (e instanceof Error ? e.name : String(e)));
            }
        }

        void main();
        """;

    /// <summary><c>consumer-vue.ts</c>: the composable hands the client on, options and files included.</summary>
    public const string VueConsumer = """
        import { useFilesClient } from "./composables/useFilesClient";
        import { ok, type FileResponse } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        export async function download(signal: AbortSignal): Promise<FileResponse> {
            const { client } = useFilesClient({ adapter: createHttpAdapter({ baseUrl: "" }) });
            await client.value.upload({ file: new Blob() }, { signal });
            return ok(client.value.report({ signal }));
        }
        """;

    /// <summary><c>consumer-react.ts</c>: the hook hands the client on, options and files included.</summary>
    public const string ReactConsumer = """
        import { useFilesClient } from "./hooks/useFilesClient";
        import { ok, type FileResponse, type HttpAdapter } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        const adapter: HttpAdapter = createHttpAdapter({ baseUrl: "" });

        export function useDownload(): (signal: AbortSignal) => Promise<FileResponse> {
            const files = useFilesClient(adapter);
            return async (signal) => {
                await files.upload({ file: new Blob() }, { signal });
                return ok(files.report({ signal }));
            };
        }
        """;
}
