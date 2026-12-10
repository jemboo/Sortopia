using Sortopia.Core.Serialization;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces;
using Sortopia.Workspaces.Serialization;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class DistinctSorterHashesTests
{
    public static IEnumerable<object[]> Functions => ResultsFunctionCatalog.functions
        .Where(entry => entry.Key.StartsWith("sorter-sgd.", StringComparison.Ordinal))
        .Select(entry => new object[] { entry.Key });

    [Theory]
    [MemberData(nameof(Functions))]
    public void Every_sgd_function_offers_typed_hash_scopes(string name)
    {
        var editor = new WorkspaceTreeNode(WorkspaceEntityKind.Module, "SGD", family: hierarchyKind.Branch).Editor!;
        editor.ResultsFunctionName = name;
        editor.AddRequiredResultsDefaultsCommand.Execute(null);
        var row = Assert.Single(editor.ResultsParameterDefaults, row => row.Key == "DistinctSorterHashes");
        Assert.Equal(parameterValueType.DistinctSorterHashes, row.Value.ValueType);
        Assert.True(row.Value.HasChoices);
        Assert.False(row.Value.IsBoolean);
        Assert.Equal(new[] { "Local", "Global", "None" }, row.Value.Choices);
        Assert.Equal("None", row.Value.Text);
        var definition = ResultsFunctionCatalog.require(name);
        var defaults = parameterSet.fromBindings(definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters)));
        foreach (var scope in DistinctSorterHashes.all)
        {
            row.Value.Text = DistinctSorterHashes.toString(scope);
            Assert.Empty(row.Error);
            FunctionValidation.validate(definition, defaults.WithBinding(ParameterBinding.create(ParamKeys.distinctSorterHashesKey, scope)));
        }
        row.Value.Text = "True";
        Assert.NotEmpty(row.Error);
        Assert.Throws<ArgumentException>(() => FunctionValidation.validate(definition,
            defaults.WithBinding(ParameterBinding.fromText("DistinctSorterHashes", parameterValueType.Boolean, "true"))));
    }

    [Theory]
    [InlineData("Local")]
    [InlineData("Global")]
    [InlineData("None")]
    public void Scopes_round_trip_with_canonical_text_and_distinct_query_identities(string scope)
    {
        var value = DistinctSorterHashes.fromString(scope);
        var binding = ParameterBinding.create(ParamKeys.distinctSorterHashesKey, value);
        Assert.Equal(value, parameterSet.fromBindings([binding]).TryFind(ParamKeys.distinctSorterHashesKey).Value);
        Assert.Equal(scope, binding.FormattedValue);
        Assert.Equal(binding, ParameterBinding.fromText(binding.KeyName, binding.ValueType, scope.ToLowerInvariant()));
        Assert.Equal(binding, ParameterBindingDto.toDomain(MessagePackSetup.deserialize<parameterBindingDto>(
            MessagePackSetup.serialize(ParameterBindingDto.fromDomain(binding)))));
        var project = Guid.NewGuid();
        Guid Key(string text) => DataKey.create(project, "Results", false, "sgd", "1", sortopiaDataType.NewSorterPoolSet(""),
            ["DistinctSorterHashes"], parameterSet.fromBindings([ParameterBinding.fromText(binding.KeyName, binding.ValueType, text)]), []).Id;
        Assert.Equal(Key(scope), Key(scope.ToLowerInvariant()));
        Assert.NotEqual(Key(scope), Key(scope == "Global" ? "Local" : "Global"));
        Assert.Throws<ArgumentException>(() => ParameterBinding.fromText(binding.KeyName, binding.ValueType, "true"));
        Assert.Throws<ArgumentException>(() => ParameterBinding.fromText(binding.KeyName, binding.ValueType, "false"));
    }
}
