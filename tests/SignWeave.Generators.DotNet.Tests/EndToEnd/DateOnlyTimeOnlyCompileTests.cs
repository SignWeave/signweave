using System.Diagnostics;
using SignWeave.Core.IR;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.EndToEnd;

/// <summary>
/// Regression test for the DateOnly/TimeOnly → DateTime/TimeSpan remap on
/// netstandard2.0. The SampleBackend doesn't exercise these primitives, so a
/// hand-built model is the only coverage. Asserts the generated csproj builds
/// cleanly against netstandard2.0 and net10.0 even when the contracts include
/// DateOnly and TimeOnly fields.
/// </summary>
public sealed class DateOnlyTimeOnlyCompileTests : IDisposable
{
    private readonly string _outputDir;

    public DateOnlyTimeOnlyCompileTests()
    {
        _outputDir = Path.Combine(Path.GetTempPath(), "signweave-dotnet-dateonly-" + Guid.NewGuid());
        Directory.CreateDirectory(_outputDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_outputDir))
        {
            try
            { Directory.Delete(_outputDir, recursive: true); }
            catch { /* best effort */ }
        }
    }

    [Fact(Timeout = 300_000)]
    public async Task Generated_Client_With_DateOnly_And_TimeOnly_Fields_Builds_On_All_TFMs()
    {
        await Task.Yield(); // make this genuinely async so xUnit Timeout is honoured
        var model = BuildModelWithDateOnlyAndTimeOnly();

        var files = DotNetGenerator.Generate(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "DateOnlyCheck.Client",
            EmitBanner = false,
        });

        foreach (var file in files)
        {
            var fullPath = Path.Combine(_outputDir, file.RelativePath);
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(fullPath, file.Contents);
        }

        var csprojPath = Path.Combine(_outputDir, "DateOnlyCheck.Client.csproj");
        Assert.True(File.Exists(csprojPath), "generated csproj missing");

        RunDotnetBuild(csprojPath, "netstandard2.0");
        RunDotnetBuild(csprojPath, "net10.0");
    }

    private static Model BuildModelWithDateOnlyAndTimeOnly()
    {
        var record = new RecordType
        {
            Id = new TypeId("Test.ScheduleEntry"),
            Name = "ScheduleEntry",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields =
            [
                new FieldShape
                {
                    Name = "Day",
                    Type = new PrimitiveRef(PrimitiveKind.DateOnly),
                    IsRequired = true,
                    Filter = FilterMetadata.Empty,
                },
                new FieldShape
                {
                    Name = "StartTime",
                    Type = new PrimitiveRef(PrimitiveKind.TimeOnly),
                    IsRequired = true,
                    Filter = FilterMetadata.Empty,
                },
                new FieldShape
                {
                    Name = "EndTime",
                    Type = new PrimitiveRef(PrimitiveKind.TimeOnly),
                    IsRequired = false,
                    IsNullable = true,
                    Filter = FilterMetadata.Empty,
                },
                // Also covers the [property: JsonPropertyName] emitted for a wire-name override,
                // which must compile against the System.Text.Json package on netstandard2.0.
                new FieldShape
                {
                    Name = "Label",
                    WireName = "label_text",
                    Type = new PrimitiveRef(PrimitiveKind.String),
                    IsRequired = true,
                    Filter = FilterMetadata.Empty,
                },
            ],
        };

        return new Model
        {
            Header = new ModelHeader
            {
                IrVersion = "0.1.0",
                GeneratorVersion = "0.1.0-test",
                SourceProjectName = "DateOnlyCheck",
            },
            Types = [record],
            Hubs = [],
            Rest = [],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten },
            },
        };
    }

    private static void RunDotnetBuild(string csprojPath, string targetFramework)
    {
        var psi = new ProcessStartInfo("dotnet", $"build \"{csprojPath}\" --framework {targetFramework} --verbosity minimal --nologo")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start dotnet process.");

        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.True(process.ExitCode == 0,
            $"dotnet build {targetFramework} failed with exit code {process.ExitCode}.\n"
            + $"stdout:\n{stdout}\n\n"
            + $"stderr:\n{stderr}");
    }
}
