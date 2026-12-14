/*
 * 檔案整體說明
 *
 * 目的與定位：本檔把真SchemaDeploymentEngine／SchemaMetadata／SchemaPlanner接到嚴格合成SDK資料庫，驗完整新增與重讀流程。
 * 主要契約：每次寫入前before snapshot必須完整flush且檔案已關閉；只新增metadata，不Update/Delete既有資料，原account ID保持不變。
 * AddOptionValue只接受第四正式值及核定label，供新測試驗兩次冪等及既有label不變。
 * 具體斷言：四key、四日期及兩加密欄的SDK參數精確；定向publish一次，第二輪重新plan/apply完全零寫入且元件齊全。
 * 查閱欄依清冊分辨必填與選填，模擬新表及既有表新增選填Lookup、發布稽核遺失、選項RequiredLevel漂移與錯單，驗證補開只作用於本輪有原始CreateLookup證據的欄位。
 * 變更單新欄位稽核補開重驗原始建立計畫與歷史欄位身分，涵蓋Lookup及String等SDK型別，注入錯誤來源和ID，檢查UpdateAttribute只含欄位身份與IsAuditEnabled。
 * 另以核定的 G4/G5 檢視清冊驗 G2/G3/G4 唯讀重驗範圍與寫入隔離。
 * 故障注入：plan竄改、舊證據同名、SDK原故障與未發布結構差異；失敗不覆寫before、不還原checkpoint、不刪既有元件。
 * 生命週期：Fixture擁有唯一Guid暫存目錄與合成Store；產品借用SDK，所有stream關閉後fixture才刪目錄。沒有真連線、credential或LINE。
 * Store以SDK實際請求建立下一次metadata回應，不從planner複製預期結果；SDK readonly屬性只在測試回應建構時設定。
 * 無UI元件的Store仍精確驗systemform／savedquery欄位、實體In範圍及有界頁面；真正UI寫入／pending由UiService提供。
 * 表單FetchXML僅在Store邊界還原供既有EmptyUi斷言核對，再依原始查詢包裝alias空頁；
 * 不放寬欄位、範圍、排序或分頁，其他QueryExpression與metadata白名單保持原契約。
 * 完整單表讀取以DataContract往返深複製，保留實際新增欄／鍵及雙端關聯；缺省空關聯／權限集合明列為空，
 * 避免用缺少RetrieveEntity或不完整替身遮蔽發布護欄。所有候選僅屬本案，不持有外部資源。
 * 共用變更單另驗新表和雙端查閱的增量、索引 Pending、重算計畫及以已發布欄位核對同輪新增欄位稽核，拒絕跨單及回讀失敗。
 * 部分失敗後用原始計畫另開唯讀驗證，要求新回執逐項區分缺失和已發布，確認零額外寫入與發布。
 * 維護要求：新operation要擴充真SDK參數及往返斷言，未知message一律拒絕；本離線整合不是P1-12實機部署或索引唯一性證據。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.ServiceModel;
using System.Linq;
using DataContractSerializer = System.Runtime.Serialization.DataContractSerializer;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Ui;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests;

/// <summary>真引擎與真metadata投影對嚴格合成SDK往返，驗實際建立參數、backup先flush、兩次apply與漂移；不連D365。</summary>
public sealed class SchemaEngineTests
{
    /// <summary>後續檢視根只可在先前階段唯讀驗證保留。用真清冊核對每個根，注入未知根及寫入模式都必須拒絕。</summary>
    [Fact]
    public void EarlierPublishedVerify_RetainsOnlyLaterReviewedViewRoots()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var fourth = SchemaFiles.LoadG4PlatformPhase(root, "goodshepherd20");
        var fifth = SchemaFiles.LoadG5ProductPhase(root);
        foreach (var view in fourth.Views.Concat(fifth.Views))
        {
            Assert.True(UiViewDeployment.IsLaterPublishedRoot(G2ProductPhase.Option, view.Entity, true));
            Assert.True(UiViewDeployment.IsLaterPublishedRoot(G3ProductPhase.Option, view.Entity, true, standaloneVerify: true));
            Assert.False(UiViewDeployment.IsLaterPublishedRoot(G3ProductPhase.Option, view.Entity, false, standaloneVerify: true));
            Assert.False(UiViewDeployment.IsLaterPublishedRoot(G3ProductPhase.Option, view.Entity, true));
            Assert.Equal(fifth.Views.Contains(view), UiViewDeployment.IsLaterPublishedRoot(fourth.PhaseScope, view.Entity, true));
            Assert.False(UiViewDeployment.IsLaterPublishedRoot(G2ProductPhase.Option, view.Entity, false));
            Assert.False(UiViewDeployment.IsLaterPublishedRoot(fourth.PhaseScope, view.Entity, false));
        }
        Assert.False(UiViewDeployment.IsLaterPublishedRoot(G3ProductPhase.Option, "new_unapproved", true, standaloneVerify: true));
        Assert.False(UiViewDeployment.IsLaterPublishedRoot(fourth.PhaseScope, "new_unapproved", true));
    }

    /// <summary>重現實機新表以根包含子元件而省略顯式欄／key列；第一次必須完整驗收且第二次零SDK寫入，既有表仍逐欄加入。</summary>
    [Fact]
    public void Apply_ServerIncludesChildrenThroughRoot_TwoRunsRemainCompleteAndIdempotent()
    {
        using var fixture = new Fixture();fixture.Service.IncludeChildrenThroughRoot = true;
        Assert.Empty(fixture.Engine.Apply(fixture.Engine.Plan(fixture.Definition, default), fixture.Definition, default).Operations);
        var snapshot = SchemaMetadata.Read(fixture.Service, default);
        var target = snapshot.Entities.Single(entity => entity.LogicalName == "new_localizedtext");
        Assert.DoesNotContain(snapshot.Components, component => target.Fields.Any(field => field.Id == component.ObjectId) || target.Keys.Any(key => key.Id == component.ObjectId));
        Assert.Equal(4, snapshot.Components.Count(component => component.Type == 1 && component.RootBehavior == 0));
        var writes = fixture.Service.WriteCount;
        var second = new SchemaDeploymentEngine(fixture.Service, Path.Combine(fixture.Directory, "second"), new Clock());
        Assert.Empty(second.Apply(second.Plan(fixture.Definition, default), fixture.Definition, default).Operations);
        Assert.Equal(writes, fixture.Service.WriteCount);
    }

    /// <summary>首次只新增、確認全部元件與明確日期/安全；第二次重新plan/apply零SDK寫入，原表metadata ID不得改變。</summary>
    [Fact]
    public void Apply_Twice_IsAdditiveIdempotentAndKeepsBaseIdentity()
    {
        using var fixture = new Fixture();
        var accountId = fixture.Service.Entities[0].MetadataId;
        var initial = fixture.Engine.Plan(fixture.Definition, default);
        Assert.Equal(0, fixture.Service.WriteCount);
        var after = fixture.Engine.Apply(initial, fixture.Definition, default);
        Assert.Empty(after.Operations);
        Assert.Empty(after.PendingKeys);
        Assert.True(fixture.Service.WriteCount > 0);
        Assert.Equal(accountId, fixture.Service.Entities.Single(entity => entity.LogicalName == "account").MetadataId);
        Assert.Equal(4, fixture.Service.KeyCreates);
        Assert.Equal(4, fixture.Service.DateCreates);
        Assert.Equal(2, fixture.Service.SecuredCreates);
        Assert.Equal(1, fixture.Service.Publishes);
        var writes = fixture.Service.WriteCount;
        var second = new SchemaDeploymentEngine(fixture.Service, Path.Combine(fixture.Directory, "second"), new Clock());
        Assert.Empty(second.Apply(second.Plan(fixture.Definition, default), fixture.Definition, default).Operations);
        Assert.Equal(writes, fixture.Service.WriteCount);
        Assert.Equal(0, fixture.Service.Writes);
    }

    /// <summary>用真引擎逐筆新增代禱視窗；以錯單、錯正式識別與稽核補開未生效注入故障，驗證更新次數及發布界線。</summary>
    [Theory]
    [InlineData(false, false, "normal")]
    [InlineData(false, false, "optional")]
    [InlineData(false, false, "optional-unaudited")]
    [InlineData(false, false, "optional-required")]
    [InlineData(false, true, "normal")]
    [InlineData(true, false, "normal")]
    [InlineData(true, false, "other-order")]
    [InlineData(true, false, "wrong-id")]
    [InlineData(true, false, "lost-update")]
    public void ChangeOrderNewTable_RequiresLookupAuditAndActiveKey(bool losesAudit, bool pendingKey, string scenario)
    {
        using var fixture = new Fixture();
        var definition = SchemaFiles.LoadChangeOrder(Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema",
            "cr-b-014-prayer-proxy.schema.json"));
        var table = definition.Entities.Single(entity => entity.LogicalName == "new_gs2prayerwindow");
        if (scenario.StartsWith("optional", StringComparison.Ordinal))
        {
            // 使用不在補開清冊內、也不參與鍵的原案欄，必填與稽核各自獨立驗證。
            var optional = table.Fields.Single(field => field.LogicalName == "new_contactid") with
            {
                LogicalName = "new_previousintentid", Required = false, Target = "account"
            };
            table = table with { Fields = [.. table.Fields, optional] };
        }
        definition = definition with { Entities = [table] };
        var catalog = OrganizationCatalog.LoadDefault();
        var service = new Store(fixture.Directory)
        {
            OrganizationName = definition.Organization!, OrganizationId = definition.OrganizationId!.Value,
            IgnoreLookupAudit = losesAudit, PendingKey = pendingKey, AuditScenario = scenario
        };
        var publisher = Guid.NewGuid();
        service.PublisherRows.Add(new Entity("publisher", publisher)
        { ["uniquename"] = definition.Publisher, ["customizationprefix"] = definition.Prefix });
        service.SolutionRows.Add(new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = definition.Solution, ["ismanaged"] = false, ["publisherid"] = new EntityReference("publisher", publisher)
        });
        var engine = new SchemaDeploymentEngine(service, fixture.Directory, new Clock(), catalog.GetTest("goodshepherd20"), catalog);
        var plan = engine.Plan(definition, default);
        if (scenario == "other-order") definition = definition with { ChangeOrderId = "CR-B-015" };

        if (scenario is not ("normal" or "optional" or "optional-unaudited"))
        {
            Assert.Throws<InvalidDataException>(() => engine.Apply(plan, definition, default));
            Assert.Equal(0, service.Publishes);
            Assert.Equal(scenario == "lost-update" ? 1 : 0, service.AuditUpdates);
            Assert.Equal(0, service.KeyCreates);
            if (scenario == "other-order")
            {
                Assert.Equal(0, service.WriteCount);
                Assert.False(File.Exists(Path.Combine(fixture.Directory, "before-metadata.json")));
                return;
            }
            Assert.True(File.Exists(Path.Combine(fixture.Directory, "before-metadata.json")));
            var attempted = service.WriteCount;
            Assert.Throws<InvalidDataException>(() => engine.Apply(plan, definition, default));
            Assert.Equal(attempted, service.WriteCount);
            var before = SchemaFiles.ReadBeforeSnapshot(Path.Combine(fixture.Directory, "before-metadata.json"));
            Assert.Throws<InvalidDataException>(() => engine.CompleteCreatedAudits(plan, before, definition, default));
            Assert.Equal(attempted + (scenario == "lost-update" ? 1 : 0), service.WriteCount);
            return;
        }

        var applied = engine.Apply(plan, definition, default);
        Assert.Equal(pendingKey ? 1 : 0, applied.PendingKeys.Count);
        Assert.Empty(applied.Operations);
        Assert.Equal(1, service.Publishes);
        Assert.Equal((losesAudit ? 2 : 0) + (scenario == "optional-unaudited" ? 1 : 0), service.AuditUpdates);
        if (losesAudit) Assert.True(service.PublishedLookupReads >= 4);
        Assert.Equal(0, service.Writes);
        Assert.Equal(new[] { "account", "contact", table.LogicalName }, service.PublishedEntities);
        Assert.Contains(service.Entities.Single(entity => entity.LogicalName == "contact").OneToManyRelationships,
            relation => relation.ReferencingEntity == table.LogicalName && relation.CascadeConfiguration.Delete == CascadeType.Restrict);
        var verified = engine.Verify(definition, default);
        Assert.Empty(verified.Operations);
        Assert.Equal(applied.PendingKeys, verified.PendingKeys);
        var contact = service.Entities.Single(entity => entity.LogicalName == "contact");
        var relationship = Assert.Single(contact.OneToManyRelationships);
        relationship.CascadeConfiguration.Delete = CascadeType.Cascade;
        Assert.Throws<InvalidDataException>(() => engine.Verify(definition, default));
        Assert.Equal(1, service.Publishes);
    }

    /// <summary>既有表新增選填Lookup時仍在Create後核對本輪Published欄位ID與原單plan；注入D365忽略Audit旗標，確認唯一Update只補開稽核且完整發布讀回通過。</summary>
    [Fact]
    public void ChangeOrderExistingTable_NewOptionalLookupAuditIsRepairedFromSamePlan()
    {
        using var fixture = new Fixture();
        var source = SchemaFiles.LoadChangeOrder(Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema",
            "cr-b-014-prayer-proxy.schema.json"));
        var proposed = source.Entities.Single(entity => entity.LogicalName == "new_gs2prayerwindow")
            .Fields.Single(field => field.LogicalName == "new_contactid") with
        {
            LogicalName = "new_approvedcontactid", DisplayName = "核准聯絡人", Required = false
        };
        var definition = source with
        {
            Entities = [source.Entities.Single(entity => entity.LogicalName == "new_gs2prayerwindow") with
            {
                LogicalName = "contact", DisplayName = "聯絡人", PluralName = "聯絡人", IsNew = false,
                PrimaryName = "fullname", Audit = false, OwnershipType = null, OptimisticConcurrency = null,
                Fields = [proposed], Keys = []
            }]
        };
        var catalog = OrganizationCatalog.LoadDefault();
        var service = new Store(fixture.Directory)
        {
            OrganizationName = "goodshepherd20", OrganizationId = SchemaChangeOrderBatch.TestOrganizationId,
            IgnoreLookupAudit = true
        };
        var publisher = Guid.NewGuid();
        service.PublisherRows.Add(new Entity("publisher", publisher)
        { ["uniquename"] = definition.Publisher, ["customizationprefix"] = definition.Prefix });
        service.SolutionRows.Add(new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = definition.Solution, ["ismanaged"] = false, ["publisherid"] = new EntityReference("publisher", publisher)
        });
        var engine = new SchemaDeploymentEngine(service, fixture.Directory, new Clock(), catalog.GetTest("goodshepherd20"), catalog);

        var result = engine.Apply(engine.Plan(definition, default), definition, default);

        Assert.Empty(result.Operations);
        Assert.Equal(1, service.AuditUpdates);
        Assert.Equal(1, service.Publishes);
        Assert.True(service.Entities.Single(entity => entity.LogicalName == "contact").Attributes
            .Single(field => field.LogicalName == "new_approvedcontactid").IsAuditEnabled.Value);
        Assert.Empty(engine.Verify(definition, default).Operations);
    }

    /// <summary>
    /// 用合成 SDK 建立後模擬欄位稽核遺失，核對原計畫及歷史 Published 識別才可單欄補開。
    /// 竄改識別與雜湊必須在寫入前拒絕，成功重跑則連發布與建鍵也不得重送。
    /// </summary>
    [Fact]
    public void BatchAudit_RequiresOriginalCreationAndStableId_ThenOnlyUpdatesAuditOnce()
    {
        using var fixture = new Fixture();
        var definition = SchemaFiles.LoadChangeOrder(Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema",
            "cr-b-014-prayer-proxy.schema.json"));
        var table = definition.Entities.Single(entity => entity.LogicalName == "new_gs2prayerwindow");
        definition = definition with { Entities = [table] };
        var catalog = OrganizationCatalog.LoadDefault();
        var service = new Store(fixture.Directory)
        {
            OrganizationName = "goodshepherd20", OrganizationId = SchemaChangeOrderBatch.TestOrganizationId,
            IgnoreLookupAudit = true, FailKeyCreate = true
        };
        var publisher = Guid.NewGuid();
        service.PublisherRows.Add(new Entity("publisher", publisher)
        { ["uniquename"] = definition.Publisher, ["customizationprefix"] = definition.Prefix });
        service.SolutionRows.Add(new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = definition.Solution, ["ismanaged"] = false, ["publisherid"] = new EntityReference("publisher", publisher)
        });
        var engine = new SchemaDeploymentEngine(service, fixture.Directory, new Clock(), catalog.GetTest("goodshepherd20"), catalog);
        var before = SchemaMetadata.Read(service, catalog.GetTest("goodshepherd20"), default);
        var batch = SchemaChangeOrderBatch.Create([definition], before, new Clock().GetUtcNow(), catalog);
        Assert.Throws<InvalidOperationException>(() => engine.Apply(engine.Plan(definition, default), definition, default));
        var lookup = service.Entities.Single(entity => entity.LogicalName == table.LogicalName).Attributes
            .Single(field => field.LogicalName == "new_contactid");
        lookup.IsAuditEnabled = new BooleanManagedProperty(false);
        var historical = SchemaMetadata.Read(service, catalog.GetTest("goodshepherd20"), default, false);
        var resume = new SchemaDeploymentEngine(service, Path.Combine(fixture.Directory, "audit"),
            new Clock(), catalog.GetTest("goodshepherd20"), catalog);
        var writes = service.WriteCount;
        var id = lookup.MetadataId;
        lookup.MetadataId = Guid.NewGuid();
        Assert.Throws<InvalidDataException>(() => resume.CompleteBatchCreatedAudits(batch, [definition], before, historical, default));
        lookup.MetadataId = id;
        Assert.Throws<InvalidDataException>(() => resume.CompleteBatchCreatedAudits(batch with { Sha256 = "" },
            [definition], before, historical, default));
        Assert.Equal(writes, service.WriteCount);
        Assert.Equal(1, resume.CompleteBatchCreatedAudits(batch, [definition], before, historical, default));
        Assert.Equal(0, resume.CompleteBatchCreatedAudits(batch, [definition], before, historical, default));
        Assert.True(lookup.IsAuditEnabled.Value);
        Assert.Equal(1, service.Publishes);
        Assert.Equal(writes + 2, service.WriteCount);
    }

    /// <summary>原合批來源含同輪新增的非Lookup String(36)欄位時，只修復該欄Audit並發布；首次建立的稽核旗標先由測試故障注入為false。</summary>
    [Fact]
    public void BatchAudit_RepairsCreatedStringWithoutChangingItsShape()
    {
        using var fixture = new Fixture();
        var loaded = SchemaFiles.LoadChangeOrder(Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema",
            "cr-b-014-prayer-proxy.schema.json"));
        var source = loaded.Entities.Single(entity => entity.LogicalName == "new_gs2prayerwindow");
        var operationId = new SchemaField
        {
            LogicalName = "new_operationid", DisplayName = "原操作識別", Type = "string", Phase = loaded.ActivePhase,
            Required = true, MaxLength = 36
        };
        var table = source with
        {
            Fields = [source.Fields.Single(field => field.LogicalName == source.PrimaryName), operationId],
            Keys = []
        };
        var definition = loaded with { Entities = [table] };
        var catalog = OrganizationCatalog.LoadDefault();
        var service = new Store(fixture.Directory)
        {
            OrganizationName = "goodshepherd20", OrganizationId = SchemaChangeOrderBatch.TestOrganizationId,
            IgnoreAttributeAudit = true
        };
        var publisher = Guid.NewGuid();
        service.PublisherRows.Add(new Entity("publisher", publisher)
        { ["uniquename"] = definition.Publisher, ["customizationprefix"] = definition.Prefix });
        service.SolutionRows.Add(new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = definition.Solution, ["ismanaged"] = false, ["publisherid"] = new EntityReference("publisher", publisher)
        });
        var target = catalog.GetTest("goodshepherd20");
        var before = SchemaMetadata.Read(service, target, default);
        var batch = SchemaChangeOrderBatch.Create([definition], before, new Clock().GetUtcNow(), catalog);
        var engine = new SchemaDeploymentEngine(service, fixture.Directory, new Clock(), target, catalog);
        Assert.Empty(engine.Apply(engine.Plan(definition, default), definition, default).Operations);

        var entity = service.Entities.Single(item => item.LogicalName == table.LogicalName);
        var field = Assert.IsType<StringAttributeMetadata>(entity.Attributes.Single(item => item.LogicalName == operationId.LogicalName));
        field.IsAuditEnabled = new BooleanManagedProperty(false);
        var id = field.MetadataId;
        var historical = SchemaMetadata.Read(service, target, default, retrieveAsIfPublished: false);
        var resume = new SchemaDeploymentEngine(service, Path.Combine(fixture.Directory, "string-audit"), new Clock(), target, catalog);
        var writes = service.WriteCount;
        var auditUpdates = service.AuditUpdatedFields.Count;
        var publishes = service.Publishes;

        Assert.Equal(1, resume.CompleteBatchCreatedAudits(batch, [definition], before, historical, default));
        Assert.Equal(0, resume.CompleteBatchCreatedAudits(batch, [definition], before, historical, default));
        Assert.Equal(writes + 2, service.WriteCount);
        Assert.Equal(id, field.MetadataId);
        Assert.Equal(36, field.MaxLength);
        Assert.Equal(AttributeRequiredLevel.ApplicationRequired, field.RequiredLevel.Value);
        Assert.True(field.IsAuditEnabled.Value);
        Assert.Equal("new_operationid", service.AuditUpdatedFields[auditUpdates]);
        Assert.Equal(auditUpdates + 1, service.AuditUpdatedFields.Count);
        Assert.Equal(publishes + 1, service.Publishes);
    }

    /// <summary>Lookup補開後若原apply在Active鍵建立前失敗，原plan/before只授權補稽核並回傳仍核定的鍵操作；呼叫端須重新plan再完成鍵建立。</summary>
    [Fact]
    public void CompleteCreatedAudits_ChangeOrder_ReturnsRemainingAdditionsForFreshPlan()
    {
        using var fixture = new Fixture();
        var definition = SchemaFiles.LoadChangeOrder(Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema",
            "cr-b-014-prayer-proxy.schema.json"));
        var table = definition.Entities.Single(entity => entity.LogicalName == "new_gs2prayerwindow");
        definition = definition with { Entities = [table] };
        var catalog = OrganizationCatalog.LoadDefault();
        var service = new Store(fixture.Directory)
        {
            OrganizationName = "goodshepherd20", OrganizationId = SchemaChangeOrderBatch.TestOrganizationId,
            IgnoreLookupAudit = true, FailKeyCreate = true
        };
        var publisher = Guid.NewGuid();
        service.PublisherRows.Add(new Entity("publisher", publisher)
        { ["uniquename"] = definition.Publisher, ["customizationprefix"] = definition.Prefix });
        service.SolutionRows.Add(new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = definition.Solution, ["ismanaged"] = false, ["publisherid"] = new EntityReference("publisher", publisher)
        });
        var engine = new SchemaDeploymentEngine(service, fixture.Directory, new Clock(), catalog.GetTest("goodshepherd20"), catalog);
        var before = SchemaMetadata.Read(service, catalog.GetTest("goodshepherd20"), default);
        var approved = engine.Plan(definition, default);

        Assert.Throws<InvalidOperationException>(() => engine.Apply(approved, definition, default));
        service.FailKeyCreate = false;
        service.Entities.Single(entity => entity.LogicalName == "new_gs2prayerwindow").Attributes
            .Single(field => field.LogicalName == "new_contactid").IsAuditEnabled = new BooleanManagedProperty(false);

        var continuation = engine.CompleteCreatedAudits(approved, before, definition, default);

        Assert.Contains(continuation.Operations, operation => operation.Kind == "CreateKey" && operation.Entity == table.LogicalName);
        Assert.Empty(service.Entities.Single(entity => entity.LogicalName == table.LogicalName).Keys);
        Assert.True(service.Entities.Single(entity => entity.LogicalName == table.LogicalName).Attributes
            .Single(field => field.LogicalName == "new_contactid").IsAuditEnabled.Value);
        var continuationEngine = new SchemaDeploymentEngine(service, Path.Combine(fixture.Directory, "continuation"),
            new Clock(), catalog.GetTest("goodshepherd20"), catalog);
        var freshPlan = continuationEngine.Plan(definition, default);
        Assert.Contains(freshPlan.Operations, operation => operation.Kind == "CreateKey" && operation.Entity == table.LogicalName);
        Assert.Empty(continuationEngine.Apply(freshPlan, definition, default).Operations);
        Assert.Single(service.Entities.Single(entity => entity.LogicalName == table.LogicalName).Keys);
    }

    /// <summary>CR-B-014 新表的 String 欄即使服務端忽略建立時的稽核旗標，也只以同輪 CreateAttribute ID 補開；完成 Published 讀回且不改長度或必填。</summary>
    [Fact]
    public void Apply_ChangeOrderStringAuditIgnored_UpdatesOnlyAuditFlag()
    {
        using var fixture = new Fixture();
        var loaded = SchemaFiles.LoadChangeOrder(Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema",
            "cr-b-014-prayer-proxy.schema.json"));
        var source = loaded.Entities.Single(entity => entity.LogicalName == "new_gs2prayersubmission");
        var definition = loaded with
        {
            Entities = [source with
            {
                Fields = source.Fields.Where(field => field.LogicalName is "new_name" or "new_operationid").ToArray(),
                Keys = []
            }]
        };
        var catalog = OrganizationCatalog.LoadDefault();
        var service = new Store(fixture.Directory)
        {
            OrganizationName = "goodshepherd20", OrganizationId = SchemaChangeOrderBatch.TestOrganizationId,
            IgnoreAttributeAudit = true
        };
        var publisher = Guid.NewGuid();
        service.PublisherRows.Add(new Entity("publisher", publisher)
        { ["uniquename"] = definition.Publisher, ["customizationprefix"] = definition.Prefix });
        service.SolutionRows.Add(new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = definition.Solution, ["ismanaged"] = false, ["publisherid"] = new EntityReference("publisher", publisher)
        });
        var engine = new SchemaDeploymentEngine(service, fixture.Directory, new Clock(), catalog.GetTest("goodshepherd20"), catalog);

        var result = engine.Apply(engine.Plan(definition, default), definition, default);

        Assert.Empty(result.Operations);
        Assert.Equal(1, service.AuditUpdates);
        Assert.Equal("new_operationid", Assert.Single(service.AuditUpdatedFields));
        var entity = service.Entities.Single(item => item.LogicalName == "new_gs2prayersubmission");
        var operationId = Assert.IsType<StringAttributeMetadata>(entity.Attributes.Single(item => item.LogicalName == "new_operationid"));
        Assert.Equal(36, operationId.MaxLength);
        Assert.Equal(AttributeRequiredLevel.ApplicationRequired, operationId.RequiredLevel.Value);
        Assert.True(operationId.IsAuditEnabled.Value);
    }

    /// <summary>plan竄改與來源schema漂移先拒絕，沒有backup就不可發任何寫入；診斷保留原I/O失敗。</summary>
    [Fact]
    public void Apply_TamperingAndBackupFailure_PerformNoWrites()
    {
        using var fixture = new Fixture();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        Assert.Throws<InvalidDataException>(() => fixture.Engine.Apply(plan with { Fingerprint = "tampered" }, fixture.Definition, default));
        Assert.Equal(0, fixture.Service.WriteCount);
        Directory.CreateDirectory(fixture.Directory);
        File.WriteAllText(Path.Combine(fixture.Directory, "before-metadata.json"), "existing evidence");
        Assert.ThrowsAny<IOException>(() => fixture.Engine.Apply(plan, fixture.Definition, default));
        Assert.Equal(0, fixture.Service.WriteCount);
        Assert.Equal("existing evidence", File.ReadAllText(Path.Combine(fixture.Directory, "before-metadata.json")));
    }

    /// <summary>定向publish也可能發布同表他人未發布變更；注入published/unpublished差異，在任何備份與寫入之前停止。</summary>
    [Fact]
    public void Apply_UnrelatedUnpublishedChanges_StopsBeforeAnyWrite()
    {
        using var fixture = new Fixture();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        fixture.Service.UnpublishedChanges = true;
        Assert.Throws<InvalidDataException>(() => fixture.Engine.Apply(plan, fixture.Definition, default));
        Assert.Equal(0, fixture.Service.WriteCount);
    }

    /// <summary>SDK寫入故障傳同例外、保存before snapshot且不回復/刪除既有資料；下一次須重新plan而非假稱全數成功。</summary>
    [Fact]
    public void Apply_SdkFailure_PreservesOriginalAndBeforeSnapshot()
    {
        using var fixture = new Fixture();
        var failure = new InvalidOperationException("synthetic-private-sdk-failure");
        fixture.Service.WriteFailure = failure;
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => fixture.Engine.Apply(fixture.Engine.Plan(fixture.Definition, default), fixture.Definition, default)));
        Assert.True(File.Exists(Path.Combine(fixture.Directory, "before-metadata.json")));
        Assert.Equal(2, fixture.Service.Entities.Count);
        Assert.Equal(0, fixture.Service.Writes);
    }

    /// <summary>Export完整定義只有metadata，不包含任何SDK設定或資料列；UTF8無BOM、CRLF且不覆寫舊證據。</summary>
    [Fact]
    public void Export_OnlyMetadata_IsOwnedAndNeverOverwritesEvidence()
    {
        using var fixture = new Fixture();
        var path = fixture.Engine.Export(default);
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }));
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.EndsWith("\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", text.Replace("\r\n", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("configuration", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("languageCode", text, StringComparison.Ordinal);
        Assert.ThrowsAny<IOException>(() => fixture.Engine.Export(default));
        Assert.Equal(0, fixture.Service.WriteCount);
    }

    /// <summary>D3659.1會忽略CreateOneToMany的Lookup稽核旗標；真引擎必須對本次SDK回傳的兩個新ID補啟用，不能放寬audit驗收。</summary>
    [Fact]
    public void Apply_ServerIgnoresNewLookupAudit_CompletesOnlyTwoCreatedLookups()
    {
        using var fixture = new Fixture();fixture.Service.IgnoreLookupAudit = true;
        var actual = fixture.Engine.Apply(fixture.Engine.Plan(fixture.Definition, default), fixture.Definition, default);
        Assert.Empty(actual.Operations);
        Assert.Equal(2, fixture.Service.AuditUpdates);
        foreach (var table in new[] { "new_localizedtext", "new_offeringcategory" })
            Assert.True(fixture.Service.Entities.Single(entity => entity.LogicalName == table).Attributes.Single(field => field.LogicalName == "new_accountid").IsAuditEnabled.Value);
    }

    /// <summary>重現已發布後兩Lookup稽核遺失的部分完成狀態；持原plan/before才可補兩個新ID，第二次必須零寫入。</summary>
    [Fact]
    public void CompleteCreatedAudits_OriginalPlanAndBefore_RepairsOnlyOwnedPolicyAndIsIdempotent()
    {
        using var fixture = new Fixture();fixture.Service.IgnoreLookupAudit = true;fixture.Service.LoseLookupAuditOnPublish = true;
        var before = SchemaMetadata.Read(fixture.Service, default);var plan = fixture.Engine.Plan(fixture.Definition, default);
        Assert.Throws<InvalidDataException>(() => fixture.Engine.Apply(plan, fixture.Definition, default));
        fixture.Service.LoseLookupAuditOnPublish = false;
        Assert.Empty(fixture.Engine.CompleteCreatedAudits(plan, before, fixture.Definition, default).Operations);
        Assert.Equal(4, fixture.Service.AuditUpdates);
        var writes = fixture.Service.WriteCount;
        Assert.Empty(fixture.Engine.CompleteCreatedAudits(plan, before, fixture.Definition, default).Operations);
        Assert.Equal(writes, fixture.Service.WriteCount);
        Assert.True(File.Exists(Path.Combine(fixture.Directory, "before-audit-completion.json")));
    }

    /// <summary>原before竄改或當前另有其他欄位約束不符，都必須在任何補正寫入之前拒絕，不能藉修稽核放寬型別／長度。</summary>
    /// <param name="fault">獨立注入的證據或metadata故障。</param>
    [Theory]
    [InlineData("tampered-before")]
    [InlineData("unrelated-length")]
    public void CompleteCreatedAudits_ConflictingEvidence_RejectsBeforeWrites(string fault)
    {
        using var fixture = new Fixture();fixture.Service.IgnoreLookupAudit = true;fixture.Service.LoseLookupAuditOnPublish = true;
        var before = SchemaMetadata.Read(fixture.Service, default);var plan = fixture.Engine.Plan(fixture.Definition, default);
        Assert.Throws<InvalidDataException>(() => fixture.Engine.Apply(plan, fixture.Definition, default));fixture.Service.LoseLookupAuditOnPublish = false;
        if (fault == "tampered-before") before = before with { OrganizationId = Guid.NewGuid() };
        else ((StringAttributeMetadata)fixture.Service.Entities.Single(entity => entity.LogicalName == "new_linechannel").Attributes.Single(field => field.LogicalName == "new_name")).MaxLength = 101;
        var writes = fixture.Service.WriteCount;
        Assert.Throws<InvalidDataException>(() => fixture.Engine.CompleteCreatedAudits(plan, before, fixture.Definition, default));
        Assert.Equal(writes, fixture.Service.WriteCount);
    }

    /// <summary>若before已存在該欄，後來稽核被改false也不屬本次新建；即使其他schema吻合，補正入口仍不得更新。</summary>
    [Fact]
    public void CompleteCreatedAudits_PreExistingField_IsNeverModified()
    {
        using var fixture = new Fixture();fixture.Engine.Apply(fixture.Engine.Plan(fixture.Definition, default), fixture.Definition, default);
        var before = SchemaMetadata.Read(fixture.Service, default);var plan = fixture.Engine.Plan(fixture.Definition, default);
        fixture.Service.Entities.Single(entity => entity.LogicalName == "new_localizedtext").Attributes.Single(field => field.LogicalName == "new_accountid").IsAuditEnabled = new BooleanManagedProperty(false);
        var writes = fixture.Service.WriteCount;
        Assert.Throws<InvalidDataException>(() => fixture.Engine.CompleteCreatedAudits(plan, before, fixture.Definition, default));
        Assert.Equal(writes, fixture.Service.WriteCount);
    }

    /// <summary>
    /// 用無網路的 SDK 替身注入欄型拒絕或結果未明逾時。已確認拒絕只阻斷失敗欄與鍵，
    /// 其他單仍單次發布並讀回；逾時保留原例外及原單號且立即停止。
    /// 用隔離目錄重驗相同現場，確認缺欄仍缺、成功欄仍在且兩路都不補寫。
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ApplyChangeOrderBatch_ContinuesOnlyAfterDefinitiveRejection(bool rejected)
    {
        using var directory = new Fixture();
        var catalog = OrganizationCatalog.LoadDefault();
        var target = catalog.GetTest("goodshepherd20");
        var source = new Store(directory.Directory)
        {
            OrganizationName = target.Name,
            OrganizationId = SchemaChangeOrderBatch.TestOrganizationId
        };
        var publisher = new Entity("publisher", Guid.NewGuid())
        {
            ["uniquename"] = "SpeechMessagePublisher", ["customizationprefix"] = "new"
        };
        source.PublisherRows.Add(publisher);
        source.SolutionRows.Add(new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = "SpeechMessageCore", ["ismanaged"] = false, ["publisherid"] = publisher.ToEntityReference()
        });
        var first = SchemaFiles.LoadChangeOrder(Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema", "cr-b-009.schema.json"));
        SchemaDefinition Columns(string id, string table, string field) => first with
        {
            ChangeOrderId = id,
            Entities =
            [
                new SchemaEntity
                {
                    LogicalName = table,
                    DisplayName = "合成資料表",
                    Fields = [new SchemaField { LogicalName = field, Type = "string", DisplayName = "合成文字", Phase = 12, MaxLength = 40 }],
                    Keys = [new SchemaKey { LogicalName = "new_ak_batchsample", Attributes = [field] }]
                }
            ]
        };
        var definitions = new[] { Columns("CR-B-009", "account", "new_batchfailed"), Columns("CR-B-014", "contact", "new_batchsafe") };
        var clock = new Clock();
        var before = SchemaMetadata.Read(source, target, default);
        var plan = SchemaChangeOrderBatch.Create(definitions, before, clock.GetUtcNow(), catalog);
        var engine = new SchemaDeploymentEngine(source, directory.Directory, clock, target, catalog);
        Exception fault = rejected
            ? new FaultException<OrganizationServiceFault>(new OrganizationServiceFault
                { ErrorCode = unchecked((int)0x80044331), Message = "Synthetic invalid attribute type." })
            : new TimeoutException("Synthetic uncertain write.");
        source.FirstColumnFailure = fault;
        var reports = new List<Exception>();
        if (rejected)
        {
            var readback = engine.ApplyChangeOrderBatch(plan, definitions, default, reports.Add);
            Assert.Equal(1, source.Publishes);
            Assert.Equal("contact", Assert.Single(source.PublishedEntities));
            Assert.Contains(readback.Items, item => item is { ChangeOrderId: "CR-B-009", Kind: "CreateAttribute", Status: "Failed" });
            Assert.Contains(readback.Items, item => item is { ChangeOrderId: "CR-B-009", Kind: "CreateKey", Status: "DependencyFailed" });
            Assert.All(readback.Items.Where(item => item.ChangeOrderId == "CR-B-014"), item => Assert.Equal("Published", item.Status));
        }
        else
        {
            Assert.Same(fault, Assert.Throws<TimeoutException>(() => engine.ApplyChangeOrderBatch(plan, definitions, default, reports.Add)));
            Assert.Equal(0, source.Publishes);
            Assert.Equal(0, source.WriteCount);
        }
        var observedWrites = source.WriteCount;
        var publishedReads = source.PublishedBatchSnapshots;
        var verification = Directory.CreateDirectory(Path.Combine(directory.Directory, "verify")).FullName;
        var verifier = new SchemaDeploymentEngine(source, verification, clock, target, catalog);
        var current = verifier.VerifyChangeOrderBatch(plan, definitions, before, default);
        Assert.Equal(publishedReads + 1, source.PublishedBatchSnapshots);
        Assert.Equal(observedWrites, source.WriteCount);
        Assert.Equal(rejected ? 1 : 0, source.Publishes);
        Assert.Equal(plan.Operations.Count, current.Items.Count);
        Assert.All(current.Items, item =>
        {
            // 欄位遭拒仍可獨立納入原表的方案根；逾時則所有後續操作均未執行。
            var published = rejected && (item.ChangeOrderId == "CR-B-014" || item.Kind == "IncludeEntity");
            Assert.Equal(published ? "Published" : "Missing", item.Status);
        });
        Assert.True(File.Exists(Path.Combine(verification, "after-metadata.json")));
        Assert.True(File.Exists(Path.Combine(verification, "schema-change-order-batch-readback.json")));
        if (rejected) Assert.Same(fault, Assert.Single(reports));
        else Assert.Empty(reports);
        Assert.Contains(System.IO.Directory.GetFiles(directory.Directory, "schema-batch-operation.json", SearchOption.AllDirectories),
            path => File.ReadAllText(path).Contains("CR-B-009", StringComparison.Ordinal));
    }

    /// <summary>固定時鐘沒有timer或可變caller狀態；只提供本測試的UTC建立時間。</summary>
    internal sealed class Clock : TimeProvider
    {
        /// <summary>明確UTC，不讀取系統預設文化或時區。</summary>
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 6, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>每案擁有獨立合成資料與Guid目錄；唯一資源是本案檔案，結束時恰一次清除，SDK無真連線。</summary>
    internal sealed class Fixture : IDisposable
    {
        /// <summary>唯一輸出根，不接受使用者路徑或跨測試共用。</summary>
        internal string Directory { get; } = Path.Combine(Path.GetTempPath(), "p111-engine-" + Guid.NewGuid().ToString("N"));
        /// <summary>每案重新讀取的正式schema。</summary>
        internal SchemaDefinition Definition { get; } = SchemaPlannerTests.Definition();
        /// <summary>只允許metadata的SDK替身，資料完全屬本案。</summary>
        internal Store Service { get; }
        /// <summary>待測真引擎，借用本案服務與固定時鐘。</summary>
        internal SchemaDeploymentEngine Engine { get; }
        /// <summary>先建立owner邊界再交引擎，產品不得接管或保存外部全域狀態。</summary>
        internal Fixture() { Service = new Store(Directory); Engine = new SchemaDeploymentEngine(Service, Directory, new Clock()); }
        /// <summary>產品所有stream已關閉後才移除本案獨占資料夾；不刪任一既有業務或其他案輸出。</summary>
        public void Dispose() { if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, recursive: true); }
    }

    /// <summary>合成metadata資料庫；把實際SDK建立參數重新投影回產品讀取，避免只驗證mock被呼叫而未驗後續plan/verify。</summary>
    internal sealed class Store(string directory) : SchemaMetadataTests.MetadataService
    {
        /// <summary>只對本例指定合批欄在 SDK 入場處注入拒絕或未知結果，其他案例保持原有替身行為。</summary>
        internal Exception? FirstColumnFailure { get; set; }
        private readonly List<Entity> rows = new();
        /// <summary>只有metadata寫入可遞增，資料寫入沿用基類拒絕。</summary>
        internal int WriteCount { get; private set; }
        /// <summary>獨立確認四個正式key都真正建立。</summary>
        internal int KeyCreates { get; private set; }
        /// <summary>獨立確認四個時間點都明確UserLocal/DateAndTime。</summary>
        internal int DateCreates { get; private set; }
        /// <summary>本次替身實際收到的明確 DateOnly 新欄數。</summary>
        internal int DateOnlyCreates { get; private set; }
        /// <summary>兩個加密欄安全設定都必須出現在真實SDK參數。</summary>
        internal int SecuredCreates { get; private set; }
        /// <summary>新增結構後必須定向publish一次，不可以RetrieveAsIfPublished當作已發布。</summary>
        internal int Publishes { get; private set; }
        /// <summary>只記合成 PublishXml 的明列實體，供測試比對查閱雙端與精確發布範圍。</summary>
        internal string[] PublishedEntities { get; private set; } = [];
        /// <summary>只在寫入邊界注入的原故障；不混同只讀或backup錯誤。</summary>
        internal Exception? WriteFailure { get; set; }
        /// <summary>只讀已發布metadata注入與pending定義不同，不能讓apply順便發布未審核內容。</summary>
        internal bool UnpublishedChanges { get; set; }
        /// <summary>在完成一輪apply後將P1欄位隱藏於已發布回應，驗證CLI不能把僅未發布定義視為成功；不改合成DB候選。</summary>
        internal bool MissingPublishedField { get; set; }
        /// <summary>重現真D3659.1忽略CreateOneToMany查閱稽核的行為，不從產品輸出反推預期。</summary>
        internal bool IgnoreLookupAudit { get; set; }
        /// <summary>每個替身只注入本案例的讀回故障，讓測試能識別錯誤的欄位身分或無效更新。</summary>
        internal string AuditScenario { get; init; } = "normal";
        /// <summary>只統計已發布查閱讀取，排除工作中的候選，藉此確認補開前後均有正式讀回。</summary>
        internal int PublishedLookupReads { get; private set; }
        /// <summary>藉由全量請求的模式辨識真正 Published 讀取，確保中斷後驗證未改讀工作草稿。</summary>
        internal int PublishedBatchSnapshots { get; private set; }
        /// <summary>只計新增查閱欄的稽核補正，其他UpdateAttribute一律拒絕。</summary>
        internal int AuditUpdates { get; private set; }
        /// <summary>服務端忽略 CreateAttribute 的 Audit=true，僅供驗證變更單新增一般欄位的受限補開路徑。</summary>
        internal bool IgnoreAttributeAudit { get; set; }
        /// <summary>記錄測試替身收到的稽核補開欄位名稱，供精確確認沒有更新其他metadata。</summary>
        internal List<string> AuditUpdatedFields { get; } = [];
        /// <summary>模擬舊版本已完成建立但發布後兩個查閱稽核仍false，供持原始before的嚴格接續補正。</summary>
        internal bool LoseLookupAuditOnPublish { get; set; }
        /// <summary>新key仍在server非同步建立時保持Pending，保護smoke不得先寫資料。</summary>
        internal bool PendingKey { get; set; }
        /// <summary>實機新表自動帶root0且Add子元件不額外列列；此開關讓獨立SDK替身重現該官方語意，不修改planner輸出。</summary>
        internal bool IncludeChildrenThroughRoot { get; set; }
        /// <summary>僅供續辦回歸測試注入首次鍵建立明確失敗，證明補開稽核不會假稱Active鍵已完成。</summary>
        internal bool FailKeyCreate { get; set; }

        /// <summary>建立publisher/solution是唯一允許的資料型message；任何其他實體Create都拒絕。</summary>
        public override Guid Create(Entity entity)
        {
            Assert.True(entity.LogicalName is "publisher" or "solution");
            BeforeWrite();
            var row = new Entity(entity.LogicalName, Guid.NewGuid());
            foreach (var pair in entity.Attributes) row[pair.Key] = pair.Value;
            if (entity.LogicalName == "solution") row["ismanaged"] = false;
            rows.Add(row);
            return row.Id;
        }

        /// <summary>
        /// metadata定義查詢重用基類白名單，根據真實建立結果回完整列，任何設定本文查詢仍拒絕。
        /// 表單FetchXML還原後仍逐項通過EmptyUi原有斷言，空回應按原始查詢包裝；
        /// 其他QueryExpression不複製、不改條件，也不增加服務或跨案例狀態。
        /// </summary>
        public override EntityCollection RetrieveMultiple(QueryBase query)
        {
            var expression = UiFormFetchTestAdapter.Query(query);
            if (expression.EntityName is "systemform" or "savedquery")
                return UiFormFetchTestAdapter.Wrap(query, EmptyUi(expression));
            var baseline = base.RetrieveMultiple(query);
            return new EntityCollection(baseline.Entities.Concat(rows.Where(row => row.LogicalName == expression.EntityName)).ToList());
        }

        /// <summary>
        /// 只實作正式新增與加入solution訊息；未知/update/delete/publish-all一律由基類拒絕。
        /// 未發布UI同樣以轉接後查詢核對EmptyUi，但以原始查詢包裝回應，不能因FetchXML跳過既有護欄。
        /// </summary>
        public override OrganizationResponse Execute(OrganizationRequest request)
        {
            // 官方唯讀轉換只模擬型別對應；原讀取／分頁／故障注入仍由既有替身負責。
            if (UiFormFetchTestAdapter.Convert(request) is { } converted) return converted;
            if (request is RetrieveUnpublishedMultipleRequest unpublished)
            {
                var query = unpublished.Query;
                var page = EmptyUi(UiFormFetchTestAdapter.Query(query));
                return new RetrieveUnpublishedMultipleResponse
                { Results = { ["EntityCollection"] = UiFormFetchTestAdapter.Wrap(query, page) } };
            }
            if (request is RetrieveAttributeRequest attribute && Entities.Any(entity => entity.LogicalName == attribute.EntityLogicalName))
            {
                if (!attribute.RetrieveAsIfPublished)
                {
                    PublishedLookupReads++;
                    if (AuditScenario == "wrong-id")
                        return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] =
                            new LookupAttributeMetadata { MetadataId = Guid.NewGuid(), LogicalName = attribute.LogicalName,
                                IsAuditEnabled = new BooleanManagedProperty(false) } } };
                }
                var field = Entities.Single(entity => entity.LogicalName == attribute.EntityLogicalName).Attributes
                    .Single(item => item.LogicalName == attribute.LogicalName);
                return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = field } };
            }
            if (request is RetrieveEntityRequest full)
            {
                Assert.Equal(EntityFilters.All, full.EntityFilters);
                Assert.Equal(Guid.Empty, full.MetadataId);
                var source = Entities.Single(entity => entity.LogicalName == full.LogicalName);
                var serializer = new DataContractSerializer(typeof(EntityMetadata));
                using var stream = new MemoryStream();
                serializer.WriteObject(stream, source);
                stream.Position = 0;
                var detached = Assert.IsType<EntityMetadata>(serializer.ReadObject(stream));
                SetResponse(detached, "OneToManyRelationships", detached.OneToManyRelationships ?? Array.Empty<OneToManyRelationshipMetadata>());
                SetResponse(detached, "ManyToOneRelationships", detached.ManyToOneRelationships ?? Array.Empty<OneToManyRelationshipMetadata>());
                SetResponse(detached, "ManyToManyRelationships", detached.ManyToManyRelationships ?? Array.Empty<ManyToManyRelationshipMetadata>());
                SetResponse(detached, "Privileges", detached.Privileges ?? Array.Empty<SecurityPrivilegeMetadata>());
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = detached } };
            }
            if (request is RetrieveAllEntitiesRequest { RetrieveAsIfPublished: false }) PublishedBatchSnapshots++;
            if (request is RetrieveAllEntitiesRequest { RetrieveAsIfPublished: false } && MissingPublishedField)
            {
                var response = (RetrieveAllEntitiesResponse)base.Execute(request);
                var account = Entities.Single(entity => entity.LogicalName == "account");
                Assert.Contains(account.Attributes, field => field.LogicalName == "new_defaultlanguage");
                var publishedAccount = new EntityMetadata { MetadataId = account.MetadataId, LogicalName = account.LogicalName,
                    OwnershipType = account.OwnershipType, IsAuditEnabled = account.IsAuditEnabled };
                SetResponse(publishedAccount, "PrimaryIdAttribute", account.PrimaryIdAttribute);
                SetResponse(publishedAccount, "PrimaryNameAttribute", account.PrimaryNameAttribute);
                SetResponse(publishedAccount, "Attributes", account.Attributes.Where(field => field.LogicalName != "new_defaultlanguage").ToArray());
                SetResponse(publishedAccount, "Keys", account.Keys);
                response.Results["EntityMetadata"] = response.EntityMetadata.Select(entity => entity == account ? publishedAccount : entity).ToArray();
                return response;
            }
            if (request is RetrieveAllEntitiesRequest { RetrieveAsIfPublished: false } && UnpublishedChanges)
            {
                var response = base.Execute(request);
                ((StringAttributeMetadata)Entities[0].Attributes[0]).MaxLength = 161;
                return response;
            }
            if (request is CreateEntityRequest createEntity)
            {
                BeforeWrite(); Assert.Equal("SpeechMessageCore", createEntity.SolutionUniqueName);
                var entity = createEntity.Entity;
                if (OrganizationName == "goodshepherd20")
                    Assert.Equal(entity.SchemaName is "new_venueslotlock" or "new_billingperiod" or "new_billingcharge"
                        or "new_paymentattempt" or "new_quotaledger" or "new_platformquotasnapshot"
                        ? OwnershipTypes.OrganizationOwned : OwnershipTypes.UserOwned, entity.OwnershipType);
                else Assert.Equal(OwnershipTypes.OrganizationOwned, entity.OwnershipType);
                entity.MetadataId = Guid.NewGuid(); entity.LogicalName = entity.SchemaName;
                SetResponse(entity, "IsManaged", false);
                SetResponse(entity, "IsOptimisticConcurrencyEnabled", true);
                var primary = Materialize(createEntity.PrimaryAttribute);
                SetResponse(entity, "PrimaryIdAttribute", entity.LogicalName + "id");
                SetResponse(entity, "PrimaryNameAttribute", primary.LogicalName);
                SetResponse(entity, "Attributes", new AttributeMetadata[] { primary });
                SetResponse(entity, "Keys", Array.Empty<EntityKeyMetadata>());
                Entities.Add(entity);
                if (IncludeChildrenThroughRoot) rows.Add(new Entity("solutioncomponent", Guid.NewGuid())
                { ["objectid"] = entity.MetadataId.Value, ["componenttype"] = new OptionSetValue(1), ["rootcomponentbehavior"] = new OptionSetValue(0) });
                return new CreateEntityResponse { Results = { ["EntityId"] = entity.MetadataId.Value, ["AttributeId"] = primary.MetadataId!.Value } };
            }
            if (request is CreateAttributeRequest createField)
            {
                if (createField.Attribute.SchemaName == "new_batchfailed" && FirstColumnFailure is { } failure) throw failure;
                BeforeWrite(); Assert.Equal("SpeechMessageCore", createField.SolutionUniqueName);
                var field = Materialize(createField.Attribute);
                if (IgnoreAttributeAudit) field.IsAuditEnabled = new BooleanManagedProperty(false);
                AddField(createField.EntityName, field);
                return new CreateAttributeResponse { Results = { ["AttributeId"] = field.MetadataId!.Value } };
            }
            if (request is CreateOneToManyRequest createLookup)
            {
                BeforeWrite(); Assert.Equal("SpeechMessageCore", createLookup.SolutionUniqueName);
                var field = Materialize(createLookup.Lookup);
                if (field.LogicalName == "new_previousintentid")
                {
                    if (AuditScenario == "optional-required")
                        field.RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired);
                    if (AuditScenario == "optional-unaudited")
                        field.IsAuditEnabled = new BooleanManagedProperty(false);
                }
                if (IgnoreLookupAudit) field.IsAuditEnabled = new BooleanManagedProperty(false);
                ((LookupAttributeMetadata)field).Targets = new[] { createLookup.OneToManyRelationship.ReferencedEntity };
                Assert.Contains(Entities, entity => entity.LogicalName == createLookup.OneToManyRelationship.ReferencedEntity);
                AddField(createLookup.OneToManyRelationship.ReferencingEntity, field);
                var relationship = createLookup.OneToManyRelationship;
                relationship.ReferencingAttribute = field.LogicalName;
                relationship.MetadataId = Guid.NewGuid();
                SetResponse(relationship, "IsManaged", false);
                var referencing = Entities.Single(entity => entity.LogicalName == relationship.ReferencingEntity);
                var referenced = Entities.Single(entity => entity.LogicalName == relationship.ReferencedEntity);
                SetResponse(referencing, "ManyToOneRelationships",
                    (referencing.ManyToOneRelationships ?? Array.Empty<OneToManyRelationshipMetadata>()).Append(relationship).ToArray());
                SetResponse(referenced, "OneToManyRelationships",
                    (referenced.OneToManyRelationships ?? Array.Empty<OneToManyRelationshipMetadata>()).Append(relationship).ToArray());
                return new CreateOneToManyResponse { Results = { ["AttributeId"] = field.MetadataId!.Value, ["RelationshipId"] = relationship.MetadataId.Value } };
            }
            if (request is UpdateAttributeRequest audit)
            {
                if (OrganizationName == "goodshepherd20")
                {
                    var existing = Entities.Single(entity => entity.LogicalName == audit.EntityName).Attributes
                        .Single(field => field.LogicalName == audit.Attribute.LogicalName);
                    Assert.Equal(existing.GetType(), audit.Attribute.GetType());
                }
                else
                {
                    Assert.True(audit.EntityName is "new_localizedtext" or "new_offeringcategory");
                    Assert.Equal("new_accountid", audit.Attribute.LogicalName);
                }
                Assert.True(audit.Attribute.IsAuditEnabled.Value);
                Assert.Null(audit.Attribute.IsSecured);
                Assert.Null(audit.Attribute.RequiredLevel);
                Assert.Null(audit.Attribute.DisplayName);
                Assert.Null(audit.Attribute.Description);
                var field = Entities.Single(entity => entity.LogicalName == audit.EntityName).Attributes.Single(field => field.LogicalName == audit.Attribute.LogicalName);
                Assert.Equal(field.MetadataId, audit.Attribute.MetadataId);
                Assert.Equal(field.LogicalName, audit.Attribute.LogicalName);
                if (audit.Attribute is LookupAttributeMetadata lookup) Assert.Null(lookup.Targets);
                if (audit.Attribute is StringAttributeMetadata text) Assert.Null(text.MaxLength);
                if (audit.Attribute is MemoAttributeMetadata memo) Assert.Null(memo.MaxLength);
                if (audit.Attribute is IntegerAttributeMetadata integer) Assert.Null(integer.MaxValue);
                if (audit.Attribute is DateTimeAttributeMetadata dateTime)
                {
                    Assert.Null(dateTime.DateTimeBehavior);
                    Assert.Null(dateTime.Format);
                }
                BeforeWrite();
                if (AuditScenario != "lost-update") field.IsAuditEnabled = new BooleanManagedProperty(true);
                AuditUpdates++;
                AuditUpdatedFields.Add(field.LogicalName);
                return new UpdateAttributeResponse();
            }
            if (request is InsertOptionValueRequest addOption)
            {
                BeforeWrite(); Assert.Equal("SpeechMessageCore", addOption.SolutionUniqueName);
                Assert.Equal("new_outboundtask", addOption.EntityLogicalName); Assert.Equal("new_type", addOption.AttributeLogicalName);
                Assert.Equal(100000003, addOption.Value); Assert.Equal("MemberNotifyRelay", Assert.Single(addOption.Label.LocalizedLabels).Label);
                Assert.Equal(1028, Assert.Single(addOption.Label.LocalizedLabels).LanguageCode);
                var field = (PicklistAttributeMetadata)Entities.Single(e => e.LogicalName == addOption.EntityLogicalName).Attributes.Single(f => f.LogicalName == addOption.AttributeLogicalName);
                Assert.DoesNotContain(field.OptionSet.Options, option => option.Value == addOption.Value);
                field.OptionSet.Options.Add(new OptionMetadata(addOption.Label, addOption.Value));
                return new InsertOptionValueResponse { Results = { ["NewOptionValue"] = addOption.Value!.Value } };
            }
            if (request is CreateEntityKeyRequest createKey)
            {
                if (FailKeyCreate) throw new InvalidOperationException("synthetic-key-create-failure");
                BeforeWrite(); Assert.Equal("SpeechMessageCore", createKey.SolutionUniqueName); KeyCreates++;
                var key = createKey.EntityKey; key.MetadataId = Guid.NewGuid(); key.LogicalName = key.SchemaName;
                SetResponse(key, "IsManaged", false);
                SetResponse(key, "EntityKeyIndexStatus", PendingKey ? EntityKeyIndexStatus.Pending : EntityKeyIndexStatus.Active);
                var entity = Entities.Single(entity => entity.LogicalName == createKey.EntityName);
                Assert.All(key.KeyAttributes, name => Assert.Contains(entity.Attributes, field => field.LogicalName == name));
                SetResponse(entity, "Keys", entity.Keys.Append(key).ToArray());
                return new CreateEntityKeyResponse { Results = { ["EntityKeyId"] = key.MetadataId.Value } };
            }
            if (request is AddSolutionComponentRequest include)
            {
                BeforeWrite(); Assert.Equal("SpeechMessageCore", include.SolutionUniqueName);
                Assert.False(include.AddRequiredComponents);
                if (IncludeChildrenThroughRoot && include.ComponentType is 2 or 14)
                {
                    var owner = Entities.Single(entity => entity.Attributes.Any(field => field.MetadataId == include.ComponentId) || entity.Keys.Any(key => key.MetadataId == include.ComponentId));
                    if (rows.Any(row => row.LogicalName == "solutioncomponent" && row.GetAttributeValue<Guid>("objectid") == owner.MetadataId
                        && row.GetAttributeValue<OptionSetValue>("rootcomponentbehavior")?.Value == 0)) return new AddSolutionComponentResponse();
                }
                if (!rows.Any(row => row.LogicalName == "solutioncomponent" && row.GetAttributeValue<Guid>("objectid") == include.ComponentId))
                    rows.Add(new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = include.ComponentId, ["componenttype"] = new OptionSetValue(include.ComponentType) });
                return new AddSolutionComponentResponse();
            }
            if (request is PublishXmlRequest publish)
            {
                BeforeWrite();
                Assert.Contains("<entities>", publish.ParameterXml, StringComparison.Ordinal);
                Assert.DoesNotContain("<all", publish.ParameterXml, StringComparison.OrdinalIgnoreCase);
                Publishes++;
                PublishedEntities = System.Xml.Linq.XDocument.Parse(publish.ParameterXml).Descendants("entity")
                    .Select(item => item.Value).ToArray();
                if (LoseLookupAuditOnPublish)
                    foreach (var field in Entities.Where(entity => entity.LogicalName is "new_localizedtext" or "new_offeringcategory").SelectMany(entity => entity.Attributes).Where(field => field.LogicalName == "new_accountid"))
                        field.IsAuditEnabled = new BooleanManagedProperty(false);
                return new PublishXmlResponse();
            }
            return base.Execute(request);
        }

        /// <summary>
        /// 此 metadata Store 沒有任何 UI 元件；仍嚴格驗兩種正式 UI 欄位／In 範圍與有界查詢，
        /// 不把未知查詢統一回空集合。真正 UI pending／發布副作用由獨立 UiService 測試承擔。
        /// </summary>
        private EntityCollection EmptyUi(QueryExpression query)
        {
            Assert.True(query.EntityName is "systemform" or "savedquery");
            Assert.False(query.ColumnSet.AllColumns);
            var expected = query.EntityName == "systemform"
                ? new[] { "formid", "objecttypecode", "name", "type", "formactivationstate", "ismanaged", "formxml" }
                : new[] { "savedqueryid", "returnedtypecode", "name", "querytype", "isdefault", "statecode", "ismanaged", "fetchxml", "layoutxml" };
            Assert.Equal(expected.Order(StringComparer.Ordinal), query.ColumnSet.Columns.Order(StringComparer.Ordinal));
            Assert.Empty(query.LinkEntities);
            Assert.Empty(query.Criteria.Filters);
            var scope = Assert.Single(query.Criteria.Conditions);
            Assert.Equal(query.EntityName == "systemform" ? "objecttypecode" : "returnedtypecode", scope.AttributeName);
            Assert.Equal(ConditionOperator.In, scope.Operator);
            Assert.InRange(scope.Values.Count, 1, 256);
            Assert.All(scope.Values, value => Assert.Contains(Entities, entity => entity.LogicalName == Assert.IsType<string>(value)));
            Assert.Equal(256, query.PageInfo.Count);
            Assert.Equal(1, query.PageInfo.PageNumber);
            Assert.Single(query.Orders);
            return new EntityCollection();
        }

        /// <summary>每次SDK寫入前確認before snapshot已可完整讀取，證明stream已flush/close；原故障身份不包裝。</summary>
        private void BeforeWrite()
        {
            var paths = System.IO.Directory.GetFiles(directory, "before-metadata.json", SearchOption.AllDirectories);
            Assert.NotEmpty(paths);
            foreach (var path in paths)
                using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.True(file.Length > 0);
            if (WriteFailure is { } failure) throw failure;
            WriteCount++;
        }

        /// <summary>把SDK真參數儲存為下一次RetrieveAllEntities的回應；額外斷言日期與加密欄位，不從產品規則生成期望。</summary>
        private AttributeMetadata Materialize(AttributeMetadata field)
        {
            field.MetadataId = Guid.NewGuid(); field.LogicalName = field.SchemaName; SetResponse(field, "IsManaged", false);
            if (field is DateTimeAttributeMetadata date)
            {
                if (OrganizationName == "goodshepherd20" && date.DateTimeBehavior.Value == "DateOnly")
                {
                    Assert.Equal(DateTimeFormat.DateOnly, date.Format);
                    DateOnlyCreates++;
                }
                else
                {
                    Assert.Equal("UserLocal", date.DateTimeBehavior.Value);
                    Assert.Equal(DateTimeFormat.DateAndTime, date.Format);
                    DateCreates++;
                }
            }
            if (field.LogicalName.EndsWith("encrypted", StringComparison.Ordinal)) { Assert.True(field.IsSecured); SecuredCreates++; }
            return field;
        }
        /// <summary>只在合成DB候選內新增，不允許覆蓋同邏輯名；正式DB同名衝突同樣必須使產品停止。</summary>
        private void AddField(string table, AttributeMetadata field)
        {
            var entity = Entities.Single(entity => entity.LogicalName == table);
            Assert.DoesNotContain(entity.Attributes, existing => existing.LogicalName == field.LogicalName);
            SetResponse(entity, "Attributes", entity.Attributes.Append(field).ToArray());
        }
    }
}
