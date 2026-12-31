using SignWeave.Core.IR;

namespace SignWeave.Cli.Commands;

/// <summary>
/// What <c>inspect --summary</c> says about one target (#409): how much its client has, counted
/// in the model the client is generated from. The property names, in camelCase, are the keys of
/// the JSON report.
/// </summary>
/// <param name="Target">The target.</param>
/// <param name="Adapter">Its adapter.</param>
/// <param name="Operations">The operations of all its controllers.</param>
/// <param name="Hubs">Its hubs.</param>
/// <param name="Controllers">The controllers that have an operation in the client, sorted by full name.</param>
internal sealed record TargetSummary(string Target, string Adapter, int Operations, int Hubs, IReadOnlyList<ControllerSummary> Controllers)
{
    /// <param name="target">The target the model was extracted for.</param>
    /// <param name="adapter">Its adapter.</param>
    /// <param name="model">The model.</param>
    /// <param name="controllerNames">The full names of the controllers behind <see cref="Model.Rest"/>, in the same order.</param>
    public static TargetSummary Of(string target, string adapter, Model model, IReadOnlyList<string> controllerNames)
        => new(
            target,
            adapter,
            model.Rest.Sum(resource => resource.Operations.Count),
            model.Hubs.Count,
            model.Rest.Zip(controllerNames, (resource, name) => new ControllerSummary(
                    name,
                    resource.Filter.PerTarget.GetValueOrDefault(target)?.RenamedTo,
                    resource.Operations.Count))
                .OrderBy(controller => controller.Controller, StringComparer.Ordinal)
                .ToList());
}

/// <summary>One controller of a <see cref="TargetSummary"/>.</summary>
/// <param name="Controller">Its full name, as the <c>include</c> and <c>exclude</c> patterns match it.</param>
/// <param name="RenamedTo">The client's name for it, where it is renamed.</param>
/// <param name="Operations">Its operations in the client, those it has from a base class included.</param>
internal sealed record ControllerSummary(string Controller, string? RenamedTo, int Operations);
