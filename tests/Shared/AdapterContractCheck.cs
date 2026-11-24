namespace SignWeave.Tests.Shared;

/// <summary>
/// #219, ADR 0034: TypeScript that uses the generated output of the sample backend the way a
/// consumer does, for the type check of each adapter of the TypeScript family. It compiles only
/// if the adapter contract grew additively, every method takes the per-call options, and a
/// download is a <c>FileResponse</c>.
/// </summary>
internal static class AdapterContractCheck
{
    /// <summary><c>consumer.ts</c>, next to the output of any of the three adapters.</summary>
    public const string Consumer = """
        import { createFilesClient, createPingClient } from "./rest-client";
        import type { FileResponse, HttpAdapter, HttpRequest, HttpResponse, RequestOptions } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        // The contract as it was before it had a signal and a body stream (ADR 0026): an adapter
        // written against it is still an HttpAdapter.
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
        }
        const earlier = {
            async request(input: EarlierRequest): Promise<EarlierResponse> {
                return { status: input.method.length, headers: { get: () => null }, text: async () => "", blob: async () => new Blob() };
            },
        };
        export const handWritten: HttpAdapter = earlier;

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

        export async function calls(signal: AbortSignal): Promise<void> {
            const options: RequestOptions = {};
            await createPingClient(handWritten).ping();
            await createPingClient(onFetch).ping(options);
            await createPingClient(plain).forget("id", { signal });

            const files = createFilesClient(shipped);
            const report: FileResponse = await files.report({ signal });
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

    /// <summary><c>consumer-vue.ts</c>: the composable hands the client on, options and files included.</summary>
    public const string VueConsumer = """
        import { useFilesClient } from "./composables/useFilesClient";
        import type { FileResponse } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        export async function download(signal: AbortSignal): Promise<FileResponse> {
            const { client } = useFilesClient({ adapter: createHttpAdapter({ baseUrl: "" }) });
            await client.value.upload({ file: new Blob() }, { signal });
            return client.value.report({ signal });
        }
        """;

    /// <summary><c>consumer-react.ts</c>: the hook hands the client on, options and files included.</summary>
    public const string ReactConsumer = """
        import { useFilesClient } from "./hooks/useFilesClient";
        import type { FileResponse, HttpAdapter } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        const adapter: HttpAdapter = createHttpAdapter({ baseUrl: "" });

        export function useDownload(): (signal: AbortSignal) => Promise<FileResponse> {
            const files = useFilesClient(adapter);
            return async (signal) => {
                await files.upload({ file: new Blob() }, { signal });
                return files.report({ signal });
            };
        }
        """;
}
