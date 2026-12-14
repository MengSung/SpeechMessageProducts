/*
 * 檔案整體說明
交易案例須標示 D365WriteReadback，讓唯讀入口只選取無寫入的查詢或結構驗證。
 * 目的與定位：提供 G2-0 已發布的結構、檢視、替代鍵及只新增匯出驗收。
 * 主要功能與流程：由部署工具的唯讀 verify 檢查組織與檢視。兩份本機中繼資料匯出
 * 另核對同一個測試複本與所有既有定義，並要求 phase 10 宣告全部存在、選項集合完全相同、
 * 十個替代鍵都已啟用。CR-B-012 另驗證既有 CareLog 只增加原操作欄與一把教會範圍鍵。先行欄與 G1 參照診斷另比對已發布與未發布的指定元件純值，供離線重播。資料庫拒重
 * 測試另用同一交易建立對照與故障列，交易最後清理自己的合成列。
 * 使用邊界與維護：固定 goodshepherd20。SDK 工作階段由部署工具或資料讀回基底釋放；
 * SDK 呼叫有逾時，發生不明回應時只確認原候選主鍵，不重送。匯出只包含純結構，
 * 檔案解析的串流由既有有界讀取器擁有，測試的資料、候選及資源不跨案例保留。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>只有明示選取 G1-7 時才執行 CX-008 唯讀核對。</summary>
public sealed class Cx008ReadbackFactAttribute : FactAttribute
{
    /// <summary>一般方案測試不會嘗試讀取測試複本或清冊。</summary>
    public Cx008ReadbackFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != "G1-7")
            Skip = "CX-008 readback requires GS2_D365_READBACK=G1-7.";
    }
}

/// <summary>僅於 G1-7 明確啟用時讀回線 B 已交接的測試教會與 F8 權限範圍。</summary>
public sealed class Cx008ReadbackTests
{
    /// <summary>核對測試教會、角色、指派與索引。缺管理員資格的結果只輸出本地計數，不寫 D365。</summary>
    [Cx008ReadbackFact]
    [Trait("Category", "LiveGS2")]
    [Trait("WP", "G1-7")]
    public void Cx008_AdminScope_ReadOnly() =>
        Gs2ReadbackTestBase.Run("goodshepherd20", probe => Console.WriteLine(probe.CaptureCx008Scope()), "G1-7");
}

/// <summary>將 G2-0 實機案例的啟用條件與 xUnit 發現階段綁在一起。</summary>
public sealed class G2ReadbackTheoryAttribute : TheoryAttribute
{
    /// <summary>只有明示選取 G2-0 時才將案例列為可執行。</summary>
    public G2ReadbackTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != "G2-0")
            Skip = "G2-0 readback requires GS2_D365_READBACK=G2-0.";
    }
}

/// <summary>CR-B-012 結構讀回只在命令列明確選取該變更單時啟用。</summary>
public sealed class Crb012ReadbackFactAttribute : FactAttribute
{
    /// <summary>一般 Release 測試預設跳過，不會建立 D365 連線。</summary>
    public Crb012ReadbackFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != "CR-B-012")
            Skip = "CR-B-012 readback requires GS2_D365_READBACK=CR-B-012.";
    }
}

/// <summary>以核定測試複本的已發布中繼資料及獨立合成交易完成 G2-0 驗收。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Category", "Live3P")]
[Trait("WP", "G2-0")]
public sealed class G2ReadbackTests
{
    private const string Organization = "goodshepherd20";
    private const string WorkPackage = "G2-0";
    private static readonly string[] Crb012CareLogKeyAttributes = ["new_operationid", "new_tenantid"];

    /// <summary>以單次唯讀 SDK lease 驗證 CR-B-012 欄位、Owner／Audit 與新 Active key。</summary>
    [Crb012ReadbackFact]
    [Trait("Category", "LiveGS2")]
    [Trait("Category", "Live3P")]
    [Trait("Kind", "D365Readback")]
    [Trait("WP", "G2-3")]
    public void CRB012_CareLog_OriginalOperationId_ReadsBackExactPublishedContract() =>
        Gs2ReadbackTestBase.Run(Organization, probe =>
        {
            var metadata = probe.ReadMetadata("new_carelog");
            if (metadata.PrimaryIdAttribute != "new_carelogid" || metadata.PrimaryNameAttribute != "new_name" ||
                metadata.OwnershipType != OwnershipTypes.UserOwned || metadata.IsAuditEnabled?.Value != true ||
                metadata.IsOptimisticConcurrencyEnabled != true)
                throw new InvalidDataException("CR-B-012 CareLog entity contract mismatch.");

            var operation = metadata.Attributes?.Where(attribute => attribute.LogicalName == "new_operationid")
                .Take(2).ToArray();
            if (operation is not [StringAttributeMetadata { MaxLength: 36, IsValidForCreate: true,
                    RequiredLevel.Value: AttributeRequiredLevel.ApplicationRequired }])
                throw new InvalidDataException("CR-B-012 CareLog operation field mismatch.");

            var key = metadata.Keys?.Where(candidate => candidate.LogicalName == "new_ak_carelog_operation")
                .Take(2).ToArray();
            if (key is not [EntityKeyMetadata { EntityKeyIndexStatus: EntityKeyIndexStatus.Active } active] ||
                active.KeyAttributes is not { Length: 2 } attributes ||
                !attributes.Order(StringComparer.Ordinal).SequenceEqual(["new_operationid", "new_tenantid"], StringComparer.Ordinal))
                throw new InvalidDataException("CR-B-012 CareLog alternate key mismatch.");
        }, "G2-3");

    /// <summary>
    /// 唯讀核對六個先行欄在兩個 SDK 來源相同，並保存各欄位正式身分、序號及已發布純值。
    /// 任何來源漂移或欄位遺漏即停止取證，不以單一回應填補另一來源。
    /// </summary>
    [G2ReadbackTheory]
    [InlineData("10-key-columns")]
    [Trait("Kind", "D365Readback")]
    public void KeyColumnServerDefaults_ReadOnly(string phase)
    {
        Assert.Equal(G2KeyColumnPhase.Option, phase);
        Gs2ReadbackTestBase.Run(Organization, probe => Console.WriteLine(probe.CaptureKeyColumnDefaults()), WorkPackage);
    }

    /// <summary>
    /// 唯讀保存本測試複本既有 G1 的日期、整數、局部選項、雙端查閱、衍生欄與鍵之 SDK 形狀。
    /// 固定名稱任一缺漏或已／未發布有差異即拒絕產生回執；不執行任何建立或發布要求。
    /// </summary>
    [G2ReadbackTheory]
    [InlineData("10")]
    [Trait("Kind", "D365Readback")]
    public void ReferenceServerDefaults_ReadOnly(string phase)
    {
        Assert.Equal(G2ProductPhase.Option, phase);
        Gs2ReadbackTestBase.Run(Organization, probe => Console.WriteLine(probe.CaptureG2ReferenceDefaults()), WorkPackage);
    }

    /// <summary>沿用正式 verify 檢查當前已發布結構、六份公用檢視的正規化 XML、成員及 Active 鍵。</summary>
    /// <param name="phase">固定 phase 10，防止測試誤用預設 phase 9。</param>
    [G2ReadbackTheory]
    [InlineData("10")]
    [Trait("Kind", "D365Readback")]
    public void Schema_Verify_NoDrift_And_View_Hash_Matches(string phase)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var configuration = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
        using var configurationOwner = (IDisposable)configuration;
        var connector = new UserSecretsOrganizationConnector(configuration);
        using var output = new StringWriter();
        var exit = DeploymentCli.Run(["verify", "--org", Organization, "--phase", phase],
            connector, output, _ => { }, cancellationToken: deadline.Token);
        Assert.Equal(0, exit);
    }

    /// <summary>同一複本的兩份完整匯出需保留所有原定義，並證明核定的 G2 新表與新索引確實出現。</summary>
    /// <param name="phase">只接受核定的 phase 10。</param>
    [G2ReadbackTheory]
    [InlineData("10")]
    [Trait("Kind", "D365Readback")]
    public void Schema_AddOnly_BeforeAfterExport(string phase)
    {
        var before = Environment.GetEnvironmentVariable("GS2_D365_EXPORT_BEFORE");
        var after = Environment.GetEnvironmentVariable("GS2_D365_EXPORT_AFTER");
        Assert.Equal(G2ProductPhase.Option, phase);
        if (string.IsNullOrWhiteSpace(before) || string.IsNullOrWhiteSpace(after) ||
            Path.GetFullPath(before).Equals(Path.GetFullPath(after),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("G2 phase requires separate before and after metadata exports.");
        var definition = SchemaFiles.LoadG2ProductPhase(DeploymentCli.FindRepositoryRoot());
        VerifyExport(definition, SchemaFiles.ReadBeforeSnapshot(before), SchemaFiles.ReadBeforeSnapshot(after));
    }

    /// <summary>獨立以現有只新增比較核對原定義，再驗完整 phase 10 的實體、欄位、精確選項及十一組索引。</summary>
    internal static void VerifyExport(SchemaDefinition definition, SchemaSnapshot before, SchemaSnapshot after)
    {
        RequireExport(HasSameScope(before, after), "G2 export organization scope");
        SchemaAddOnlyReadbackTests.Compare(before, after);
        var planned = SchemaPlanner.Create(definition, after, DateTimeOffset.UnixEpoch);
        RequireExport(planned.Operations.Count == 0 && planned.PendingKeys.Count == 0,
            "G2 published metadata and active indexes");
        var oldTables = before.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        var expectedNew = definition.Entities.Where(entity => entity.IsNew).Select(entity => entity.LogicalName)
            .ToHashSet(StringComparer.Ordinal);
        var actualNew = after.Entities.Where(entity => !oldTables.ContainsKey(entity.LogicalName))
            .Select(entity => entity.LogicalName).ToHashSet(StringComparer.Ordinal);
        RequireExport(expectedNew.SetEquals(actualNew), "G2 exact added tables");

        var published = after.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        foreach (var entity in definition.Entities)
        {
            var observed = published[entity.LogicalName];
            foreach (var field in entity.Fields.Where(field => field.Type == "choice"))
            {
                var actual = observed.Fields.Single(item => item.LogicalName == field.LogicalName);
                RequireExport(actual.ChoiceIsGlobal == false &&
                    actual.Options.Order().SequenceEqual(field.Options.Select(option => option.Value).Order()),
                    "G2 exact local choices: " + entity.LogicalName + "." + field.LogicalName);
            }
            if (oldTables.TryGetValue(entity.LogicalName, out var prior))
                RequireExport(!entity.Keys.Any(key => prior.Keys.Any(old => old.LogicalName == key.LogicalName)),
                    "G2 alternate keys added by the batch: " + entity.LogicalName);
        }
    }

    /// <summary>核對已完成 G2-0 後的 CR-B-012 增量，只准新增 CareLog 原操作欄及其 Active 鍵。</summary>
    internal static void VerifyCareLogOperationAddOnly(SchemaSnapshot before, SchemaSnapshot after)
    {
        RequireExport(HasSameScope(before, after), "CR-B-012 export organization scope");
        SchemaAddOnlyReadbackTests.Compare(before, after);
        var beforeByName = before.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        var afterByName = after.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        RequireExport(beforeByName.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(afterByName.Keys),
            "CR-B-012 must not add or remove entities");

        foreach (var prior in before.Entities)
        {
            var current = afterByName[prior.LogicalName];
            var oldFields = prior.Fields.Select(field => field.LogicalName).ToHashSet(StringComparer.Ordinal);
            var newFields = current.Fields.Select(field => field.LogicalName).ToHashSet(StringComparer.Ordinal);
            var oldKeys = prior.Keys.Select(key => key.LogicalName).ToHashSet(StringComparer.Ordinal);
            var newKeys = current.Keys.Select(key => key.LogicalName).ToHashSet(StringComparer.Ordinal);
            if (prior.LogicalName != "new_carelog")
            {
                RequireExport(oldFields.SetEquals(newFields) && oldKeys.SetEquals(newKeys),
                    "CR-B-012 may not change another table: " + prior.LogicalName);
                continue;
            }

            RequireExport(prior.PrimaryId == "new_carelogid" && current.PrimaryId == prior.PrimaryId &&
                prior.PrimaryName == "new_name" && current.PrimaryName == prior.PrimaryName &&
                prior.Ownership == "UserOwned" && current.Ownership == prior.Ownership &&
                prior.Audit == true && current.Audit == prior.Audit &&
                prior.OptimisticConcurrency == true && current.OptimisticConcurrency == prior.OptimisticConcurrency,
                "CR-B-012 must preserve the CareLog entity contract");
            RequireExport(!oldFields.Contains("new_operationid") &&
                newFields.SetEquals(oldFields.Append("new_operationid")),
                "CR-B-012 must add only new_carelog.new_operationid");
            var operation = current.Fields.Single(field => field.LogicalName == "new_operationid");
            RequireExport(operation.Type == "string" && operation.MaxLength == 36 &&
                operation.Required == "ApplicationRequired", "CR-B-012 original operation field contract");
            RequireExport(!oldKeys.Contains("new_ak_carelog_operation") &&
                newKeys.SetEquals(oldKeys.Append("new_ak_carelog_operation")),
                "CR-B-012 must add only the approved CareLog alternate key");
            var key = current.Keys.Single(item => item.LogicalName == "new_ak_carelog_operation");
            RequireExport(key.Status == "Active" && key.Attributes.Order(StringComparer.Ordinal)
                .SequenceEqual(Crb012CareLogKeyAttributes.Order(StringComparer.Ordinal)),
                "CR-B-012 CareLog alternate key must be Active and tenant scoped");

            var addedComponents = after.Components.Where(component => before.Components.All(old => old.Id != component.Id)).ToArray();
            RequireExport(addedComponents.Length == 2 && addedComponents.Any(component => component.Type == 2 &&
                    component.ObjectId == operation.Id) && addedComponents.Any(component => component.Type == 14 &&
                    component.ObjectId == key.Id), "CR-B-012 may add only the field and alternate-key solution components");
        }
    }

    /// <summary>確保兩個匯出都屬於 G2 固定複本，詳細組織 GUID 由規劃器依基線核對。</summary>
    private static bool HasSameScope(SchemaSnapshot before, SchemaSnapshot after) =>
        before.Organization == Organization && after.Organization == Organization &&
        before.OrganizationId != Guid.Empty && before.OrganizationId == after.OrganizationId;

    /// <summary>只以固定測試契約描述匯出不一致，避免輸出原始序列化內容。</summary>
    private static void RequireExport(bool condition, string contract)
    {
        if (!condition) throw new InvalidDataException(contract);
    }

    /// <summary>三個教會業務表皆驗已發布必填查閱、UserOwned、稽核及限制刪除的關聯。</summary>
    /// <param name="table">G2-0 新增的教會業務表。</param>
    [G2ReadbackTheory]
    [InlineData("new_caretask")]
    [InlineData("new_carelog")]
    [InlineData("new_greetinglog")]
    [Trait("Kind", "D365Readback")]
    public void Tenant_Lookup_Required(string table) =>
        Gs2ReadbackTestBase.Run(Organization, probe =>
        {
            var metadata = probe.ReadMetadata(table);
            Gs2ReadbackTestBase.Require(metadata.OwnershipType == OwnershipTypes.UserOwned &&
                metadata.IsAuditEnabled?.Value == true, "published tenant ownership and audit");
            var lookup = metadata.Attributes.SingleOrDefault(attribute => attribute.LogicalName == "new_tenantid");
            Gs2ReadbackTestBase.Require(lookup is LookupAttributeMetadata
            {
                MetadataId: { } id, IsValidForCreate: true, Targets: ["account"],
                RequiredLevel.Value: AttributeRequiredLevel.ApplicationRequired, IsAuditEnabled.Value: true
            } && id != Guid.Empty, "published ApplicationRequired audited tenant lookup");
            var relationship = metadata.ManyToOneRelationships?.SingleOrDefault(item =>
                item.ReferencingEntity == table && item.ReferencingAttribute == "new_tenantid");
            Gs2ReadbackTestBase.Require(relationship is
            {
                ReferencedEntity: "account", CascadeConfiguration.Delete: CascadeType.Restrict
            }, "published restricted tenant deletion");
        }, WorkPackage);

    /// <summary>每組索引都有獨立資料交易，只接受第三列在目標位置遭唯一鍵拒絕。</summary>
    /// <param name="table">核定的單一測試表。</param>
    /// <param name="indexName">此表的 phase 10 正式替代鍵。</param>
    /// <param name="varyingColumn">正向控制只改這個鍵欄，其他鍵欄與首列相同。</param>
    [G2ReadbackTheory]
    [InlineData("new_present_record", "new_ak_presentrecord_dedupe", "new_dedupekey")]
    [InlineData("new_group_present_weekly_report", "new_ak_groupweekly_dedupe", "new_dedupekey")]
    [InlineData("new_registration_form", "new_ak_registration_dedupe", "new_dedupekey")]
    [InlineData("new_fee", "new_ak_fee_orderno", "new_merchantorderno")]
    [InlineData("new_dedication", "new_ak_dedication_orderno", "new_merchantorderno")]
    [InlineData("new_dedication_booking", "new_ak_dedicationbooking_orderno", "new_merchantorderno")]
    [InlineData("new_caretask", "new_ak_caretask", "new_triggerweek")]
    [InlineData("new_greetinglog", "new_ak_greetinglog", "new_year")]
    [InlineData("new_verse", "new_ak_verse", "new_code")]
    [Trait("Kind", "D365WriteReadback")]
    public void Key_Duplicate_Rejected(string table, string indexName, string varyingColumn)
    {
        var definition = SchemaFiles.LoadG2ProductPhase(DeploymentCli.FindRepositoryRoot());
        var entity = definition.Entities.Single(item => item.LogicalName == table);
        var key = entity.Keys.Single(item => item.LogicalName == indexName);
        Gs2ReadbackTestBase.Run(Organization, probe =>
        {
            var metadata = probe.ReadMetadata(table);
            var active = metadata.Keys?.SingleOrDefault(item => item.LogicalName == indexName);
            Gs2ReadbackTestBase.Require(active?.MetadataId is { } id && id != Guid.Empty &&
                active.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
                active.KeyAttributes.Order(StringComparer.Ordinal).SequenceEqual(key.Attributes.Order(StringComparer.Ordinal)),
                "published active alternate key and exact columns");
            var tenantCode = table == "new_verse" ? null : probe.FindUnusedTenantCodes(1)[0];
            var (candidates, transaction, duplicateIndex) = BuildKeyTransaction(table, tenantCode, key, varyingColumn);
            probe.ExecuteSelfCleaning(candidates, transaction,
                _ => throw new InvalidOperationException("Duplicate alternate key was accepted."),
                error => IsDuplicateFault(error, duplicateIndex));
        }, WorkPackage);
    }

    /// <summary>在同一交易中清理第一個測試教會，透過精確主鍵確認另一教會的證據仍然存在，再清理第二方。</summary>
    /// <param name="table">有必填教會查閱的 G2 關懷任務表。</param>
    [G2ReadbackTheory]
    [InlineData("new_caretask")]
    [Trait("Kind", "D365WriteReadback")]
    public void TestTenant_Cleanup_ExactlyThisTenant(string table) =>
        Gs2ReadbackTestBase.Run(Organization, probe =>
        {
            var codes = probe.FindUnusedTenantCodes(2);
            var firstTenant = TestAccount(codes[0]);
            var secondTenant = TestAccount(codes[1]);
            var firstContact = TestContact(firstTenant);
            var secondContact = TestContact(secondTenant);
            var first = KeyRow(table, firstTenant, firstContact, null);
            var second = KeyRow(table, secondTenant, secondContact, null);
            Entity[] candidates = [firstTenant, firstContact, first, secondTenant, secondContact, second];
            var transaction = new ExecuteTransactionRequest { Requests = [], ReturnResponses = true };
            foreach (var row in candidates) transaction.Requests.Add(Create(row));
            foreach (var row in new[] { first, firstContact, firstTenant })
                transaction.Requests.Add(new DeleteRequest { Target = row.ToEntityReference() });
            var readIndex = transaction.Requests.Count;
            transaction.Requests.Add(new RetrieveMultipleRequest
            {
                Query = Gs2ReadbackTestBase.ExactIds(table, table + "id", [first.Id, second.Id], "new_tenantid")
            });
            foreach (var row in new[] { second, secondContact, secondTenant })
                transaction.Requests.Add(new DeleteRequest { Target = row.ToEntityReference() });
            probe.ExecuteSelfCleaning(candidates, transaction, response =>
            {
                var replies = Assert.IsType<ExecuteTransactionResponse>(response).Responses;
                Assert.Equal(transaction.Requests.Count, replies.Count);
                var observation = Assert.IsType<RetrieveMultipleResponse>(replies[readIndex]).EntityCollection;
                Assert.False(observation.MoreRecords);
                var surviving = Assert.Single(observation.Entities);
                Assert.Equal(second.Id, surviving.Id);
                Assert.Equal(secondTenant.ToEntityReference(), surviving.GetAttributeValue<EntityReference>("new_tenantid"));
            });
        }, WorkPackage);

    /// <summary>CR-B-012 唯讀讀回 CareLog 的欄位、擁有權、稽核與唯一鍵，並確認同教會原操作拒重。</summary>
    [Crb012ReadbackFact]
    [Trait("Category", "LiveGS2")]
    [Trait("Category", "Live3P")]
    [Trait("Kind", "D365WriteReadback")]
    [Trait("WP", "G2-3")]
    public void CRB012_CareLog_ActiveOperationKey_RejectsSameTenantDuplicate()
    {
        var definition = SchemaFiles.LoadG2ProductPhase(DeploymentCli.FindRepositoryRoot());
        var entity = definition.Entities.Single(row => row.LogicalName == "new_carelog");
        var key = entity.Keys.Single(row => row.LogicalName == "new_ak_carelog_operation");
        Gs2ReadbackTestBase.Run(Organization, probe =>
        {
            var metadata = probe.ReadMetadata("new_carelog");
            Gs2ReadbackTestBase.Require(metadata.OwnershipType == OwnershipTypes.UserOwned &&
                metadata.IsAuditEnabled?.Value == true && metadata.IsOptimisticConcurrencyEnabled == true &&
                metadata.PrimaryIdAttribute == "new_carelogid" && metadata.PrimaryNameAttribute == "new_name",
                "published CareLog UserOwned audited entity and identity");
            var operation = metadata.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == "new_operationid");
            Gs2ReadbackTestBase.Require(operation is StringAttributeMetadata
            {
                MaxLength: 36, IsValidForCreate: true,
                RequiredLevel.Value: AttributeRequiredLevel.ApplicationRequired, IsAuditEnabled.Value: true
            }, "published required audited CareLog original operation field");
            var tenant = metadata.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == "new_tenantid");
            Gs2ReadbackTestBase.Require(tenant is LookupAttributeMetadata
            {
                IsValidForCreate: true, Targets: ["account"],
                RequiredLevel.Value: AttributeRequiredLevel.ApplicationRequired
            }, "published required CareLog tenant lookup");
            var active = metadata.Keys?.SingleOrDefault(candidate => candidate.LogicalName == key.LogicalName);
            Gs2ReadbackTestBase.Require(active?.MetadataId is { } id && id != Guid.Empty &&
                active.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
                active.KeyAttributes.Order(StringComparer.Ordinal).SequenceEqual(key.Attributes.Order(StringComparer.Ordinal)),
                "published active CR-B-012 CareLog tenant-operation key");

            var code = probe.FindUnusedTenantCodes(1)[0];
            var (candidates, transaction, duplicateIndex) = BuildKeyTransaction("new_carelog", code, key, "new_operationid");
            probe.ExecuteSelfCleaning(candidates, transaction,
                _ => throw new InvalidOperationException("CR-B-012 same-tenant duplicate was accepted."),
                error => IsDuplicateFault(error, duplicateIndex));
        }, "G2-3");
    }

    /// <summary>以同組織前後匯出精確驗證 CR-B-012 的 CareLog 只新增欄位與唯一鍵。</summary>
    [Crb012ReadbackFact]
    [Trait("Category", "LiveGS2")]
    [Trait("Category", "Live3P")]
    [Trait("Kind", "D365Readback")]
    [Trait("WP", "G2-3")]
    public void CRB012_CareLog_BeforeAfterExport_IsExactAddOnly()
    {
        var before = Environment.GetEnvironmentVariable("GS2_D365_EXPORT_BEFORE");
        var after = Environment.GetEnvironmentVariable("GS2_D365_EXPORT_AFTER");
        if (string.IsNullOrWhiteSpace(before) || string.IsNullOrWhiteSpace(after) ||
            Path.GetFullPath(before).Equals(Path.GetFullPath(after),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("CR-B-012 requires separate before and after metadata exports.");
        VerifyCareLogOperationAddOnly(SchemaFiles.ReadBeforeSnapshot(before), SchemaFiles.ReadBeforeSnapshot(after));
    }

    /// <summary>十一組合成列各自具備固定依賴、不同正式主鍵與只在同一交易生效的精確清理。</summary>
    internal static (IReadOnlyList<Entity> Candidates, ExecuteTransactionRequest Transaction, int DuplicateIndex)
        BuildKeyTransaction(string table, string? tenantCode, SchemaKey key, string varyingColumn)
    {
        var candidates = new List<Entity>(6);
        var tenant = tenantCode is null ? null : TestAccount(tenantCode);
        if (tenant is not null) candidates.Add(tenant);
        Entity? contact = null;
        if (table is "new_present_record" or "new_registration_form" or "new_caretask" or "new_greetinglog" or "new_carelog")
        {
            contact = TestContact(tenant!);
            candidates.Add(contact);
        }
        Entity? careTask = null;
        if (table == "new_carelog")
        {
            careTask = new Entity("new_caretask", Guid.NewGuid())
            {
                ["new_name"] = Marker(),
                ["new_tenantid"] = tenant!.ToEntityReference(),
                ["new_contactid"] = contact!.ToEntityReference(),
                ["new_reason"] = new OptionSetValue(100000000),
                ["new_triggerweek"] = "2026-W01"
            };
            candidates.Add(careTask);
        }
        Entity? card = null;
        if (table == "new_registration_form")
        {
            card = new Entity("new_roll_card", Guid.NewGuid())
            {
                ["new_name"] = Marker(),
                ["new_contact_student_roll_card"] = contact!.ToEntityReference(),
                ["new_arrive_at"] = new OptionSetValue(100000000),
                ["new_student_id"] = Unique()[..12]
            };
            candidates.Add(card);
        }

        var control = KeyRow(table, tenant, contact, card, careTask, control: true);
        var first = KeyRow(table, tenant, contact, card, careTask);
        var duplicate = KeyRow(table, tenant, contact, card, careTask);
        Gs2ReadbackTestBase.Require(key.Attributes.Contains(varyingColumn, StringComparer.Ordinal), "control belongs to target key");
        foreach (var column in key.Attributes)
        {
            duplicate[column] = first[column];
            if (column != varyingColumn) control[column] = first[column];
        }
        Gs2ReadbackTestBase.Require(!Equals(first[varyingColumn], control[varyingColumn]), "independent first and control key");
        candidates.AddRange([control, first, duplicate]);
        var transaction = new ExecuteTransactionRequest { Requests = [], ReturnResponses = false };
        foreach (var row in candidates)
            transaction.Requests.Add(Create(row));
        for (int index = candidates.Count - 1; index >= 0; index--)
            transaction.Requests.Add(new DeleteRequest { Target = candidates[index].ToEntityReference() });
        return (candidates, transaction, candidates.Count - 1);
    }

    /// <summary>只接受伺服器交易中重複候選的唯一鍵錯誤，前段控制與任何其他拒絕都不能當作通過。</summary>
    internal static bool IsDuplicateFault(Exception error, int index) =>
        error is FaultException<OrganizationServiceFault>
        {
            Detail: ExecuteTransactionFault { ErrorCode: unchecked((int)0x80060892) or unchecked((int)0x80040237) } fault
        } && fault.FaultedRequestIndex == index;

    /// <summary>建立合法固定表的合成欄位，參照只可來自同一交易的測試身份。</summary>
    private static Entity KeyRow(string table, Entity? tenant, Entity? contact, Entity? card, Entity? careTask = null,
        bool control = false)
    {
        var row = new Entity(table, Guid.NewGuid()) { ["new_name"] = Marker() };
        switch (table)
        {
            case "new_present_record":
                row["new_contact_new_present_record"] = contact!.ToEntityReference();
                row["new_dedupekey"] = Unique();
                break;
            case "new_group_present_weekly_report":
                row["new_dedupekey"] = Unique();
                break;
            case "new_registration_form":
                row["new_contact_student_registration_form"] = contact!.ToEntityReference();
                row["new_new_roll_card_new_registration_fo"] = card!.ToEntityReference();
                row["new_semester"] = new OptionSetValue(100000000);
                row["new_student_id"] = card.GetAttributeValue<string>("new_student_id");
                row["new_dedupekey"] = Unique();
                break;
            case "new_fee":
            case "new_dedication":
            case "new_dedication_booking":
                row["new_merchantorderno"] = "GS2" + Unique();
                break;
            case "new_caretask":
                row["new_tenantid"] = tenant!.ToEntityReference();
                row["new_contactid"] = contact!.ToEntityReference();
                row["new_reason"] = new OptionSetValue(100000000);
                row["new_triggerweek"] = control ? "2026-W02" : "2026-W01";
                break;
            case "new_greetinglog":
                row["new_tenantid"] = tenant!.ToEntityReference();
                row["new_contactid"] = contact!.ToEntityReference();
                row["new_eventtype"] = new OptionSetValue(100000000);
                row["new_year"] = control ? 2027 : 2026;
                break;
            case "new_carelog":
                row["new_tenantid"] = tenant!.ToEntityReference();
                row["new_caretaskid"] = careTask!.ToEntityReference();
                row["new_operationid"] = Guid.NewGuid().ToString("D");
                break;
            case "new_verse":
                row["new_code"] = "GS2" + Unique()[..17];
                break;
            case "new_gs2weeklysnapshot":
                row["new_tenantid"] = tenant!.ToEntityReference();
                row["new_weekkey"] = control ? "20260104" : "20260111";
                row["new_version"] = 1L;
                row["new_payload"] = "{\"rows\":[]}";
                row["new_expiresweek"] = "20270111";
                row["new_retentionstatus"] = new OptionSetValue(100000000);
                break;
            default:
                throw new InvalidDataException("Unknown G2 alternate key fixture table.");
        }
        return row;
    }

    /// <summary>只在自清理交易短暫存在的本線測試教會，使用旗標與預留代碼。</summary>
    private static Entity TestAccount(string code) => new("account", Guid.NewGuid())
    {
        ["name"] = Marker(),
        ["new_tenantcode"] = code,
        ["new_istenant"] = new OptionSetValue(100000001),
        ["new_istesttenant"] = new OptionSetValue(100000001)
    };

    /// <summary>候選會友只使用本次交易建立的正式測試教會參照。</summary>
    private static Entity TestContact(Entity tenant) => new("contact", Guid.NewGuid())
    {
        ["lastname"] = Marker(),
        ["parentcustomerid"] = tenant.ToEntityReference()
    };

    /// <summary>隔離應用層的選擇性重複偵測，讓案例驗證資料庫替代鍵。</summary>
    private static CreateRequest Create(Entity row) => new()
    {
        Target = row,
        Parameters = { ["SuppressDuplicateDetection"] = true }
    };

    /// <summary>供精確候選證據使用的合成名稱，與真實資料無關。</summary>
    private static string Marker() => "GS2-G2-0-" + Unique();

    /// <summary>以完整合成 GUID 產生唯一字串，不使用現有業務資料或僅靠顯示名識別。</summary>
    private static string Unique() => Guid.NewGuid().ToString("N");
}
