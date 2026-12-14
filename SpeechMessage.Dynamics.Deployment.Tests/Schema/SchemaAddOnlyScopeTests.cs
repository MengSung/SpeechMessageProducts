/*
檔案整體說明
目的與定位：驗證 change order schema 共用 add-only scope，避免每張變更單都新增專用 CLI 路由。
主要流程：載入 CR-A-011、CR-A-014 與 CR-B-014 清冊，分別核對代禱與代登頻道欄長、檢查既有表及新表的操作，並驗證每項 plan operation 綁定來源變更單；負例重算雜湊以直接觸發個別守門。
信任邊界：測試只使用本機 JSON、合成 plan、拒絕連線 connector 與合成 SDK fault，不連 D365、不讀憑證。
故障注入與資源生命週期：變異計畫加入 Update／Delete、未宣告表欄鍵、主欄重建、偽造元件 ID、重複操作與錯誤組織，斷言 scope 拒絕；測試沒有外部資源或背景工作。
離線預檢以暫存快照和拒絕連線 connector 核對相同組織 ID、完整輸出及 apply 拒絕，測試結束由案例清理暫存目錄。
驗證限制：通過只證明 schema scope 的離線操作白名單，不代表 change order 已 Published、apply 或業務 adapter 已完成。
*/
using System;
using System.IO;
using System.Linq;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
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
        var plan = Signed(new SchemaPlan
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
        });
        plan = Signed(plan with
        {
            Operations = plan.Operations.Select(operation => operation with { ChangeOrderId = definition.ChangeOrderId }).ToArray()
        });
        SchemaAddOnlyScope.RequireOnlyAdditions(plan, definition);
        Assert.All(plan.Operations, operation => Assert.Equal(definition.ChangeOrderId, operation.ChangeOrderId));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(Signed(plan with
        {
            Operations = [new SchemaOperation("UpdateAttribute", "new_billingperiod", "new_dueon", Guid.Empty)]
        }), definition));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(Signed(plan with
        {
            Operations = [new SchemaOperation("CreateAttribute", "new_billingperiod", "new_unapproved", Guid.Empty)]
        }), definition));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(Signed(plan with
        {
            Operations = [new SchemaOperation("IncludeAttribute", "new_billingperiod", "new_dueon", Guid.Empty)]
        }), definition));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(Signed(plan with
        {
            Operations = [new SchemaOperation("IncludeKey", "new_billingperiod", "new_ak_billingperiod", Guid.Empty)]
        }), definition));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(Signed(plan with
        {
            Operations = plan.Operations.Select(operation => operation is { Kind: "IncludeAttribute", Name: "new_timezoneid" }
                ? operation with { Id = Guid.NewGuid() } : operation).ToArray()
        }), definition));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(Signed(plan with
        {
            Operations = plan.Operations.Select(operation => operation is { Kind: "IncludeKey", Name: "new_ak_gs2billingjob_jobkey" }
                ? operation with { Id = Guid.NewGuid() } : operation).ToArray()
        }), definition));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(Signed(plan with
        {
            Organization = "construction"
        }), definition));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(Signed(plan with
        {
            Operations = plan.Operations.Select((operation, index) => index == 0
                ? operation with { ChangeOrderId = "CR-B-014" }
                : operation).ToArray()
        }), definition));
    }

    /// <summary>
    /// CR-B-014 兩張表使用同名頻道欄，逐表核對清冊與實際 SDK 建欄參數。
    /// 若誤共用代禱的長度，代登合法的第 21 至 32 字元會在提交時遭拒。
    /// </summary>
    [Theory]
    [InlineData("new_gs2prayersubmission", 20)]
    [InlineData("new_gs2proxyattendanceaudit", 32)]
    public void PrayerAndProxyChannel_UseDistinctRequiredLengths(string entityName, int length)
    {
        var path = Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema", "cr-b-014-prayer-proxy.schema.json");
        var definition = SchemaFiles.LoadChangeOrder(path);
        var table = definition.Entities.Single(item => item.LogicalName == entityName);
        var field = table.Fields.Single(item => item.LogicalName == "new_channelid");
        var attribute = Assert.IsType<StringAttributeMetadata>(SchemaDeploymentEngine.Attribute(field, table.Audit, 1028));

        Assert.Equal(length, attribute.MaxLength);
        Assert.Equal(AttributeRequiredLevel.ApplicationRequired, attribute.RequiredLevel.Value);
        Assert.True(attribute.IsAuditEnabled.Value);
    }

    /// <summary>使用拒絕連線的替身證明錯組織於參數檢查即拒絕，原單雜湊缺失亦無法啟動補正。</summary>
    [Fact]
    public void VenueAuditRejectsWrongOrganizationAndUnsignedPlan()
    {
        var path = Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema", "cr-a-011-venue-intent.schema.json");
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(2, SchemaDeploymentCli.Run(["complete-created-audit", "--org", "construction",
            "--phase", SchemaAddOnlyScope.Option, "--schema", path, "--before", "before", "--plan", "plan"],
            catalog.GetTest("construction"), catalog, connector, output, _ => { }, null, null, default));
        Assert.Equal(0, connector.Attempts);
        Assert.Throws<InvalidDataException>(() => SchemaDeploymentEngine.RequireVenueCreation(
            SchemaFiles.LoadChangeOrder(path), new SchemaPlan(), new SchemaSnapshot(), catalog));
    }

    /// <summary>
    /// 指定本機保全目錄時重播原始計畫與兩份快照，並注入同名異識別欄位，確認補開僅限原欄。
    /// 一般建置不依賴機器專屬原件，缺目錄時仍以獨立合成案例驗證拒絕條件。
    /// </summary>
    [VenueArchiveFact]
    public void VenueAuditReplaysOriginalArtifactsWhenProvided()
    {
        var source = Environment.GetEnvironmentVariable("GS2_VENUE_AUDIT_ARCHIVE");
        ArgumentException.ThrowIfNullOrEmpty(source);
        var catalog = OrganizationCatalog.LoadDefault();
        var definition = SchemaFiles.LoadChangeOrder(Path.Combine(DeploymentCli.FindRepositoryRoot(),
            "d365", "schema", "cr-a-011-venue-intent.schema.json"));
        var original = SchemaFiles.ReadPlan(Path.Combine(source, "schema-plan.json"));
        var before = SchemaFiles.ReadBeforeSnapshot(Path.Combine(source, "before-metadata.json"));
        var current = SchemaFiles.ReadBeforeSnapshot(Path.Combine(source, "after-metadata.json"));
        SchemaDeploymentEngine.RequireVenueCreation(definition, original, before, catalog);
        Assert.Throws<InvalidDataException>(() => SchemaDeploymentEngine.RequireVenueCreation(definition, original, current, catalog));
        var result = SchemaDeploymentEngine.ProjectVenueAudit(definition, original, current, catalog);
        var entity = current.Entities.Single(item => item.LogicalName == result.LogicalName);
        Assert.False(entity.Fields.Single(item => item.LogicalName == "new_tenantid").Audit);
        Assert.True(result.Fields.Single(item => item.LogicalName == "new_tenantid").Audit);
        var altered = entity with { Fields = entity.Fields.Select(field => field.LogicalName == "new_tenantid"
            ? field with { Id = Guid.NewGuid() } : field).ToArray() };
        Assert.Throws<InvalidDataException>(() => SchemaDeploymentEngine.ProjectVenueAudit(definition, original,
            current with { Entities = [altered] }, catalog));
    }

    /// <summary>缺原件時明列略過，避免以空白測試成功取代場地部分建立證據。</summary>
    public sealed class VenueArchiveFactAttribute : FactAttribute
    {
        /// <summary>只檢查封存路徑是否已指定，若指定缺件或錯件則由測試本身回報失敗。</summary>
        public VenueArchiveFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GS2_VENUE_AUDIT_ARCHIVE")))
                Skip = "GS2_VENUE_AUDIT_ARCHIVE";
        }
    }

    /// <summary>從兩張正式清冊規劃新表，逐一確認主欄隨表建立、查閱及鍵均有匹配的空 ID 納入操作。</summary>
    [Theory]
    [InlineData("cr-a-011-venue-intent.schema.json", 1, 2, 1)]
    [InlineData("cr-b-014-prayer-proxy.schema.json", 3, 8, 3)]
    public void NewTablePlan_UsesTheSameScope(string schemaFile, int tables, int lookupCount, int keys)
    {
        var definition = SchemaFiles.LoadChangeOrder(Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema", schemaFile));
        var publisher = Guid.NewGuid();
        var snapshot = new SchemaSnapshot
        {
            Organization = definition.Organization!,
            OrganizationId = definition.OrganizationId!.Value,
            LanguageCode = 1028,
            Entities = definition.Entities.SelectMany(entity => entity.Fields).Where(field => field.Type == "lookup")
                .Select(field => field.Target).Distinct(StringComparer.Ordinal)
                .Select(target => new SchemaEntityState(Guid.NewGuid(), target, target + "id", "new_name",
                    "UserOwned", true, true, false, [], [])).ToArray(),
            Publishers = [new(publisher, definition.Publisher, definition.Prefix)],
            Solutions = [new(Guid.NewGuid(), definition.Solution, false, publisher)]
        };
        var plan = SchemaPlanner.Create(definition, snapshot, DateTimeOffset.UnixEpoch);

        SchemaAddOnlyScope.RequireOnlyAdditions(plan, definition);
        Assert.All(plan.Operations, operation => Assert.Equal(definition.ChangeOrderId, operation.ChangeOrderId));
        Assert.Equal(tables, plan.Operations.Count(operation => operation.Kind == "CreateEntity"));
        Assert.Equal(lookupCount, plan.Operations.Count(operation => operation.Kind == "CreateLookup"));
        Assert.Equal(keys, plan.Operations.Count(operation => operation.Kind == "CreateKey"));
        foreach (var entity in definition.Entities)
        {
            Assert.Contains(plan.Operations, operation => operation is
                { Kind: "CreateEntity", Entity: var createEntity, Name: var createName, Id: var createId } &&
                createEntity == entity.LogicalName && createName == entity.PrimaryName && createId == Guid.Empty);
            Assert.Contains(plan.Operations, operation => operation is
                { Kind: "IncludeEntity", Entity: var includeEntity, Name: var includeName, Id: var includeId } &&
                includeEntity == entity.LogicalName && includeName == entity.LogicalName && includeId == Guid.Empty);
            Assert.Contains(plan.Operations, operation => operation is
                { Kind: "IncludeAttribute", Entity: var includeAttributeEntity, Name: var includeAttributeName, Id: var includeAttributeId } &&
                includeAttributeEntity == entity.LogicalName && includeAttributeName == entity.PrimaryName && includeAttributeId == Guid.Empty);
            Assert.DoesNotContain(plan.Operations, operation => operation.Entity == entity.LogicalName &&
                operation.Kind == "CreateAttribute" && operation.Name == entity.PrimaryName);
        }

        var table = definition.Entities[0];
        var shell = plan.Operations[0];
        var changes = new[]
        {
            shell with { Kind = "UpdateEntity" },
            shell with { Kind = "DeleteEntity" },
            shell with { Name = "new_unapproved" },
            shell with { Entity = "new_unapproved" },
            shell with { Id = Guid.NewGuid() },
            new SchemaOperation("CreateAttribute", table.LogicalName, table.PrimaryName, Guid.Empty),
            new SchemaOperation("CreateLookup", table.LogicalName, "new_unapproved", Guid.Empty),
            new SchemaOperation("CreateKey", table.LogicalName, "new_ak_unapproved", Guid.Empty),
            new SchemaOperation("IncludeEntity", table.LogicalName, table.LogicalName, Guid.NewGuid()),
            new SchemaOperation("IncludeAttribute", table.LogicalName, table.PrimaryName, Guid.NewGuid()),
        };
        foreach (var change in changes)
        {
            var operations = plan.Operations.Where(operation => (operation.Kind, operation.Entity, operation.Name) !=
                (change.Kind, change.Entity, change.Name)).Append(change).ToArray();
            Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(
                Signed(plan with { Operations = operations }), definition));
        }
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(
            Signed(plan with { Operations = plan.Operations.Append(shell).ToArray() }), definition));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireOnlyAdditions(Signed(plan with
        {
            Operations = plan.Operations.Where(operation => operation.Kind != "IncludeKey").ToArray()
        }), definition));
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.ValidatePlan(plan, definition,
            snapshot with { OrganizationId = Guid.NewGuid() }));
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(definition,
            snapshot with { Entities = [] }, DateTimeOffset.UnixEpoch));
    }

    /// <summary>重新計算合成計畫完整性，使注入的操作錯誤不會被外層 SHA 提前遮蔽。</summary>
    private static SchemaPlan Signed(SchemaPlan plan) => plan with { Sha256 = SchemaFiles.HashValue(plan with { Sha256 = "" }) };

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

    /// <summary>生命週期清理資源的六欄鍵及每日額度的 DateOnly 可進同一共用清冊；錯日期行為或未核定的七欄鍵須拒絕。</summary>
    [Fact]
    public void ChangeOrderSchema_AdmitsSixColumnKeyAndDateOnlyWithoutLooseningShape()
    {
        var definition = Definition();
        var fields = Enumerable.Range(1, 7).Select(index => new SchemaField
        {
            LogicalName = FormattableString.Invariant($"new_testfield{index}"),
            DisplayName = "合成欄",
            Type = "string",
            Phase = definition.ActivePhase,
            MaxLength = 19
        }).ToArray();
        var date = new SchemaField
        {
            LogicalName = "new_localdate",
            DisplayName = "當地日期",
            Type = "datetime",
            Phase = definition.ActivePhase,
            Behavior = "DateOnly",
            Format = "DateOnly"
        };
        var expected = definition.Entities[0] with
        {
            Fields = [.. fields, date],
            Keys = [new SchemaKey { LogicalName = "new_ak_test", Attributes = fields.Take(6).Select(item => item.LogicalName).ToArray() }]
        };

        SchemaFiles.Validate(definition with { Entities = [expected] });
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(definition with
        {
            Entities = [expected with { Keys = [expected.Keys[0] with { Attributes = fields.Select(item => item.LogicalName).ToArray() }] }]
        }));
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(definition with
        {
            Entities = [expected with { Fields = [.. fields, date with { Format = "DateAndTime" }] }]
        }));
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

    /// <summary>保護 F12 專用執行權限標記表只限 goodshepherd20 的單一組織擁有新表，且不夾帶業務鍵或其他欄位。</summary>
    [Fact]
    public void CrA023F12PrivilegeSchema_LoadsExactMinimalAddOnlyShape()
    {
        var path = Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema", "cr-a-023-f12-execute-privilege.schema.json");
        var definition = SchemaFiles.LoadChangeOrder(path);

        Assert.Equal("CR-A-023", definition.ChangeOrderId);
        Assert.Equal("G1-5", definition.WorkPackage);
        Assert.Equal("goodshepherd20", definition.Organization);
        Assert.Equal(Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916"), definition.OrganizationId);

        var entity = Assert.Single(definition.Entities);
        Assert.Equal("new_f12execute", entity.LogicalName);
        Assert.True(entity.IsNew);
        Assert.Equal("OrganizationOwned", entity.OwnershipType);
        Assert.True(entity.Audit);
        Assert.True(entity.OptimisticConcurrency);
        Assert.Equal("new_name", entity.PrimaryName);
        Assert.Empty(entity.Keys);

        var primaryName = Assert.Single(entity.Fields);
        Assert.Equal("new_name", primaryName.LogicalName);
        Assert.Equal("string", primaryName.Type);
        Assert.Equal(100, primaryName.MaxLength);
        Assert.True(primaryName.Required);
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
                TraceText = "Request rejected; Authorization: Bearer " + secret +
                    "; Authorization: Basic " + secret,
                ErrorDetails = { ["client_secret"] = secret, ["otp_token"] = 876543, ["safeCode"] = 42 }
            };
            var exception = new FaultException<OrganizationServiceFault>(fault);

            SchemaApplyFailureEvidence.Write(directory.FullName, new CreateAttributeRequest(), exception,
                new DateTimeOffset(2026, 12, 11, 7, 0, 0, TimeSpan.Zero));

            var json = File.ReadAllText(Path.Combine(directory.FullName, "schema-apply-failure.json"));
            Assert.Contains("CreateAttribute", json, StringComparison.Ordinal);
            Assert.Contains("80040216", json, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Create failed", json, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, json, StringComparison.Ordinal);
            Assert.DoesNotContain("876543", json, StringComparison.Ordinal);
            Assert.Contains("safeCode", json, StringComparison.Ordinal);
            Assert.DoesNotContain("Password=", json, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>套用後本機 Published 驗收失敗也保留固定 local 類型與經遮罩摘要，不虛構 SDK request 或 fault code。</summary>
    [Fact]
    public void ApplyFailureEvidence_PreservesSanitizedLocalValidationDiagnostic()
    {
        var directory = Directory.CreateTempSubdirectory("gs2-change-order-local-fault-");
        try
        {
            const string secret = "LocalSyntheticToken-NotPersist-4a7c";
            SchemaApplyFailureEvidence.Write(directory.FullName,
                new OrganizationRequest { RequestName = "LocalValidation" },
                new InvalidDataException("Published delta rejected; token=" + secret),
                new DateTimeOffset(2026, 12, 14, 14, 0, 0, TimeSpan.Zero));
            var json = File.ReadAllText(Path.Combine(directory.FullName, "schema-apply-failure.json"));
            Assert.Contains("LocalValidation", json, StringComparison.Ordinal);
            Assert.Contains("Published delta rejected", json, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, json, StringComparison.Ordinal);
            Assert.DoesNotContain("token=", json, StringComparison.OrdinalIgnoreCase);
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

    /// <summary>同一份快照可離線規劃核准新表，改換組織 ID 或拿預檢計畫套用都在 SDK 之前拒絕。</summary>
    [Fact]
    public void Cli_ChangeOrderPreflight_NoConnectorAndNeverValidForApply()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var path = Path.Combine(root, "d365", "schema", "cr-a-011-venue-intent.schema.json");
        var definition = SchemaFiles.LoadChangeOrder(path);
        var publisher = Guid.NewGuid();
        var snapshot = new SchemaSnapshot
        {
            Organization = definition.Organization!,
            OrganizationId = definition.OrganizationId!.Value,
            LanguageCode = 1028,
            Entities = definition.Entities.SelectMany(entity => entity.Fields).Where(field => field.Type == "lookup")
                .Select(field => field.Target).Distinct(StringComparer.Ordinal)
                .Select(target => new SchemaEntityState(Guid.NewGuid(), target, target + "id", "new_name",
                    "UserOwned", true, true, false, [], [])).ToArray(),
            Publishers = [new(publisher, definition.Publisher, definition.Prefix)],
            Solutions = [new(Guid.NewGuid(), definition.Solution, false, publisher)]
        };
        var directory = Directory.CreateTempSubdirectory("gs2-offline-preflight-");
        try
        {
            var targetRoot = Directory.CreateDirectory(Path.Combine(directory.FullName, definition.Organization!)).FullName;
            var before = SchemaFiles.WriteNew(targetRoot, "fixture.json", snapshot);
            var wrongBefore = SchemaFiles.WriteNew(targetRoot, "wrong-fixture.json", snapshot with { OrganizationId = Guid.NewGuid() });
            var catalog = OrganizationCatalog.LoadDefault();
            var target = catalog.GetTest(definition.Organization!);
            var connector = new RejectConnection();
            using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            Exception? failure = null;

            int Run(string command, string option, string input) =>
                SchemaDeploymentCli.Run([command, "--org", target.Name, "--phase", SchemaAddOnlyScope.Option,
                    "--schema", path, option, input], target, catalog, connector, output, error => failure = error,
                    directory.FullName, null, default);

            Assert.Equal(0, Run("plan", "--before", before));
            var artifact = Assert.Single(Directory.GetFiles(targetRoot, "schema-preflight.json", SearchOption.AllDirectories));
            var plan = SchemaFiles.ReadPlan(artifact);
            Assert.Equal(DateTimeOffset.UnixEpoch, plan.CreatedUtc);
            Assert.Contains(plan.Operations, item => item is { Kind: "CreateEntity", Entity: "new_venueintent" });
            Assert.Equal(1, Run("plan", "--before", wrongBefore));
            Assert.IsType<InvalidDataException>(failure);
            Assert.Single(Directory.GetFiles(targetRoot, "schema-preflight.json", SearchOption.AllDirectories));
            Assert.Equal(2, Run("apply", "--plan", artifact));
            Assert.Contains("Offline preflight artifacts cannot be used for apply.", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(0, connector.Attempts);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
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
