/*
 * 檔案整體說明
 * 目的與定位：以既有的已發布中繼資料匯出驗證 CR-A-004 的第二批及 CR-A-006 的獨立新增候選。
 * 主要功能與流程：讀取線 C 明確指定的 goodshepherd20 完整快照，從原 phase 9 分層清單加入
 * 一個 account 字串欄與一個替代鍵，再交給正式 SchemaPlanner 重算。CR-A-008 以第二批後匯出只規劃一個已稽核選填欄。逐項比對新增與納入的集合，
 * 並注入既有案件查閱遺失或目標錯誤，確認驗收保護基線而且無法誤規劃重建 Lookup。
 * 使用邊界與維護：只有固定測試複本的組織 ID 可用。入口僅讀檔，SchemaFiles 在有界解析後釋放串流。
 * 快照及合成故障只存活於該測試，沒有 D365 連線、寫入、部署計畫檔或背景資源。輸出只列計畫摘要與雜湊。
 */
using System;
using System.IO;
using System.Linq;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>保護 C-032 所選既有案件 Lookup 的精確組織、欄位及索引範圍。</summary>
public sealed class G1AccountKeyOfflinePlanTests
{
    private readonly ITestOutputHelper output;

    /// <summary>將計畫證據寫到這一案例的測試輸出，避免建立可直接套用的計畫檔。</summary>
    public G1AccountKeyOfflinePlanTests(ITestOutputHelper output) => this.output = output;

    /// <summary>
    /// 用正式 planner 與既有 phase 9 匯出核對基線無漂移，並驗證差分恰好新增及納入核定的欄位與鍵。
    /// 缺少檔案、錯組織、重建既有 Lookup，或任何第二批以外的結構操作都會使案例失敗。
    /// </summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    public void CrA004_ObservedBaseline_PlansOnlyProductColumnAndLookupKey()
    {
        var (baseline, snapshot) = ReadObservedBaseline();
        var original = SchemaPlanner.Create(baseline, snapshot, DateTimeOffset.UnixEpoch);
        Assert.Empty(original.Operations);
        Assert.Empty(original.PendingKeys);

        var candidate = WithAccountChanges(baseline);
        var plan = SchemaPlanner.Create(candidate, snapshot, DateTimeOffset.UnixEpoch);
        SchemaPlanner.ValidatePlan(plan, candidate, snapshot);
        Assert.Empty(plan.PendingKeys);
        Assert.Collection(plan.Operations,
            operation => AssertOperation(operation, "CreateAttribute", "new_product"),
            operation => AssertOperation(operation, "CreateKey", "new_ak_tenantapplication"),
            operation => AssertOperation(operation, "IncludeAttribute", "new_product"),
            operation => AssertOperation(operation, "IncludeKey", "new_ak_tenantapplication"));
        output.WriteLine("Snapshot fingerprint: {0}", plan.Fingerprint);
        output.WriteLine("Definition SHA-256: {0}", plan.SchemaHash);
        output.WriteLine("Offline plan SHA-256: {0}", plan.Sha256);
        foreach (var operation in plan.Operations)
            output.WriteLine("{0} {1}.{2}", operation.Kind, operation.Entity, operation.Name);
    }

    /// <summary>
    /// CR-A-006 只在已發布的申請實體增加兩個選填時間欄。缺欄時驗證精確四項計畫操作，
    /// 並確認原基線不產生操作、沒有等待中的鍵，且候選不修改正式 schema 檔或要求連線。
    /// </summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    public void CrA006_ObservedBaseline_PlansOnlyOptionalApplicationTimestamps()
    {
        const string entityName = "new_tenantapplication";
        var (baseline, snapshot) = ReadObservedBaseline();
        var original = SchemaPlanner.Create(baseline, snapshot, DateTimeOffset.UnixEpoch);
        Assert.Empty(original.Operations);
        Assert.Empty(original.PendingKeys);

        var application = Assert.Single(baseline.Entities, entity => entity.LogicalName == entityName);
        var additions = new[]
        {
            Field("new_consenton", "同意時間"),
            Field("new_verifiedon", "最終審核時間")
        };
        var changed = application with { Fields = [.. application.Fields, .. additions] };
        var candidate = baseline with { Entities = baseline.Entities.Select(entity => entity == application ? changed : entity).ToArray() };
        var plan = SchemaPlanner.Create(candidate, snapshot, DateTimeOffset.UnixEpoch);
        SchemaPlanner.ValidatePlan(plan, candidate, snapshot);
        Assert.Empty(plan.PendingKeys);
        Assert.Collection(plan.Operations,
            operation => Assert.Equal(("CreateAttribute", entityName, "new_consenton"), (operation.Kind, operation.Entity, operation.Name)),
            operation => Assert.Equal(("CreateAttribute", entityName, "new_verifiedon"), (operation.Kind, operation.Entity, operation.Name)),
            operation => Assert.Equal(("IncludeAttribute", entityName, "new_consenton"), (operation.Kind, operation.Entity, operation.Name)),
            operation => Assert.Equal(("IncludeAttribute", entityName, "new_verifiedon"), (operation.Kind, operation.Entity, operation.Name)));
        output.WriteLine("Definition SHA-256: {0}", plan.SchemaHash);
        output.WriteLine("Offline plan SHA-256: {0}", plan.Sha256);

        static SchemaField Field(string name, string label) => new()
        {
            LogicalName = name, DisplayName = label, Type = "datetime", Phase = 9,
            Behavior = "UserLocal", Format = "DateAndTime", Required = false
        };
    }


    /// <summary>
    /// 以第一批已發布匯出驗第二批正式入口的三欄、付款實體及三鍵，並拒絕混入其他舊表。
    /// 同時核對 C-039 的整數上下限及取消、C-035 的必填啟用方式，避免金流對錯單位。
    /// </summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    public void SecondBatch_ObservedBaseline_OnlyPlansApprovedAdditions()
    {
        var (_, snapshot) = ReadObservedBaseline();
        var definition = SchemaFiles.LoadG1SecondBatch(DeploymentCli.FindRepositoryRoot());
        var intent = Assert.Single(definition.Entities, entity => entity.LogicalName == "new_paymentintent");
        Assert.True(intent.Audit);
        Assert.Equal("UserOwned", intent.OwnershipType);
        var amount = Assert.Single(intent.Fields, field => field.LogicalName == "new_amount");
        Assert.Equal<(string, int?, int?)>(("integer", 1, 2_000_000), (amount.Type, amount.Minimum, amount.Maximum));
        Assert.Equal("已取消", intent.Fields.Single(field => field.LogicalName == "new_intentstatus")
            .Options.Single(option => option.Value == 100000004).Label);
        Assert.True(intent.Fields.Single(field => field.LogicalName == "new_activationmode").Required);

        var plan = SchemaPlanner.Create(definition, snapshot, DateTimeOffset.UnixEpoch);
        Assert.Empty(plan.PendingKeys);
        G1SecondBatch.RequireApproved(plan);
        Assert.Throws<InvalidDataException>(() => G1SecondBatch.RequireApproved(plan with { OrganizationId = Guid.NewGuid() }));
        Assert.Throws<InvalidDataException>(() => G1SecondBatch.RequireApproved(plan with
        {
            Operations = [.. plan.Operations, new SchemaOperation("CreateLookup", "account", "new_applicationid", Guid.Empty)]
        }));
        Assert.Equal<string>(["new_ak_paymentintent_order", "new_ak_paymentintent_tenant", "new_ak_tenantapplication"],
            plan.Operations.Where(operation => operation.Kind == "CreateKey").Select(operation => operation.Name).Order());
        Assert.Equal<string>(["new_consenton", "new_product", "new_verifiedon"],
            plan.Operations.Where(operation => operation.Kind == "CreateAttribute" && operation.Entity != intent.LogicalName)
                .Select(operation => operation.Name).Order());
    }

    /// <summary>
    /// 以第二批已發布結果證明只新增試用階段欄，原意圖主鍵、兩個替代鍵和已啟用的並行控制全數保留。
    /// 注入錯組織或不屬本批的操作必須拒絕。本地檔案純值比較無連線、交易或可執行計畫輸出。
    /// </summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    public void CrA008_ObservedSecondBatch_OnlyPlansAuditedTrialStage()
    {
        var (baseDefinition, snapshot) = ReadObservedBaseline();
        var original = G1SecondBatch.Extend(baseDefinition);
        Assert.Empty(SchemaPlanner.Create(original, snapshot, DateTimeOffset.UnixEpoch).Operations);
        var candidate = G1SecondBatch.ExtendTrialStage(original);
        var entity = Assert.Single(candidate.Entities, item => item.LogicalName == G1SecondBatch.PaymentIntent);
        var field = Assert.Single(entity.Fields, item => item.LogicalName == G1SecondBatch.TrialStageField);
        Assert.True(entity.Audit);
        Assert.True(entity.OptimisticConcurrency);
        Assert.False(field.Required);
        Assert.Equal("choice", field.Type);
        Assert.Equal(new SchemaOption[]
        {
            new(100000000, "尚未提交"), new(100000001, "綁卡提交已保留"),
            new(100000002, "綁卡已確認"), new(100000003, "原訂單提交已保留")
        }, field.Options);
        var plan = SchemaPlanner.Create(candidate, snapshot, DateTimeOffset.UnixEpoch);
        G1SecondBatch.RequireTrialStageAdditions(plan);
        SchemaPlanner.ValidatePlan(plan, candidate, snapshot);
        Assert.Collection(plan.Operations,
            item => Assert.Equal(("CreateAttribute", entity.LogicalName, field.LogicalName), (item.Kind, item.Entity, item.Name)),
            item => Assert.Equal(("IncludeAttribute", entity.LogicalName, field.LogicalName), (item.Kind, item.Entity, item.Name)));
        Assert.Throws<InvalidDataException>(() => G1SecondBatch.RequireTrialStageAdditions(plan with { OrganizationId = Guid.NewGuid() }));
        Assert.Throws<InvalidDataException>(() => G1SecondBatch.RequireTrialStageAdditions(plan with
        {
            Operations = [.. plan.Operations, new SchemaOperation("AddOptionValue", entity.LogicalName, field.LogicalName, Guid.NewGuid())]
        }));
        output.WriteLine("CR-A-008 candidate: {0}; snapshot: {1}; offline plan: {2}", plan.SchemaHash, plan.Fingerprint, plan.Sha256);
    }

    /// <summary>在同一個已核准組織的匯出副本只破壞案件查閱目標或移除該欄，驗證候選拒絕基線不符。</summary>
    /// <param name="removeLookup">為真時移除既有欄，為假時保留欄位並替換其目標。</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Category", "LiveGS2")]
    public void CrA004_MissingOrChangedLookup_RefusesCandidate(bool removeLookup)
    {
        var (baseline, snapshot) = ReadObservedBaseline();
        var account = snapshot.Entities.Single(entity => entity.LogicalName == "account");
        var fields = removeLookup
            ? account.Fields.Where(field => field.LogicalName != "new_applicationid").ToArray()
            : account.Fields.Select(field => field.LogicalName == "new_applicationid"
                ? field with { Targets = ["contact"] }
                : field).ToArray();
        var changed = snapshot with
        {
            Entities = snapshot.Entities.Select(entity => entity == account ? account with { Fields = fields } : entity).ToArray()
        };
        Assert.Throws<InvalidDataException>(() => RequireExistingLookup(baseline, changed));
    }

    /// <summary>只接受操作端指定的本機已發布中繼資料證據，並對到核定複本確切 ID 與原 Lookup 契約。</summary>
    private static (SchemaDefinition Baseline, SchemaSnapshot Snapshot) ReadObservedBaseline()
    {
        var path = Environment.GetEnvironmentVariable("GS2_D365_EXPORT_AFTER");
        Assert.False(string.IsNullOrWhiteSpace(path), "GS2_D365_EXPORT_AFTER must identify the observed phase 9 export.");
        var snapshot = SchemaFiles.ReadBeforeSnapshot(path!);
        Assert.Equal("goodshepherd20", snapshot.Organization);
        Assert.Equal(Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916"), snapshot.OrganizationId);
        var baseline = SchemaFiles.LoadForOrganization(DeploymentCli.FindRepositoryRoot(), "goodshepherd20");
        Assert.Equal(9, baseline.ActivePhase);
        RequireExistingLookup(baseline, snapshot);
        return (baseline, snapshot);
    }

    /// <summary>既有查閱必須先存在且與第一批相符，避免新增規劃器將缺欄自動列成重建操作。</summary>
    private static void RequireExistingLookup(SchemaDefinition baseline, SchemaSnapshot snapshot)
    {
        var expected = baseline.Entities.Single(entity => entity.LogicalName == "account")
            .Fields.Single(field => field.LogicalName == "new_applicationid");
        var actual = snapshot.Entities.Single(entity => entity.LogicalName == "account")
            .Fields.SingleOrDefault(field => field.LogicalName == expected.LogicalName);
        if (actual is null || expected.Type != "lookup" || expected.Target != "new_tenantapplication" ||
            !SchemaPlanner.Matches(expected, actual, requireAudit: false))
            throw new InvalidDataException("CR-A-004 requires the unchanged, published account application lookup.");
    }

    /// <summary>組裝核定的 CR-A-004 差分。既有 account 不以必填變更約束歷史列，適用的新列由線 A 寫入固定產品。</summary>
    private static SchemaDefinition WithAccountChanges(SchemaDefinition baseline)
    {
        var account = baseline.Entities.Single(entity => entity.LogicalName == "account");
        var changed = account with
        {
            Fields = [.. account.Fields, new SchemaField
            {
                LogicalName = "new_product", DisplayName = "產品", Type = "string", MaxLength = 64, Phase = 9
            }],
            Keys = [.. account.Keys, new SchemaKey
            {
                LogicalName = "new_ak_tenantapplication", Attributes = ["new_applicationid"]
            }]
        };
        return baseline with { Entities = baseline.Entities.Select(entity => entity == account ? changed : entity).ToArray() };
    }

    /// <summary>以正式操作種類、表及欄位／索引身份斷言，不依顯示名稱或計畫總筆數推論範圍。</summary>
    private static void AssertOperation(SchemaOperation operation, string kind, string name)
    {
        Assert.Equal((kind, "account", name), (operation.Kind, operation.Entity, operation.Name));
    }
}
