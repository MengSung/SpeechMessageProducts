/*
檔案整體說明
目的與定位：驗證 CR-A-015 試用生命週期持久化結構只在獨立 goodshepherd20 phase 中定義，並保留原 G4-0 lifecycle 選項契約。
主要功能與流程：讀取版控 schema 候選，精確核對 account 業務世代欄及五個 UserOwned／Audit／樂觀並行旁表、正式主鍵、必填欄位和 Active key 欄序；再破壞世代或資源身份鍵以確認 schema validator 在部署前失敗關閉。
依賴與範圍：使用真實 SchemaFiles parser／validator 與純 SDK metadata builder，不建立 connector、不呼叫服務、不碰 D365；合成輸入只用於結構與型別驗證。
不變條件：既有 account 欄鍵與原 `12-lifecycle` 選項範圍不能因新增 G4-2 phase 而放寬；所有跨程序 operation／generation／resource identity 必須由正式唯一鍵承載。
故障注入與決定性斷言：以缺少世代／實體身份鍵的純值變體及錯誤組織名稱注入越界，斷言 strict validator 拋出受控拒絕；正向斷言逐欄核對 account String(19)、五表 Owner／Audit／Concurrency 與每把 key 的精確欄序。
測試依賴與清理：只使用版控 JSON、SchemaFiles parser／validator 與記憶體中的 record copy，不建立 connector、不呼叫 SDK、不碰 D365；沒有暫存資料、背景工作或需跨案例清理的共享狀態。
資源與失敗處理：任何缺欄、鍵序漂移或不合規 phase 都必須在 CLI 連線前拒絕，測試不把解析成功當成部署、發布或實機讀回證據。
維護與驗證：本檔的離線正向、負向案例只驗證 parser 與 validator 契約；新增欄鍵時必須同步更新獨立期待值與這份說明，不得用執行中的 schema 自我產生唯一 oracle。
*/
using System;
using System.IO;
using System.Linq;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>保護 CR-A-015 與既有 G4-0 lifecycle 選項互相隔離的 schema 載入及驗證契約。</summary>
public sealed class G4LifecyclePersistenceTests
{
    /// <summary>核對新增 phase 只包含一個 nullable String(19) 世代欄及五張精確的稽核生命週期表。</summary>
    [Fact]
    public void CheckedInLifecyclePersistenceDefinition_HasExactOwnersFieldsAndKeys()
    {
        var repository = DeploymentCli.FindRepositoryRoot();
        var definition = SchemaFiles.LoadG4LifecyclePersistencePhase(repository, "goodshepherd20");

        Assert.Equal(G4ProductPhase.LifecyclePersistenceScope, definition.PhaseScope);
        Assert.Equal(12, definition.ActivePhase);
        Assert.Equal(6, definition.Entities.Count);

        var account = Assert.Single(definition.Entities.Where(entity => entity.LogicalName == "account"));
        var generation = Assert.Single(account.Fields);
        Assert.Equal("new_trialgeneration", generation.LogicalName);
        Assert.Equal("string", generation.Type);
        Assert.Equal(19, generation.MaxLength);
        Assert.False(generation.Required);
        Assert.Empty(account.Keys);

        var tables = definition.Entities.Where(entity => entity.IsNew).ToDictionary(entity => entity.LogicalName);
        Assert.Equal(5, tables.Count);
        foreach (var table in tables.Values)
        {
            foreach (var version in table.Fields.Where(field =>
                field.LogicalName is "new_generation" or "new_fence"))
            {
                Assert.Equal("string", version.Type);
                Assert.Equal(19, version.MaxLength);
            }
            Assert.Equal("UserOwned", table.OwnershipType);
            Assert.True(table.Audit);
            Assert.True(table.OptimisticConcurrency);
            Assert.Contains(table.Fields, field => field.LogicalName == table.PrimaryName &&
                field.Type == "string" && field.Required);
        }

        AssertKey(tables["new_gs2trialclaim"], "new_ak_gs2trialclaim_scope",
            "new_tenantid", "new_trialid", "new_generation");
        AssertKey(tables["new_gs2trialclaim"], "new_ak_gs2trialclaim_operation",
            "new_tenantid", "new_operationid");
        AssertKey(tables["new_gs2cleanupresource"], "new_ak_gs2cleanupresource_resource",
            "new_tenantid", "new_trialid", "new_generation", "new_resourcekind", "new_entitylogicalname", "new_resourceid");
        AssertKey(tables["new_gs2menuswap"], "new_ak_gs2menuswap_trialgeneration",
            "new_tenantid", "new_trialid", "new_generation");
        AssertKey(tables["new_gs2trialjob"], "new_ak_gs2trialjob_scope",
            "new_tenantid", "new_trialid", "new_generation", "new_jobkind");
        AssertKey(tables["new_gs2trialjob"], "new_ak_gs2trialjob_jobkey",
            "new_tenantid", "new_jobkey");
        AssertKey(tables["new_gs2lifecycleincident"], "new_ak_gs2lifecycleincident_key",
            "new_tenantid", "new_incidentkey");
    }

    /// <summary>世代 claim 或資源鍵失去其版本／實體身份時，schema 驗證必須先於任何連線拒絕。</summary>
    [Theory]
    [InlineData("claim-generation")]
    [InlineData("cleanup-entity")]
    public void LifecyclePersistenceDefinition_RejectsIncompleteIdentityKeys(string mutation)
    {
        var repository = DeploymentCli.FindRepositoryRoot();
        var definition = SchemaFiles.LoadG4LifecyclePersistencePhase(repository, "goodshepherd20");
        var entityName = mutation == "claim-generation" ? "new_gs2trialclaim" : "new_gs2cleanupresource";
        var keyName = mutation == "claim-generation"
            ? "new_ak_gs2trialclaim_scope"
            : "new_ak_gs2cleanupresource_resource";
        var entity = definition.Entities.Single(item => item.LogicalName == entityName);
        var key = entity.Keys.Single(item => item.LogicalName == keyName);
        var alteredKey = key with
        {
            Attributes = key.Attributes.Where(attribute =>
                mutation == "claim-generation" ? attribute != "new_generation" : attribute != "new_entitylogicalname").ToArray()
        };
        var alteredEntity = entity with
        {
            Keys = entity.Keys.Select(item => item.LogicalName == keyName ? alteredKey : item).ToArray()
        };
        var altered = definition with
        {
            Entities = definition.Entities.Select(item => item.LogicalName == entityName ? alteredEntity : item).ToArray()
        };

        Assert.ThrowsAny<Exception>(() => G4ProductPhase.RequireLifecyclePersistenceScope(altered));
    }

    /// <summary>旁表少欄或多出未核定欄時，phase精確欄位清冊必須在plan建立前拒絕。</summary>
    [Theory]
    [InlineData("extra")]
    [InlineData("missing")]
    public void LifecyclePersistenceDefinition_RejectsFieldScopeDrift(string mutation)
    {
        var definition = SchemaFiles.LoadG4LifecyclePersistencePhase(
            DeploymentCli.FindRepositoryRoot(), "goodshepherd20");
        var target = definition.Entities.Single(item => item.LogicalName == "new_gs2trialclaim");
        var fields = mutation == "extra"
            ? target.Fields.Append(new SchemaField
                { LogicalName = "new_unapproved", DisplayName = "未核定欄", Type = "string", MaxLength = 36 }).ToArray()
            : target.Fields.Where(field => field.LogicalName != "new_providerstatus").ToArray();
        var alteredTarget = target with { Fields = fields };
        var altered = definition with
        {
            Entities = definition.Entities.Select(item => item.LogicalName == target.LogicalName ? alteredTarget : item).ToArray()
        };

        Assert.Throws<InvalidDataException>(() => G4ProductPhase.RequireLifecyclePersistenceScope(altered));
    }

    /// <summary>phase候選必須在固定goodshepherd20既有完整G4基線上才能規劃。</summary>
    [Fact]
    public void LifecyclePersistenceDefinition_RejectsAnotherOrganization()
    {
        var repository = DeploymentCli.FindRepositoryRoot();

        Assert.Throws<InvalidDataException>(() =>
            SchemaFiles.LoadG4LifecyclePersistencePhase(repository, "construction"));
    }

    /// <summary>Plan gate accepts only fixed goodshepherd20 Create/Include identities and rejects an injected mutation verb.</summary>
    [Theory]
    [InlineData("CreateEntity", true)]
    [InlineData("UpdateEntity", false)]
    public void LifecyclePersistencePlan_RestrictsOperationsToAddOnly(string operationKind, bool expected)
    {
        var definition = SchemaFiles.LoadG4LifecyclePersistencePhase(
            DeploymentCli.FindRepositoryRoot(), "goodshepherd20");
        var snapshot = new SchemaSnapshot
        {
            Organization = "goodshepherd20",
            OrganizationId = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916")
        };
        var operation = new SchemaOperation(operationKind, "new_gs2trialclaim",
            operationKind == "CreateEntity" ? "new_name" : "new_trialgeneration", Guid.Empty);
        var plan = new SchemaPlan
        {
            Organization = snapshot.Organization,
            OrganizationId = snapshot.OrganizationId,
            Fingerprint = SchemaFiles.HashValue(snapshot),
            SchemaHash = SchemaFiles.Hash(definition),
            Operations = [operation]
        };

        if (expected)
            G4ProductPhase.RequireLifecyclePersistencePlan(plan, snapshot, definition);
        else
            Assert.Throws<InvalidDataException>(() =>
                G4ProductPhase.RequireLifecyclePersistencePlan(plan, snapshot, definition));
    }

    /// <summary>自訂 BigInt 欄位在任何一般 schema scope 都必須於連線前拒絕。</summary>
    [Fact]
    public void CustomBigIntField_IsRejectedBeforeConnection()
    {
        var definition = new SchemaDefinition
        {
            SchemaVersion = 1,
            ActivePhase = 10,
            Solution = "SpeechMessageCore",
            Publisher = "SpeechMessagePublisher",
            Prefix = "new",
            Entities =
            [
                new SchemaEntity
                {
                    LogicalName = "new_sample",
                    DisplayName = "合成資料",
                    PluralName = "合成資料",
                    IsNew = true,
                    OwnershipType = "UserOwned",
                    Audit = true,
                    PrimaryName = "new_name",
                    Fields =
                    [
                        new SchemaField { LogicalName = "new_name", DisplayName = "名稱", Type = "string", MaxLength = 100, Required = true },
                        new SchemaField { LogicalName = "new_trialgeneration", DisplayName = "世代", Type = "bigint", Phase = 10 }
                    ]
                }
            ]
        };

        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(definition));
    }

    /// <summary>CR-A-015 世代候選由正式 metadata builder 建為長度 19 的 String，符合已核定欄型。</summary>
    [Fact]
    public void LifecycleGeneration_UsesString19MetadataBuilder()
    {
        var definition = SchemaFiles.LoadG4LifecyclePersistencePhase(
            DeploymentCli.FindRepositoryRoot(), "goodshepherd20");
        var generation = Assert.Single(definition.Entities.Single(entity => entity.LogicalName == "account").Fields);

        var metadata = SchemaDeploymentEngine.Attribute(generation, audit: false, language: 1028);

        Assert.IsType<StringAttributeMetadata>(metadata);
        Assert.Equal(19, ((StringAttributeMetadata)metadata).MaxLength);
        Assert.Equal("new_trialgeneration", metadata.SchemaName);
        Assert.Equal(AttributeRequiredLevel.None, metadata.RequiredLevel.Value);
        Assert.False(metadata.IsSecured);
    }

    /// <summary>以欄位順序比較 schema key，不依賴測試回傳陣列或顯示標籤作結構身份。</summary>
    private static void AssertKey(SchemaEntity entity, string keyName, params string[] expectedAttributes)
    {
        var key = Assert.Single(entity.Keys.Where(item => item.LogicalName == keyName));
        Assert.Equal(expectedAttributes, key.Attributes);
        Assert.All(key.Attributes, attribute => Assert.Contains(entity.Fields, field => field.LogicalName == attribute));
    }
}
