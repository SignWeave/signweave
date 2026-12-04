using System.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.EndToEnd;

/// <summary>
/// #159, #32, #240: a generated REST client compiles whatever the type of a path, query or
/// header parameter is. The model has one operation for every kind of value in every position and with every
/// nullability, which is where the emitter has produced code that does not compile three times
/// (a nullable-conditional call on a value type, a format overload a type does not have).
/// A second resource has parameters named like everything a generated method declares itself.
/// </summary>
public sealed class UrlValueMatrixCompileTests : IDisposable
{
    private readonly string _outputDir = Path.Combine(Path.GetTempPath(), "signweave-dotnet-urlvalues-" + Guid.NewGuid());

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_outputDir))
                Directory.Delete(_outputDir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort; a failure to clean up must not replace the test's own result.
        }
    }

    [Fact]
    public void The_Client_Compiles_For_Every_Kind_Of_Value_In_Every_Position_And_For_Every_Parameter_Name()
        => GeneratedCodeCompiler.Compile(Generate().Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "Forms.cs" or "FileResponse.cs" or "ApiResult.cs" or "Internal/GlobalUsings.cs"));

    // netstandard2.0 is where the difference is: DateOnly and TimeOnly are DateTime and TimeSpan
    // there, and several format overloads do not exist.
    [Fact(Timeout = 300_000)]
    public async Task The_Client_Builds_On_All_Target_Frameworks()
    {
        await Task.Yield(); // genuinely async, so the timeout applies

        foreach (var file in Generate())
        {
            var path = Path.Combine(_outputDir, file.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Contents);
        }

        var project = Path.Combine(_outputDir, "UrlValues.Client.csproj");
        RunDotnetBuild(project, "netstandard2.0");
        RunDotnetBuild(project, "net10.0");
    }

    private static IReadOnlyList<EmittedFile> Generate()
        => DotNetGenerator.Generate(BuildModel(), new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "UrlValues.Client",
            EmitBanner = false,
        });

    private static Model BuildModel()
    {
        var kind = new EnumType
        {
            Id = new TypeId("Test.Kind"),
            Name = "Kind",
            Filter = FilterMetadata.Empty,
            WireFormat = new IntegerEnumWireFormat(),
            Members =
            [
                new EnumMember { Name = "First", IntegerValue = 0, WireName = "First" },
                new EnumMember { Name = "Second", IntegerValue = 1, WireName = "Second" },
            ],
        };
        var thing = new RecordType
        {
            Id = new TypeId("Test.Thing"),
            Name = "Thing",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields = [new FieldShape { Name = "Id", Type = new PrimitiveRef(PrimitiveKind.Int32), IsRequired = true, Filter = FilterMetadata.Empty }],
        };
        // Contracts named like the checks on path values a client class declares itself (ADR 0030).
        var namedLikeChecks = new[] { "PathSegment", "PathPart", "PathRest" }
            .Select(name => thing with { Id = new TypeId("Test." + name), Name = name })
            .ToList();

        // Every primitive, an enum, and a record (which no binder reads, but which must compile).
        TypeRef[] types =
        [
            .. Enum.GetValues<PrimitiveKind>().Select(k => (TypeRef)new PrimitiveRef(k)),
            new NamedTypeRef { Target = kind.Id },
            new NamedTypeRef { Target = thing.Id },
        ];

        var operations = new List<RestOperation>();
        foreach (var type in types)
        {
            // Path: a plain segment and a catch-all, each required, nullable and optional.
            operations.Add(Operation(operations.Count, "a/{value}", Parameter(type, RestParameterLocation.Path, required: true, nullable: false)));
            operations.Add(Operation(operations.Count, "b/{value}", Parameter(type, RestParameterLocation.Path, required: true, nullable: true)));
            operations.Add(Operation(operations.Count, "c/{value?}", Parameter(type, RestParameterLocation.Path, required: false, nullable: true)));
            operations.Add(Operation(operations.Count, "d/{*value}", Parameter(type, RestParameterLocation.Path, required: true, nullable: false)));
            operations.Add(Operation(operations.Count, "e/{*value}", Parameter(type, RestParameterLocation.Path, required: false, nullable: true)));

            // A query carries values only (#290): the extractor leaves anything else out with
            // SW2007, and the builders throw for it (QueryValueGuardTests). A header keeps them all.
            var inQuery = FlatValues.IsValue(type, id => id == thing.Id);
            // A dictionary (#290): the value as the key, as the value, and in a collection as the
            // value; required, optional and refused when empty. One of each, and only for the
            // kinds whose text differs between the target frameworks or the reference types,
            // which keeps the client below the size at which its template cuts it off (a bug of
            // its own).
            if (inQuery && (type is NamedTypeRef || (type is PrimitiveRef { Kind: var dictionaryKind } && DictionaryKinds.Contains(dictionaryKind))))
            {
                var stringKey = new PrimitiveRef(PrimitiveKind.String);
                operations.Add(Operation(operations.Count, "q", Parameter(new MapTypeRef { Key = type, Value = stringKey }, RestParameterLocation.Query, required: true, nullable: false)));
                operations.Add(Operation(operations.Count, "r", Parameter(new MapTypeRef { Key = stringKey, Value = type, ValueNullable = true }, RestParameterLocation.Query, required: false, nullable: true)));
                var ofLists = new MapTypeRef { Key = stringKey, Value = new ListTypeRef { Element = type, ElementNullable = true, Shape = CollectionShape.ReadOnlyList } };
                var refused = Parameter(ofLists, RestParameterLocation.Query, required: true, nullable: false) with { IsRefusedWithoutKey = true };
                operations.Add(Operation(operations.Count, "s", refused));
            }

            if (inQuery)
            {
                // Query: a single value and a collection, each required, nullable and optional.
                operations.Add(Operation(operations.Count, "f", Parameter(type, RestParameterLocation.Query, required: true, nullable: false)));
                operations.Add(Operation(operations.Count, "g", Parameter(type, RestParameterLocation.Query, required: true, nullable: true)));
                operations.Add(Operation(operations.Count, "h", Parameter(type, RestParameterLocation.Query, required: false, nullable: true)));
            }

            foreach (var elementNullable in new[] { false, true })
            {
                var list = new ListTypeRef { Element = type, ElementNullable = elementNullable, Shape = CollectionShape.ReadOnlyList };
                var array = new ArrayTypeRef { Element = type, ElementNullable = elementNullable };
                if (inQuery)
                {
                    operations.Add(Operation(operations.Count, "i", Parameter(list, RestParameterLocation.Query, required: true, nullable: false)));
                    operations.Add(Operation(operations.Count, "j", Parameter(list, RestParameterLocation.Query, required: false, nullable: true)));
                    operations.Add(Operation(operations.Count, "k", Parameter(array, RestParameterLocation.Query, required: true, nullable: false)));
                }
                // A header that is a collection (#240).
                operations.Add(Operation(operations.Count, "o", Parameter(list, RestParameterLocation.Header, required: true, nullable: false)));
                operations.Add(Operation(operations.Count, "p", Parameter(array, RestParameterLocation.Header, required: false, nullable: true)));
            }

            // Header (#240): a single value, required, nullable and optional.
            operations.Add(Operation(operations.Count, "l", Parameter(type, RestParameterLocation.Header, required: true, nullable: false)));
            operations.Add(Operation(operations.Count, "m", Parameter(type, RestParameterLocation.Header, required: true, nullable: true)));
            operations.Add(Operation(operations.Count, "n", Parameter(type, RestParameterLocation.Header, required: false, nullable: true)));
        }

        return new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "UrlValues" },
            Types = [kind, thing, .. namedLikeChecks],
            Hubs = [],
            Rest =
            [
                new RestResource { Name = "Matrix", RoutePrefix = "matrix", Operations = operations, Filter = FilterMetadata.Empty },
                new RestResource { Name = "Names", RoutePrefix = "names", Operations = NameOperations(thing.Id, namedLikeChecks.Select(type => type.Id)), Filter = FilterMetadata.Empty },
            ],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten },
            },
        };
    }

    /// <summary>
    /// Operations whose parameters are named like everything a generated method declares itself,
    /// one for each shape of method that declares it: a result with one status and with several,
    /// a request body, and both kinds of form. Each has a catch-all and a query collection too,
    /// for the names those bring.
    /// </summary>
    private static List<RestOperation> NameOperations(TypeId thing, IEnumerable<TypeId> namedLikeChecks)
    {
        // The fields, the parameters the method adds, its locals, the names it falls back to
        // when one of those is taken, and two keywords.
        string[] names =
        [
            "_http", "_json", "body", "form", "ct", "path", "query", "url", "request", "response", "content", "stream",
            "__body", "__form", "__ct", "__item", "__s", "__seg_rest", "event", "class",
            // The client class's own checks on path values (ADR 0030).
            "PathSegment", "PathPart", "PathRest",
            // What a method with a header parameter declares and calls (#240).
            "__header", "AddHeader", "HeaderElement",
            // What a method with a dictionary declares (#290).
            "__index", "__entry", "__key",
        ];
        var text = new PrimitiveRef(PrimitiveKind.String);
        RestParameter[] parameters =
        [
            new() { Name = "id", Type = text, Location = RestParameterLocation.Path, IsRequired = true },
            new() { Name = "part", Type = text, Location = RestParameterLocation.Path, IsRequired = true },
            new() { Name = "rest", Type = text, Location = RestParameterLocation.Path, IsRequired = true },
            .. names.Select(name => new RestParameter { Name = name, Type = text, Location = RestParameterLocation.Query, IsRequired = true }),
            new() { Name = "list", Type = new ListTypeRef { Element = text, Shape = CollectionShape.ReadOnlyList }, Location = RestParameterLocation.Query, IsRequired = true },
            new() { Name = "map", Type = new MapTypeRef { Key = text, Value = new ListTypeRef { Element = text, Shape = CollectionShape.ReadOnlyList } }, Location = RestParameterLocation.Query, IsRequired = true },
            new() { Name = "trace", Type = text, Location = RestParameterLocation.Header, IsRequired = true },
            new() { Name = "marks", Type = new ListTypeRef { Element = text, Shape = CollectionShape.ReadOnlyList }, Location = RestParameterLocation.Header },
        ];
        var body = new NamedTypeRef { Target = thing };
        RestResponse[] one = [new RestResponse { StatusCode = 200, Type = body }];
        RestResponse[] several = [new RestResponse { StatusCode = 200, Type = body }, new RestResponse { StatusCode = 404, Type = body }];
        var form = new RestForm
        {
            Fields =
            [
                new RestFormField { Name = "title", Type = text, IsRequired = true },
                new RestFormField { Name = "file", Type = new BinaryRef(), IsRequired = true },
                new RestFormField { Name = "tags", Type = new ArrayTypeRef { Element = text } },
                new RestFormField { Name = "labels", Type = new MapTypeRef { Key = text, Value = text } },
            ],
        };

        RestOperation Named(string name, RestMethod method, RestResponse[] responses) => new()
        {
            Name = name,
            Method = method,
            Path = name + "/{id}/v{part}/{*rest}",
            Parameters = parameters,
            Responses = responses,
            Filter = FilterMetadata.Empty,
        };

        return
        [
            Named("One", RestMethod.Get, one),
            Named("Several", RestMethod.Get, several),
            Named("WithBody", RestMethod.Post, several) with { Body = new RestBody { Type = body, ContentType = "application/json" } },
            Named("WithForm", RestMethod.Post, one) with { Form = form },
            Named("WithRawForm", RestMethod.Post, one) with { Form = new RestForm { IsRaw = true } },
            // A contract of a check's name next to the check, in one class.
            .. namedLikeChecks.Select((type, index) => Named("Returns" + index, RestMethod.Get, [new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = type } }])),
        ];
    }

    /// <summary>The kinds a dictionary of the matrix is made of (#290).</summary>
    private static readonly HashSet<PrimitiveKind> DictionaryKinds =
    [
        PrimitiveKind.String, PrimitiveKind.Int32, PrimitiveKind.Guid, PrimitiveKind.DateOnly, PrimitiveKind.TimeOnly,
        PrimitiveKind.DateTimeOffset, PrimitiveKind.Bytes, PrimitiveKind.Uri,
    ];

    private static RestParameter Parameter(TypeRef type, RestParameterLocation location, bool required, bool nullable)
        => new() { Name = "value", Type = type, Location = location, IsRequired = required, IsNullable = nullable };

    private static RestOperation Operation(int index, string path, RestParameter parameter)
        => new()
        {
            Name = $"Op{index}",
            Method = RestMethod.Get,
            Path = $"{index}/{path}",
            Parameters = [parameter],
            Responses = [new RestResponse { StatusCode = 204 }],
            Filter = FilterMetadata.Empty,
        };

    private static void RunDotnetBuild(string project, string targetFramework)
    {
        var start = new ProcessStartInfo("dotnet", $"build \"{project}\" --framework {targetFramework} --verbosity minimal --nologo")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start dotnet.");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.True(process.ExitCode == 0, $"dotnet build {targetFramework} failed with exit code {process.ExitCode}.\nstdout:\n{stdout}\n\nstderr:\n{stderr.Result}");
    }
}
