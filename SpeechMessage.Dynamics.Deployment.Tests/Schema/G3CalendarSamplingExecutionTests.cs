/*
檔案整體說明
目的與定位：用封存 DateOnly 原件和合成 SDK 驗證 phase 11 行事曆兩步收據的完整接合。
主要流程：複製釘選原件，再於獨占測試目錄模擬兩個正式 Create 回應。兩次在 SDK 已回應後取消，
第二次及第三次執行要靠前次收據重播。改動已完成的欄快照時必須拒絕，不追加任何 SDK 操作。
使用邊界與維護：只接受明確提供的本機封存和參照。每案借用合成同步 transport，統計確定歸還，
結束精確刪除該案獨占目錄，不開啟 D365、處理業務資料、發表或留下跨測試資源。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Flow = SpeechMessage.Dynamics.Deployment.Schema.G3SamplingContinuation;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>驗證正式回應先於取消持久化、已完成步驟永不重發、修改後續讀回會拒絕。</summary>
public sealed class G3CalendarSamplingExecutionTests
{
    private const string ArchiveVariable = "GS2_G3_OBSERVED_COLUMN_ARCHIVE";
    private const string ChoiceVariable = "GS2_G3_CHOICE_WIRE_REFERENCE";
    private static readonly string[] TableSend = ["CreateEntity"];
    private static readonly string[] BothSends = ["CreateEntity", "CreateAttribute"];

    /// <summary>路由在開啟連線前拒絕異組織、未知摘要、缺計畫，以及一般 phase 11 Apply。</summary>
    [Theory]
    [InlineData("association", "plan", "11-calendar-sampling", null)]
    [InlineData("goodshepherd20", "apply", "11-calendar-sampling", "wrong")]
    [InlineData("goodshepherd20", "apply", "11-calendar-continuation", null)]
    [InlineData("goodshepherd20", "apply", "11", null)]
    public void Rejects_Unapproved_Calendar_Routes(string organization, string command, string phase, string? digest)
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var target = catalog.GetTest(organization);
        string[] args = [command, "--org", organization, "--phase", phase];
        if (digest is not null) args = [.. args, "--plan-sha256", digest];
        var connector = new ForbiddenConnector();
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var result = SchemaDeploymentCli.Run(args, target, catalog, connector, output, _ => throw new InvalidOperationException(),
            artifactRoot: null, writeLockTimeout: null, cancellationToken: default);
        Assert.Equal(2, result);
        Assert.Equal(0, connector.OpenCount);
    }

    /// <summary>未經批准的配對不能借連線；若路由錯誤，以固定計數揭露。</summary>
    private sealed class ForbiddenConnector : IOrganizationConnector
    {
        /// <summary>僅保留本次測試的同步計數，未建立可持有資源的服務。</summary>
        internal int OpenCount { get; private set; }

        /// <summary>連線是故障注入，任何呼叫都立即停止。</summary>
        public OrganizationLease Connect(string organization)
        {
            OpenCount++;
            throw new InvalidOperationException("The rejected route opened a connector.");
        }
    }

    /// <summary>只在兩份本機封存皆明確指定時執行建表和建欄的完整合成續作。</summary>
    [CalendarReplayFact]
    public void Resumes_The_Same_Table_And_Column_Without_Resending()
    {
        var repository = DeploymentCli.FindRepositoryRoot();
        var source = Environment.GetEnvironmentVariable(ArchiveVariable)!;
        var root = Directory.CreateTempSubdirectory("gs2-calendar-sample-");
        try
        {
            var archive = Directory.CreateDirectory(Path.Combine(root.FullName, G3SamplingRecovery.SourceDirectory));
            var recovery = Directory.CreateDirectory(Path.Combine(archive.FullName, G3SamplingRecovery.ReceiptDirectory));
            foreach (var file in Directory.EnumerateFiles(source))
                File.Copy(file, Path.Combine(archive.FullName, Path.GetFileName(file)));
            foreach (var file in Directory.EnumerateFiles(Path.Combine(source, G3SamplingRecovery.ReceiptDirectory)))
                File.Copy(file, Path.Combine(recovery.FullName, Path.GetFileName(file)));
            using var reader = File.OpenRead(Path.Combine(recovery.FullName, "column-ui.json"));
            var beforeUi = JsonSerializer.Deserialize<UiViewScope>(reader, SchemaFiles.Json)!;
            var prior = G3CalendarSamplingExecution.ReadApproval(repository, root.FullName, default);
            var before = prior.Evidence.Observed;
            var entityId = Guid.NewGuid();
            var primary = Guid.NewGuid();
            var fieldId = Guid.NewGuid();
            var derivedId = Guid.NewGuid();
            var tableSource = G3CalendarTableObservationTests.BuildAfter(before.Working, prior.Entity, entityId, primary);
            var columnSource = G3EightChoiceColumnObservationTests.BuildAfter(tableSource, prior.Entity, fieldId, derivedId);
            var sources = new Flow.Readback[] { before, new(tableSource, tableSource), new(columnSource, columnSource) };
            var native = new UiViewState(Guid.NewGuid(), "savedquery", "new_calendarevent", "原生測試檢視", 0, false, 0, false, "", "", "native-hash");
            var tableUi = beforeUi with { Published = [.. beforeUi.Published, native], Unpublished = [.. beforeUi.Unpublished, native] };
            var ui = new[] { beforeUi, tableUi, tableUi };
            var catalog = OrganizationCatalog.LoadDefault();
            var org = Path.Combine(root.FullName, "artifacts", "goodshepherd20");
            var transcript = Path.Combine(root.FullName, G3CalendarSamplingExecution.TranscriptDirectory);
            var sends = new List<string>();
            var stage = 0;
            var opens = 0;
            var closes = 0;
            using var afterTable = new CancellationTokenSource();
            using var afterColumn = new CancellationTokenSource();

            Assert.Throws<OperationCanceledException>(() => Run(afterTable));
            Assert.Equal(TableSend, sends);
            Assert.True(File.Exists(Path.Combine(transcript, "table-response.json")));
            Assert.False(File.Exists(Path.Combine(transcript, "table-checkpoint.json")));
            Assert.Throws<OperationCanceledException>(() => Run(afterColumn));
            Assert.Equal(BothSends, sends);
            Assert.True(File.Exists(Path.Combine(transcript, "table-checkpoint.json")));
            Assert.True(File.Exists(Path.Combine(transcript, "column-response.json")));
            Assert.False(File.Exists(Path.Combine(transcript, "column-checkpoint.json")));

            var completed = Run(null);
            Assert.Equal(entityId, completed.EntityId);
            Assert.Equal(primary, completed.PrimaryAttributeId);
            Assert.Equal(fieldId, completed.AttributeId);
            Assert.Equal(derivedId, completed.DerivedAttributeId);
            Assert.Equal(366, completed.RemainingPlan.Operations.Count);
            Assert.Equal(completed.CheckpointSha256, Run(null).CheckpointSha256);
            var replay = G3CalendarSamplingExecution.ReplayCompleted(repository, root.FullName, catalog,
                _ => new G3SamplingExecution.Transport(_ => sources[stage], (_, _, _) => throw new InvalidOperationException(),
                    () => { }, captureUi: _ => ui[stage]), default);
            Assert.Equal(completed.CheckpointSha256, replay.CheckpointSha256);
            Assert.Equal(completed.ChoiceReference, replay.ChoiceReference);
            Assert.Equal(BothSends, sends);
            Assert.Equal(4, opens);
            Assert.Equal(opens, closes);

            // 已完整回執後，任一來源遭替換仍使用新讀回拒絕，不發送第二次。
            sources[2] = sources[2] with { Working = sources[1].Working };
            Assert.Throws<InvalidDataException>(() => Run(null));
            Assert.Equal(2, sends.Count);
            Assert.Equal(opens, closes);
            var finalOpenCount = opens;
            File.Move(Path.Combine(transcript, "column-response.json"), Path.Combine(root.FullName, "removed-test-response.json"));
            Assert.Throws<InvalidDataException>(() => Run(null));
            Assert.Equal(finalOpenCount, opens);
            Assert.Equal(2, sends.Count);

            G3CalendarSamplingExecution.Completed Run(CancellationTokenSource? stop) =>
                G3CalendarSamplingExecution.Run(repository, org, root.FullName, TimeSpan.FromSeconds(1), catalog, _ =>
                {
                    opens++;
                    return new G3SamplingExecution.Transport(_ => sources[stage], (request, parent, _) =>
                    {
                        sends.Add(request.RequestName);
                        stage++;
                        stop?.Cancel();
                        if (request is CreateEntityRequest create)
                        {
                            Assert.Null(parent);
                            Assert.Equal("new_calendarevent", create.Entity.SchemaName);
                            Assert.Equal("new_name", create.PrimaryAttribute.SchemaName);
                            return new CreateEntityResponse { Results = new ParameterCollection { { "EntityId", entityId }, { "AttributeId", primary } } };
                        }
                        var column = Assert.IsType<CreateAttributeRequest>(request);
                        Assert.Equal(entityId, parent);
                        Assert.Equal("new_eventtype", column.Attribute.SchemaName);
                        Assert.Equal(8, Assert.IsType<PicklistAttributeMetadata>(column.Attribute).OptionSet.Options.Count);
                        return new CreateAttributeResponse { Results = new ParameterCollection { { "AttributeId", fieldId } } };
                    }, () => closes++, captureUi: _ => ui[stage]);
                }, stop?.Token ?? default);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>封存及參照只能由同輪離線守門明確設定，不會尋找現場 SDK 或替代來源。</summary>
    public sealed class CalendarReplayFactAttribute : FactAttribute
    {
        /// <summary>已提供固定位元組來源時才重播兩份大原件，缺原件會留下明確跳過原因。</summary>
        public CalendarReplayFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ArchiveVariable)) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ChoiceVariable)))
                Skip = "Pinned G3 original receipt and isolated eight-option wire evidence are required.";
        }
    }
}
