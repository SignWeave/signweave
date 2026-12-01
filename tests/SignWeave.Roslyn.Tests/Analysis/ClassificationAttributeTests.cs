using System.Reflection;
using System.Runtime.Versioning;
using Microsoft.CodeAnalysis;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Analysis;

/// <summary>
/// #265, ADR 0039: <c>[ClientQuery]</c> and <c>[ClientMutation]</c> in the netstandard2.0 package a
/// backend references: on methods only, once, not inherited, and without <c>Targets</c>.
/// </summary>
public sealed class ClassificationAttributeTests
{
    [Theory]
    [InlineData(typeof(ClientQueryAttribute))]
    [InlineData(typeof(ClientMutationAttribute))]
    public void The_Attribute_Stands_On_A_Method_Once_And_Is_Not_Inherited(Type attribute)
    {
        var usage = attribute.GetCustomAttribute<AttributeUsageAttribute>()!;

        Assert.Equal(AttributeTargets.Method, usage.ValidOn);
        Assert.False(usage.AllowMultiple);
        Assert.False(usage.Inherited);
        Assert.True(attribute.IsSealed);
        Assert.Empty(attribute.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly));
        Assert.Equal(".NETStandard,Version=v2.0", attribute.Assembly.GetCustomAttribute<TargetFrameworkAttribute>()!.FrameworkName);
    }

    [Fact]
    public void A_Backend_Compiles_With_The_Attributes_On_Actions_And_Not_On_A_Class()
    {
        var onActions = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;
            using SignWeave;

            namespace App.Api;

            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpPost("search"), ClientQuery] public int Search() => 1;
                [HttpGet("accept"), ClientMutation] public void Accept() { }
            }
            """);
        Assert.Empty(onActions.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

        var onClass = CompilationFixture.Build("""
            using SignWeave;

            namespace App.Api;

            [ClientQuery] public sealed class ItemsController { }
            """);
        Assert.Contains(onClass.GetDiagnostics(), d => d.Id == "CS0592");
    }
}
