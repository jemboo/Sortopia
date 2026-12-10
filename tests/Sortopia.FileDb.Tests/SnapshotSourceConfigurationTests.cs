using Sortopia.Core.Serialization;
using Sortopia.Runs;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed class SnapshotSourceConfigurationTests
{
    [Fact]
    public void Existing_source_configurations_without_source_data_keep_query_selection()
    {
        var project = Guid.NewGuid();
        var original = new { dataType = new { kind = "SorterPoolSet", value = "" }, sourceProjectId = project, queryParameterKeys = new[] { "GenerationCurrent" } };
        var bytes = MessagePackSetup.serialize(original);
        var output = SetupDataTypeConfigDto.toDomain(MessagePackSetup.deserialize<setupDataTypeConfigDto>(bytes));
        var source = SetupSourceConfigDto.toDomain(MessagePackSetup.deserialize<setupSourceConfigDto>(bytes));
        Assert.Null(output.SourceData);
        Assert.Null(source.SourceData);
        Assert.Equal(project, output.SourceProjectId);
        Assert.Equal(new[] { "GenerationCurrent" }, output.QueryParameterKeys);
    }

    [Fact]
    public void Exact_source_roundtrip_keeps_identity_and_isolates_editable_dtos()
    {
        var identity = new sourceDataIdentity(Guid.NewGuid(), Guid.NewGuid(), true);
        var source = new setupSourceConfig(sortopiaDataType.NewSortableTests(""), Guid.NewGuid(), new(identity));
        var dto = SetupSourceConfigDto.fromDomain(source);
        var restored = SetupSourceConfigDto.toDomain(MessagePackSetup.deserialize<setupSourceConfigDto>(MessagePackSetup.serialize(dto)));
        Assert.Equal(source, restored);
        dto.sourceData.DataId = Guid.NewGuid();
        Assert.NotEqual(dto.sourceData.DataId, source.SourceData.Value.DataId);
        var next = SetupSourceConfigDto.toDomain(dto);
        dto.sourceData.QueryId = Guid.NewGuid();
        Assert.NotEqual(dto.sourceData.QueryId, next.SourceData.Value.QueryId);
    }
}
