/*
檔案整體說明

目的與定位：本檔以離線合成資料保護 goodshepherd20 合批中差勤與試用工作的局部選項擴充及原單付款、工作欄與恢復事件查閱稽核，驗證來源身分、逐值讀回與續跑範圍。
主要流程：沿用合批測試的方案與發行者投影，建立既有表及選項欄，再交由正式規劃器重算，使用合成 SDK 屬性核對繁中標籤。
故障注入與判定：模擬局部成功、缺既有值、未知選項、稽核關閉、全域選項、來源或標籤遭替換，要求越界計畫被拒絕，未取證的數值不能列為已發布。
隔離與生命週期：每案獨占合成識別、集合與 SDK 純物件，方法返回後即釋放參照，不建立連線、檔案或背景工作。結果只證明離線契約。
*/
using System;
using System.IO;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>用兩個來源與同欄多值模擬合批，確認未經 SDK 證實的標籤不能成為完成證據。</summary>
public sealed class SchemaChangeOrderBatchChoiceTests
{
    /// <summary>逐值驗證合批來源與欄位身分，模擬只發布第一個新增值，確認離線保留未驗證狀態、重試只補缺項。</summary>
    [Fact]
    public void Batch_preserves_each_value_and_replans_only_missing_options()
    {
        var leave = Source(true);
        var jobs = Source(false);
        SchemaDefinition[] sources = [leave, jobs];
        var catalog = OrganizationCatalog.LoadDefault();
        var complete = SchemaChangeOrderBatchTests.Published(sources, SchemaChangeOrderBatchTests.Snapshot(sources, true), "Active");
        var before = complete with { Entities = [Subset(complete.Entities[0], 3), Subset(complete.Entities[1], 5)] };
        var plan = SchemaChangeOrderBatch.Create(sources, before, DateTimeOffset.UnixEpoch, catalog);
        Assert.Equal(8, plan.Operations.Count);
        Assert.All(plan.Operations, operation =>
        {
            Assert.Equal("AddOptionValue", operation.Kind);
            var source = operation.Entity == "new_leaveoutbox" ? leave : jobs;
            Assert.Equal(source.ChangeOrderId, operation.ChangeOrderId);
            Assert.Contains(new SchemaOption(operation.OptionValue!.Value, operation.OptionLabel!), source.Entities.Single().Fields.Single().Options);
        });
        var partial = before with { Entities = [Subset(complete.Entities[0], 4), before.Entities[1]] };
        var offline = SchemaChangeOrderBatch.CreateReadback(plan, sources, before, partial, DateTimeOffset.UnixEpoch, catalog);
        Assert.Equal(100000003, Assert.Single(offline.Items, item => item.Status == "UnverifiedLabel").OptionValue);
        Assert.Equal(7, offline.Items.Count(item => item.Status == "Missing"));
        Assert.Equal(7, SchemaChangeOrderBatch.Create(sources, partial, DateTimeOffset.UnixEpoch, catalog).Operations.Count);
        var verified = SchemaChangeOrderBatch.CreateReadback(plan, sources, before, complete, DateTimeOffset.UnixEpoch, catalog,
            verifiedChoices: complete.Entities.Select(table => table.Fields.Single().Id).ToHashSet());
        Assert.All(verified.Items, item =>
        {
            Assert.Equal("Published", item.Status);
            Assert.NotNull(item.PublishedMetadataId);
            Assert.NotNull(item.OptionLabel);
        });
        Assert.Equal(8, verified.Items.Select(item => (item.ChangeOrderId, item.OptionValue)).Distinct().Count());
        Assert.Empty(SchemaChangeOrderBatch.Create(sources, complete, DateTimeOffset.UnixEpoch, catalog).Operations);
    }

    /// <summary>分別移除原值、加入未知值、重複值及關閉局部或稽核政策，連同錯誤來源和標籤都須在產生操作前停止。</summary>
    [Fact]
    public void Batch_refuses_unauthorized_or_drifted_contracts()
    {
        var source = Source(true);
        var catalog = OrganizationCatalog.LoadDefault();
        var snapshot = SchemaChangeOrderBatchTests.Published([source], SchemaChangeOrderBatchTests.Snapshot([source], true), "Active");
        var table = Subset(snapshot.Entities.Single(), 3);
        var column = table.Fields.Single();
        var baseline = snapshot with { Entities = [table] };
        foreach (var drift in new[]
        {
            column with { Options = [100000001, 100000002] },
            column with { Options = [.. column.Options, 100000006] },
            column with { Options = [.. column.Options, 100000000] },
            column with { Audit = false }, column with { ChoiceIsGlobal = true }, column with { ChoiceIsGlobal = null }
        })
            Assert.Throws<InvalidDataException>(() => SchemaChangeOrderBatch.Create([source],
                baseline with { Entities = [table with { Fields = [drift] }] }, DateTimeOffset.UnixEpoch, catalog));
        Assert.Throws<InvalidDataException>(() => SchemaChangeOrderBatch.Create([source with { ChangeOrderId = "CR-B-016" }],
            baseline, DateTimeOffset.UnixEpoch, catalog));
        var entity = source.Entities.Single();
        var field = entity.Fields.Single();
        var changed = field with { Options = [.. field.Options.Take(5), new SchemaOption(100000005, "改名")] };
        Assert.Throws<InvalidDataException>(() => SchemaChangeOrderBatch.Create([source with
            { Entities = [entity with { Fields = [changed] }] }], baseline, DateTimeOffset.UnixEpoch, catalog));
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(source, baseline, DateTimeOffset.UnixEpoch, catalog));
    }

    /// <summary>合成兩組 SDK 選項對應的 1028 標籤，對既有值與新增值分別注入文字漂移，均須拒絕。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sdk_rejects_changed_original_and_new_labels(bool leave)
    {
        var source = Source(leave);
        var field = source.Entities.Single().Fields.Single();
        var snapshot = SchemaChangeOrderBatchTests.Published([source], SchemaChangeOrderBatchTests.Snapshot([source], true), "Active");
        var column = snapshot.Entities.Single().Fields.Single();
        var attribute = new PicklistAttributeMetadata
        {
            MetadataId = column.Id, LogicalName = field.LogicalName, IsAuditEnabled = new BooleanManagedProperty(true),
            OptionSet = new OptionSetMetadata { IsGlobal = false }
        };
        foreach (var option in field.Options)
            attribute.OptionSet.Options.Add(new OptionMetadata(new Label(option.Label, 1028), option.Value));
        BatchChoiceExpansion.RequireLabels(field, column, attribute);
        foreach (var index in new[] { 0, field.Options.Count - 1 })
        {
            var option = attribute.OptionSet.Options[index];
            option.Label = new Label("錯誤", 1028);
            Assert.Throws<InvalidDataException>(() => BatchChoiceExpansion.RequireLabels(field, column, attribute));
            option.Label = new Label(field.Options[index].Label, 1028);
        }
    }

    /// <summary>
    /// 以試用占用的合成清冊核實原入帳只能關聯一次。移除稽核、改必填、改目標或改鍵均須在借用 SDK 前被拒。
    /// </summary>
    [Fact]
    public void Restore_event_requires_optional_audited_lookup_and_single_event_key()
    {
        var source = Source(false) with { ChangeOrderId = "CR-A-022" };
        var field = new SchemaField
        {
            LogicalName = "new_restoreeventid", DisplayName = "恢復入帳事件", Phase = 12,
            Type = "lookup", Target = "new_gs2billingeventoutbox", CascadeMerge = "NoCascade", RequiresAudit = true
        };
        var key = new SchemaKey { LogicalName = "new_ak_trialclaim_restoreevent", Attributes = [field.LogicalName] };
        var entity = source.Entities.Single() with { LogicalName = "new_gs2trialclaim", Fields = [field], Keys = [key] };
        void Validate(SchemaEntity candidate) => SchemaFiles.Validate(source with { Entities = [candidate] });
        Validate(entity);
        Assert.Throws<InvalidDataException>(() => Validate(entity with { Fields = [field with { RequiresAudit = false }] }));
        Assert.Throws<InvalidDataException>(() => Validate(entity with { Fields = [field with { Required = true }] }));
        Assert.Throws<InvalidDataException>(() => Validate(entity with { Fields = [field with { Target = "account" }] }));
        Assert.Throws<InvalidDataException>(() => Validate(entity with { Keys = [] }));
    }

    /// <summary>逐欄確認原單付款及試用工作擴充只准核定形狀。移除稽核或改為必填均須於產生計畫前停止。</summary>
    [Theory]
    [InlineData("CR-A-020", "new_paymentintent", "new_originalpaymentprofileid", 36)]
    [InlineData("CR-A-020", "new_paymentintent", "new_trialgeneration", 19)]
    [InlineData("CR-A-021", "new_gs2trialjob", "new_fence", 19)]
    [InlineData("CR-A-021", "new_gs2trialjob", "new_leaseexpireson", 0)]
    public void Trial_extensions_require_audited_optional_fields(string sourceId, string table, string name, int length)
    {
        var field = new SchemaField
        {
            LogicalName = name, DisplayName = "試用欄", Type = length == 0 ? "datetime" : "string",
            MaxLength = length, RequiresAudit = true, Phase = 12
        };
        if (length == 0) field = field with { Behavior = "UserLocal", Format = "DateAndTime" };
        var source = Source(false) with { ChangeOrderId = sourceId };
        var entity = source.Entities.Single() with { LogicalName = table };
        SchemaDefinition Candidate(SchemaField candidate) => source with { Entities = [entity with { Fields = [candidate] }] };
        SchemaFiles.Validate(Candidate(field));
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(Candidate(field with { RequiresAudit = false })));
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(Candidate(field with { Required = true })));
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(Candidate(field with { MaxLength = 99 })));
    }

    /// <summary>只截取指定數目的原選項，保留同一實體及欄位正式識別以模擬中斷後的局部成功。</summary>
    private static SchemaEntityState Subset(SchemaEntityState table, int count)
    {
        var field = table.Fields.Single();
        return table with { Fields = [field with { Options = field.Options.Take(count).ToArray() }] };
    }

    /// <summary>依兩張原單各自組出最小既有欄契約，測試期望獨立於產品白名單。</summary>
    private static SchemaDefinition Source(bool leave)
    {
        string[] labels = leave ? ["申請送出", "審核決定", "停班調整", "封鎖日", "行事曆", "通知"]
            : ["D1", "D5", "D8", "D11", "D12", "試用到期", "原單維護對帳", "保留期清理", "宮格換版", "啟動定期扣款"];
        var field = new SchemaField
        {
            LogicalName = leave ? "new_eventkind" : "new_jobkind", DisplayName = "種類", Required = true,
            Type = "choice", Phase = leave ? 11 : 12, RequiresAudit = true,
            Options = labels.Select((label, index) => new SchemaOption(100000000 + index, label)).ToArray()
        };
        return new SchemaDefinition
        {
            SchemaVersion = 1, ActivePhase = field.Phase, PhaseScope = SchemaAddOnlyScope.Option,
            Solution = "SpeechMessageCore", Publisher = "SpeechMessagePublisher", Prefix = "new",
            Organization = "goodshepherd20", OrganizationId = SchemaChangeOrderBatch.TestOrganizationId,
            ChangeOrderId = leave ? "CR-A-016" : "CR-A-021", WorkPackage = leave ? "G3-4" : "G4-2",
            Entities = [new SchemaEntity
            {
                LogicalName = leave ? "new_leaveoutbox" : "new_gs2trialjob", DisplayName = "既有表",
                Audit = true, OwnershipType = "UserOwned", Fields = [field]
            }]
        };
    }
}
