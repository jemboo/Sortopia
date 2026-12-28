using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.WPF.Settings;
using Sortopia.WPF.ViewModels.Shared;

namespace Sortopia.WPF.ViewModels.Pages.ResultsExecution;

internal sealed record ExecutionParameterColumns(string[] Names, HashSet<ExecutionColumnId> Varying)
{
    internal static ExecutionParameterColumns ForRows(IEnumerable<WorkItemStatusRow> rows)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var first = new Dictionary<ExecutionColumnId, parameterValue>();
        var varying = new HashSet<ExecutionColumnId>();

        // Compare supplied values only. Missing inputs and unreadable files have no value.
        void Observe(ExecutionColumnId id, parameterValue value)
        {
            if (!first.TryAdd(id, value) && !first[id].Equals(value)) varying.Add(id);
        }

        foreach (var group in rows.Where(row => row.Parameters is not null).GroupBy(row => row.FunctionName))
        {
            var supplied = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in group)
            {
                foreach (var binding in row.Parameters!.Parameters.ParamMap.Values)
                {
                    supplied.Add(binding.KeyName);
                    Observe(ExecutionColumnId.Parameter(binding.KeyName), binding.Value);
                }
                foreach (var (input, bindings) in row.SetupQueries.Inputs)
                    foreach (var binding in bindings ?? [])
                        Observe(new SetupQueryKey(input, binding.KeyName).ColumnId, binding.Value);
            }

            // Keep saved keys, including legacy ones, and resolve source-specific
            // requirements against the models represented in this run filter.
            names.UnionWith(supplied);
            if (ResultsFunctionCatalog.functions.TryGetValue(group.Key, out var definition))
                names.UnionWith(definition.ParametersFor(supplied).Select(key => key.Name));
        }
        return new(names.Order(StringComparer.Ordinal).ToArray(), varying);
    }
}
