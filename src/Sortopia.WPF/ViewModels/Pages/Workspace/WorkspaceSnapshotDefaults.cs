using Microsoft.FSharp.Collections;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces.Serialization;

namespace Sortopia.WPF.ViewModels.Pages.Workspace;

internal static class WorkspaceSnapshotDefaults
{
    internal static parameterBindingDto[] FromInvocation(runParameters invocation, string function, poolModelInfo? model = null)
    {
        var definition = function == ResultsFunctionNames.toroidalSgd
            ? SgdFunctions.toroidalForKind(model?.Kind ?? throw new ArgumentException("The snapshot needs one nonempty model kind."))
            : ResultsFunctionCatalog.require(function);
        var parameters = invocation.Parameters.ParamMap.Values
            .Where(binding => definition.RequiredParameters.Any(key => key.Name == binding.KeyName))
            .Select(binding => binding.KeyName == "DistinctSorterHashes" && binding.ValueType == parameterValueType.Boolean
                ? ParameterBinding.fromText(binding.KeyName, parameterValueType.DistinctSorterHashes,
                    bool.Parse(binding.FormattedValue) ? "Global" : "None") : binding).ToList();
        // A branch from an original MSUF_K snapshot starts with its shared mix at both levels.
        if (definition.RequiredParameters.Any(key => key.Name == "SeedOrthoRate")
            && parameters.All(binding => binding.KeyName != "SeedOrthoRate"))
        {
            var weights = parameters.Where(b => b.KeyName is "OrthoRate" or "ParaRate" or "SelfSymRate").ToArray();
            foreach (var weight in weights)
                parameters.Add(ParameterBinding.fromText("Seed" + weight.KeyName, weight.ValueType, weight.FormattedValue));
        }
        var missing = definition.RequiredParameters.Where(key => parameters.All(binding => binding.KeyName != key.Name)).ToArray();
        parameters.AddRange(definition.ParameterSupport.Defaults.Invoke(new(
            ListModule.OfSeq(parameters), model is null ? [] : ListModule.OfArray(new[] { ParameterBinding.create(ParamKeys.channelCountKey, model.Channels) }), ListModule.OfArray(missing))));
        FunctionValidation.validate(definition, parameterSet.fromBindings(ListModule.OfSeq(parameters)));
        return parameters.Select(ParameterBindingDto.fromDomain).ToArray();
    }
}
