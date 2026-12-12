/*
檔案整體說明
目的與定位：驗證 change order schema 共用 add-only scope，避免每張變更單都新增專用 CLI 路由。
主要流程：以正式 CR-A-014 schema 載入純值候選，再轉為共用 scope，直接檢查定義與 SchemaPlanner 形狀的操作計畫。
信任邊界：測試只使用本機 JSON、合成 plan、拒絕連線 connector 與合成 SDK fault，不連 D365、不讀憑證。
故障注入與資源生命週期：變異計畫加入 UpdateAttribute、未宣告欄位、重複操作與錯誤組織，斷言 scope 拒絕；測試沒有外部資源或背景工作。
驗證限制：通過只證明 schema scope 的離線操作白名單，不代表 change order 已 Published、apply 或業務 adapter 已完成。
*/
using System;
using System.IO;
using System.Linq;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>保護通用 add-only scope 只接受變更單清冊所列的新結構操作。</summary>
public sealed class SchemaAddOnlyScopeTests
{
    private static SchemaDefinition Definition()
    {
        var path = Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema", "cr-a-014-billing.schema.json");
        return SchemaFiles.LoadChangeOrder(path);
    }

    /// <summary>共用定義保留變更單、工作包與測試組織身份，並以清冊中的既有鍵作精確候選。</summary>
    [Fact]
    public void RequireDefinition_BindsChangeOrderAndOrganization()
    {
        var definition = Definition();

        SchemaAddOnlyScope.RequireDefinition(definition);

        Assert.Equal("CR-A-014", definition.ChangeOrderId);
        Assert.Equal("G4-1", definition.WorkPackage);
        Assert.Equal("goodshepherd20", definition.Organization);
        Assert.NotEqual(Guid.Empty, definition.OrganizationId);
    }

    /// <summary>僅清冊中宣告的 Create／Include 操作可進入共用 apply scope。</summary>
    [Fact]
    public void RequireOnlyAdditions_AcceptsDeclaredCreatesAndRejectsMutations()
    {
        var definition = Definition();
        var plan = new SchemaPlan
        {
            Organization = definition.Organization!,
            OrganizationId = definition.OrganizationId!.Value,
            SchemaHash = SchemaFiles.Hash(definition),
            Fingerprint = new string('A', 64),
            Operations =
            [
                new SchemaOperation("CreateAttribute", "new_billingperiod", "new_timezoneid", Guid.Empty),
                new SchemaOperation("CreateLookup", "new_billingperiod", "new_tenantid", Guid.Empty),
                new SchemaOperation("CreateKey", "new_gs2billingjob", "new_ak_gs2billingjob_jobkey", Guid.Empty),
                new SchemaOperation("IncludeAttribute", "new_billingperiod", "new_timezoneid", Guid.Empty),
                new SchemaOperation("IncludeAttribute", "new_billingperiod", "new_tenantid", Guid.Empty),
                new SchemaOperation("IncludeKey", "new_gs2billingjob", "new_ak_gs2billingjob_jobkey", Guid.Empty)
            ]
        };
        plan = plan with { Sha256 = SchemaFiles.HashValue(plan) };

        SchemaAddOnlyScope.RequireOnlyAdditions(plan, definition);
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(plan with
        {
            Operations = [new SchemaOperation("UpdateAttribute", "new_billingperiod", "new_dueon", Guid.Empty)]
        }, definition));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(plan with
        {
            Operations = [new SchemaOperation("CreateAttribute", "new_billingperiod", "new_unapproved", Guid.Empty)]
        }, definition));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(plan with
        {
            Operations = [new SchemaOperation("IncludeAttribute", "new_billingperiod", "new_dueon", Guid.Empty)]
        }, definition));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(plan with
        {
            Operations = [new SchemaOperation("IncludeKey", "new_billingperiod", "new_ak_billingperiod", Guid.Empty)]
        }, definition));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(plan with
        {
            Operations = [new SchemaOperation("IncludeAttribute", "new_billingperiod", "new_timezoneid", Guid.NewGuid())]
        }, definition));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(plan with
        {
            Operations = [new SchemaOperation("IncludeKey", "new_gs2billingjob", "new_ak_gs2billingjob_jobkey", Guid.NewGuid())]
        }, definition));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(plan with
        {
            Organization = "construction"
        }, definition));
    }

    /// <summary>verify 可接受零操作，但 apply 不能以零新增操作偽裝已套用。</summary>
    [Fact]
    public void RequireOnlyAdditions_DistinguishesVerifyFromApply()
    {
        var definition = Definition();
        var plan = new SchemaPlan
        {
            Organization = definition.Organization!,
            OrganizationId = definition.OrganizationId!.Value,
            SchemaHash = SchemaFiles.Hash(definition),
            Fingerprint = new string('B', 64),
            Operations = Array.Empty<SchemaOperation>()
        };
        plan = plan with { Sha256 = SchemaFiles.HashValue(plan) };

        SchemaAddOnlyScope.RequireOnlyAdditions(plan, definition, requireOperations: false);
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(plan, definition));
    }

    /// <summary>共用環境鎖依清冊工作包核對線別、時效及固定用途，錯誤或逾期鎖必須拒絕。</summary>
    [Fact]
    public void BorrowChangeOrderEnvironmentLock_RequiresDeclaredWorkPackageAndPurpose()
    {
        var directory = Directory.CreateTempSubdirectory("gs2-change-order-lock-");
        try
        {
            var path = Path.Combine(directory.FullName, G3SamplingSdk.EnvironmentLockName);
            var start = new DateTimeOffset(2026, 12, 11, 14, 0, 0, TimeSpan.FromHours(8));
            File.WriteAllText(path, "lane=C wp=G4-1 start=2026-12-11 14:00 purpose=ChangeOrderSchema" + Environment.NewLine);
            using (var borrowed = G3SamplingSdk.BorrowChangeOrderEnvironmentLock(directory.FullName,
                start.AddMinutes(30), "G4-1", out var remaining))
            {
                Assert.True(borrowed.CanRead);
                Assert.Equal(TimeSpan.FromMinutes(15), remaining);
            }

            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowChangeOrderEnvironmentLock(
                directory.FullName, start.AddMinutes(46), "G4-1", out _));
            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowChangeOrderEnvironmentLock(
                directory.FullName, start.AddMinutes(10), "G4-2", out _));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>共用欄位驗證拒絕自訂 BigInt 與 UniqueIdentifier，版次及 GUID 必須使用字串欄。</summary>
    [Theory]
    [InlineData("BigInt")]
    [InlineData("UniqueIdentifier")]
    public void ChangeOrderSchema_RejectsUnsupportedCustomStorageTypes(string type)
    {
        var definition = Definition();
        var changed = definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == "new_billingperiod"
                ? entity with
                {
                    Fields = entity.Fields.Select(field => field.LogicalName == "new_businessversion"
                        ? field with { Type = type, MaxLength = 0 }
                        : field).ToArray()
                }
                : entity).ToArray()
        };

        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(changed));
    }

    /// <summary>CR-A-011 的兩張既有表候選只經共用 add-only scope 載入，不能帶入 new_venueintent 新表。</summary>
    [Fact]
    public void CrA011ExistingTablesSchema_LoadsOnlyDeclaredExistingEntities()
    {
        var path = Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema", "cr-a-011-venue-booking-existing.schema.json");
        var definition = SchemaFiles.LoadChangeOrder(path);

        Assert.Equal("CR-A-011", definition.ChangeOrderId);
        Assert.Equal("goodshepherd20", definition.Organization);
        Assert.Equal(2, definition.Entities.Count);
        Assert.All(definition.Entities, entity => Assert.False(entity.IsNew));
        Assert.Equal(13, definition.Entities.Sum(entity => entity.Fields.Count));
        Assert.Single(definition.Entities.Single(entity => entity.LogicalName == "new_venuebooking").Keys);
    }
    /// <summary>apply fault 回執保存 request 類型及非秘密 detail，並遮罩敏感 assignment 與 bearer 值。</summary>
    [Fact]
    public void ApplyFailureEvidence_PreservesRequestAndRedactsSecrets()
    {
        var directory = Directory.CreateTempSubdirectory("gs2-change-order-fault-");
        try
        {
            const string secret = "SyntheticSecret-DoNotPersist-73d5";
            var fault = new OrganizationServiceFault
            {
                ErrorCode = unchecked((int)0x80040216),
                Message = "Create failed because Password=" + secret,
                TraceText = "Request rejected; Bearer " + secret,
                ErrorDetails = { ["client_secret"] = secret, ["safeCode"] = 42 }
            };
            var exception = new FaultException<OrganizationServiceFault>(fault);

            SchemaApplyFailureEvidence.Write(directory.FullName, new CreateAttributeRequest(), exception,
                new DateTimeOffset(2026, 12, 11, 7, 0, 0, TimeSpan.Zero));

            var json = File.ReadAllText(Path.Combine(directory.FullName, "schema-apply-failure.json"));
            Assert.Contains("CreateAttribute", json, StringComparison.Ordinal);
            Assert.Contains("80040216", json, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Create failed", json, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, json, StringComparison.Ordinal);
            Assert.DoesNotContain("Password=", json, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>通用 phase 必須有 schema 檔；不得退回一般產品 schema 或猜測一張變更單。</summary>
    [Fact]
    public void Cli_ChangeOrderRequiresExplicitSchemaBeforeConnector()
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);

        var result = SchemaDeploymentCli.Run(["plan", "--org", "goodshepherd20", "--phase", SchemaAddOnlyScope.Option],
            catalog.GetTest("goodshepherd20"), catalog, connector, output, _ => { }, null, null, default);

        Assert.Equal(2, result);
        Assert.Equal(0, connector.Attempts);
    }

    /// <summary>即使 schema 路徑合法，變更單內的組織身份不符時也必須先拒絕，不開啟 SDK。</summary>
    [Theory]
    [InlineData("construction")]
    [InlineData("association")]
    public void Cli_ChangeOrderRejectsWrongTargetBeforeConnector(string organization)
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var schema = Path.Combine(root, "d365", "schema", "cr-a-014-billing.schema.json");
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);

        var result = SchemaDeploymentCli.Run(["plan", "--org", organization, "--phase", SchemaAddOnlyScope.Option,
                "--schema", schema], catalog.GetTest(organization), catalog, connector, output, _ => { }, null, null, default);

        Assert.Equal(2, result);
        Assert.Equal(0, connector.Attempts);
    }

    /// <summary>拒絕 connector 只用於確認 scope 路由和未授權輸入在 SDK 建立前失敗。</summary>
    private sealed class RejectConnection : IOrganizationConnector
    {
        /// <summary>計算非法 scope 是否嘗試建立 SDK lease，拒絕路徑必須維持零。</summary>
        internal int Attempts { get; private set; }

        /// <summary>每次呼叫都中止，確保測試無法連到任何外部組織。</summary>
        public OrganizationLease Connect(string organization)
        {
            Attempts++;
            throw new InvalidOperationException("The add-only scope test connector must not be reached.");
        }
    }
}
