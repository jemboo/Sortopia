using System.Text.Json.Nodes;
using MessagePack;
using Sortopia.Core.Serialization;
using Sortopia.Runs;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.Workspaces.Persistence.Tests;

public sealed class LinkedRunSchemaTests
{
    [Fact]
    public void Legacy_run_without_link_metadata_remains_byte_identical_when_saving_other_workspace_changes()
    {
        var temporary = Directory.CreateTempSubdirectory("Sortopia-legacy-run-");
        try
        {
            var root = Path.Combine(temporary.FullName, "Workspace");
            var token = TestContext.Current.CancellationToken;
            var saved = WorkspaceFileStore.CreateDocument(root, WorkspacePersistenceTests.Sample(), token).Workspace;
            var entry = Assert.Single(new WorkspaceDocumentIndex(saved.CreateEditDocument()).Runs);
            var path = Path.Combine(root, entry.RelativePath);
            var json = JsonNode.Parse(MessagePackSerializer.ConvertToJson(File.ReadAllBytes(path), MessagePackSetup.options, token))!.AsObject();
            json["schemaVersion"] = 18;
            Assert.True(json.Remove("linkedParameterKeys"));
            var legacy = MessagePackSerializer.ConvertFromJson(json.ToJsonString(), MessagePackSetup.options, token);
            File.WriteAllBytes(path, legacy);
            saved = WorkspaceFileStore.LoadWorkspace(root);
            var run = saved.ResolveRun(entry.Document.id).Run;
            Assert.Empty(run.LinkedParameterKeys);
            Assert.Equal(2, RunParameterSets.resultCount(run, RunParameterSets.create(run)));
            var edited = saved.CreateEditDocument();
            edited.Definition.workspaceName = "Renamed workspace";
            WorkspaceFileStore.SaveDocument(edited, saved, token);
            Assert.Equal(legacy, File.ReadAllBytes(path));
        }
        finally { temporary.Delete(recursive: true); }
    }
}
