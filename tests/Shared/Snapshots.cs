using System.Reflection;
using System.Runtime.CompilerServices;
using SignWeave.Core.IR;

// Verify's and Xunit's namespaces are not imported here: the projects this file is linked
// into have them as global usings, where a using directive would be flagged as unnecessary.
namespace SignWeave.Tests.Shared;

/// <summary>
/// Compares what the tests produce for a sample backend with the snapshot files committed
/// under <c>Snapshots/&lt;backend&gt;/</c> of the test project (#72). A change to the output then
/// shows up in review as a diff of those files, also where no assertion looks.
/// </summary>
/// <remarks>
/// To accept a change, run the tests with <c>SIGNWEAVE_UPDATE_SNAPSHOTS=1</c>: the snapshot files
/// are rewritten and the tests pass. Review the result as a git diff.
/// </remarks>
internal static class Snapshots
{
    public const string UpdateVariable = "SIGNWEAVE_UPDATE_SNAPSHOTS";

    private static bool Update => Environment.GetEnvironmentVariable(UpdateVariable) is "1" or "true";

    [ModuleInitializer]
    internal static void Initialize()
    {
        // Compared as text, so a difference reads as a text diff. Verify treats an extension it
        // does not know as binary.
        EmptyFiles.FileExtensions.AddTextExtensions("cs", "csproj", "props", "config", "md", "ts");

        // A change is reviewed as a git diff of the snapshot files, not in a diff tool opened
        // for each of them.
        DiffEngine.DiffRunner.Disabled = true;

        // The model snapshot: a type id as its string, and the concrete type of a record that
        // belongs to one of the model's type hierarchies.
        VerifierSettings.AddExtraSettings(settings =>
        {
            settings.Converters.Add(new TypeIdConverter());
            settings.Converters.Add(new WithTypeName<TypeRef>());
            settings.Converters.Add(new WithTypeName<TypeDefinition>());
            settings.Converters.Add(new WithTypeName<EnumWireFormat>());
        });
    }

    /// <summary>
    /// Compares each generated file with <c>Snapshots/&lt;backend&gt;/&lt;path&gt;.verified.&lt;ext&gt;</c>.
    /// Every file is compared before the test fails, and a snapshot without a generated file
    /// fails it too.
    /// </summary>
    public static async Task MatchFilesAsync(
        string backend,
        IEnumerable<(string RelativePath, string Contents)> files,
        [CallerFilePath] string testFile = "")
    {
        var root = Path.Combine(ProjectDirectory(testFile), "Snapshots", backend);
        var problems = new List<string>();
        var snapshots = files
            .OrderBy(file => file.RelativePath, StringComparer.Ordinal)
            .Select(file => new Snapshot(root, file.RelativePath, file.Contents))
            .ToList();

        // Verify names a snapshot by its folder and its file name without the extension, so
        // two generated files that differ only in the extension cannot both have one.
        var shared = snapshots.GroupBy(s => Path.Combine(s.Directory, s.Name), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        Xunit.Assert.True(shared is null, $"{string.Join(" and ", shared?.Select(s => s.RelativePath) ?? [])} differ only in the extension; Snapshots cannot tell them apart.");

        // Before comparing: a file whose name changed only in its case would otherwise be read
        // as its own predecessor on a case-insensitive file system, and pass there alone.
        var paths = snapshots.Select(s => s.Path).ToHashSet(StringComparer.Ordinal);
        if (Directory.Exists(root))
        {
            foreach (var stale in Directory.EnumerateFiles(root, "*.verified.*", SearchOption.AllDirectories)
                .Where(path => !paths.Contains(path) && Path.GetFileName(path) != ModelFileName + ".verified.txt"))
            {
                if (Update)
                    File.Delete(stale);
                else
                    problems.Add($"{Path.GetRelativePath(root, stale)} is a snapshot of a file that is no longer generated.");
            }
        }

        foreach (var snapshot in snapshots)
        {
            try
            {
                await Verifier.Verify(snapshot.Contents, snapshot.Extension, Settings(snapshot.Directory, snapshot.Name), testFile);
            }
            catch (Exception e) when (e.GetType().Name == "VerifyException")
            {
                // Verify's own message lists files; the first difference is what a CI log needs.
                problems.Add($"{snapshot.RelativePath} differs from its snapshot: {snapshot.FirstDifference()}");
            }
        }

        Xunit.Assert.True(
            problems.Count == 0,
            $"The output for {backend} does not match Snapshots/{backend}:\n  {string.Join("\n  ", problems)}\n"
            + $"If the change is intended, run the tests with {UpdateVariable}=1 and review the git diff.");
    }

    /// <summary>Compares the extracted model with <c>Snapshots/&lt;backend&gt;/model.verified.txt</c>.</summary>
    public static async Task MatchModelAsync(string backend, Model model, [CallerFilePath] string testFile = "")
    {
        var directory = Path.Combine(ProjectDirectory(testFile), "Snapshots", backend);
        await Verifier.Verify(model, Settings(directory, ModelFileName), testFile);
    }

    private const string ModelFileName = "model";

    /// <summary>Compares a text with <c>Snapshots/&lt;folder&gt;/&lt;fileName&gt;.verified.txt</c>.</summary>
    public static async Task MatchTextAsync(string folder, string fileName, string text, [CallerFilePath] string testFile = "")
    {
        var directory = Path.Combine(ProjectDirectory(testFile), "Snapshots", folder);
        await Verifier.Verify(text, Settings(directory, fileName), testFile);
    }

    /// <summary>A generated file and where its snapshot is.</summary>
    private sealed record Snapshot(string Root, string RelativePath, string Contents)
    {
        public string Directory { get; } = System.IO.Path.GetFullPath(System.IO.Path.Combine(Root, System.IO.Path.GetDirectoryName(RelativePath) ?? string.Empty));

        public string Name => System.IO.Path.GetFileNameWithoutExtension(RelativePath);

        public string Extension => System.IO.Path.GetExtension(RelativePath).TrimStart('.');

        public string Path => System.IO.Path.Combine(Directory, $"{Name}.verified.{Extension}");

        /// <summary>The first line in which the output and the snapshot differ, for the failure message.</summary>
        public string FirstDifference()
        {
            if (!File.Exists(Path))
                return "there is no snapshot file yet.";

            var expected = File.ReadAllText(Path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var actual = Contents.Split('\n');
            var line = Enumerable.Range(0, Math.Max(expected.Length, actual.Length))
                .Where(i => i >= expected.Length || i >= actual.Length || expected[i] != actual[i])
                .Select(i => (int?)i)
                .FirstOrDefault();
            return line is { } at
                ? $"line {at + 1} is {Quote(actual, at)}, the snapshot has {Quote(expected, at)}."
                : "no line differs; look at the encoding and the line endings.";

            static string Quote(string[] lines, int index)
                => index >= lines.Length ? "no such line" : "`" + (lines[index].Length > 120 ? lines[index][..120] + "…" : lines[index]) + "`";
        }
    }
    private static VerifySettings Settings(string directory, string fileName)
    {
        var settings = new VerifySettings();
        settings.UseDirectory(directory);
        settings.UseFileName(fileName);
        if (Update)
            settings.AutoVerify();
        return settings;
    }

    private static string ProjectDirectory(string testFile)
    {
        for (var dir = new FileInfo(testFile).Directory; dir is not null; dir = dir.Parent)
        {
            if (dir.EnumerateFiles("*.csproj").Any())
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate the test project of " + testFile);
    }

    private sealed class TypeIdConverter : WriteOnlyJsonConverter<TypeId>
    {
        public override void Write(VerifyJsonWriter writer, TypeId value) => writer.WriteValue(value.Value);
    }

    /// <summary>
    /// Writes a record with its concrete type in front of its properties. Without it the
    /// members of a hierarchy cannot be told apart where they have the same properties, or none.
    /// </summary>
    private sealed class WithTypeName<T> : WriteOnlyJsonConverter<T>
        where T : notnull
    {
        public override void Write(VerifyJsonWriter writer, T value)
        {
            writer.WriteStartObject();
            writer.WritePropertyName("$type");
            writer.WriteValue(value.GetType().Name);
            foreach (var property in Properties(value.GetType()))
                writer.WriteMember(value, property.GetValue(value), property.Name);
            writer.WriteEndObject();
        }

        // Base type first, each type's properties as declared.
        private static IEnumerable<PropertyInfo> Properties(Type type)
            => (type.BaseType is { } parent && parent != typeof(object) ? Properties(parent) : [])
                .Concat(type
                    .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .OrderBy(property => property.MetadataToken));
    }
}
