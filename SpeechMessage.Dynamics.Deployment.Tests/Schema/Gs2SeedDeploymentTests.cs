/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 G3-0 種子寫入及唯讀盤點入口只接受 goodshepherd20 的線 C 測試教會代碼，並正確區分寫入與盤點路由。
 * 主要流程：使用固定組織 catalog 測試入口守門；以每案獨占合成 SDK 驗證只 Create 原子交易、重跑讀回、交易回覆順序帶錯主鍵與唯讀盤點。
 * 故障注入與斷言：除組織／代碼越界外，逐項注入 Published 欄位型別、長度、RequiredLevel、Lookup target、Choice、DateOnly 及稽核漂移，確認 ExecuteTransaction 呼叫為零。
 * 資源與隔離：使用案例獨占的合成 SDK、短暫鎖檔與拒絕連線替身；暫存目錄 finally 清理，不建立 D365／SQL 列或背景工作。
 * 驗證限制：測試只證明部署閘門在合成 metadata 下 fail closed，不證明實機結構或種子讀回。
 */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Seed;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>保護 G3-0 種子 CLI 的目標及代碼白名單，不讓其他線或正式組織進入寫入路徑。</summary>
public sealed class Gs2SeedDeploymentTests
{
    /// <summary>只有線 C g301–g399 測試教會可解析，其他組織與代碼均拒絕。</summary>
    [Theory]
    [InlineData("goodshepherd20", "g301", true)]
    [InlineData("goodshepherd20", "g399", true)]
    [InlineData("goodshepherd20", "g201", false)]
    [InlineData("goodshepherd20", "g300", false)]
    [InlineData("construction", "g301", false)]
    [InlineData("association", "g301", false)]
    [InlineData("goodshepherdback", "g301", false)]
    public void TryParse_RestrictsToLaneCApprovedTestChurches(string organization, string code, bool expected)
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var target = catalog.GetTest(organization);

        var actual = Gs2SeedDeployment.TryParse(
            ["seed-gs2", "--org", organization, "--tenant-code", code], target, out var parsedCode);

        Assert.Equal(expected, actual);
        if (expected) Assert.Equal(code, parsedCode);
    }

    /// <summary>唯讀盤點沿用同一教會代碼白名單，並不會被誤當成產品組織或寫入命令分流。</summary>
    [Fact]
    public void TryParse_RestrictsReadOnlyInspectionToLaneCApprovedTestChurches()
    {
        var target = OrganizationCatalog.LoadDefault().GetTest("goodshepherd20");

        Assert.True(Gs2SeedDeployment.TryParse(
            ["inspect-gs2-seed", "--org", "goodshepherd20", "--tenant-code", "g301"], target, out var code, out var inspect));
        Assert.Equal("g301", code);
        Assert.True(inspect);
        Assert.False(Gs2SeedDeployment.TryParse(
            ["inspect-gs2-seed", "--org", "goodshepherd20", "--tenant-code", "g201"], target, out _, out _));
        Assert.False(Gs2SeedDeployment.TryParse(
            ["inspect-gs2-seed", "--org", "construction", "--tenant-code", "g301"], target, out _, out _));
    }

    /// <summary>命令只有固定五個位置參數，不接受租戶 GUID、任意 schema 路徑或重複旗標。</summary>
    [Fact]
    public void TryParse_RejectsExtraOrCallerOwnedIdentityArguments()
    {
        var target = OrganizationCatalog.LoadDefault().GetTest("goodshepherd20");

        Assert.False(Gs2SeedDeployment.TryParse(["seed-gs2", "--org", "goodshepherd20", "--tenant-code", "g301", "--apply"], target, out _));
        Assert.False(Gs2SeedDeployment.TryParse(["seed-gs2", "--org", "goodshepherd20", "--tenant-id", Guid.NewGuid().ToString("D")], target, out _));
        Assert.False(Gs2SeedDeployment.TryParse(["seed-gs2", "--org", "goodshepherd20", "--tenant-code", "g301", "--tenant-code", "g302"], target, out _));
    }

    /// <summary>共同正式組織守門必須將種子命令視為寫入，避免未來分流改動造成正式環境漏閘。</summary>
    [Fact]
    public void SeedCommand_IsRegisteredAsWriteForProductionGuard()
    {
        Assert.True(ProductionGuard.IsWrite(["seed-gs2", "--org", "goodshepherd20", "--tenant-code", "g301"]));
        Assert.False(ProductionGuard.IsWrite(["inspect-gs2-seed", "--org", "goodshepherd20", "--tenant-code", "g301"]));
    }

    /// <summary>共同 DeploymentCli 入口收到其他測試組織時，必須在 connector 前拒絕種子命令。</summary>
    [Fact]
    public void DeploymentCli_RejectsOtherOrganizationsBeforeConnecting()
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter(CultureInfo.InvariantCulture);

        var result = DeploymentCli.RunWithCatalog(
            ["seed-gs2", "--org", "construction", "--tenant-code", "g301"],
            catalog, connector, output, _ => { }, null);

        Assert.Equal(2, result);
        Assert.Equal(0, connector.Attempts);
    }

    /// <summary>唯讀盤點同樣受限 goodshepherd20，不能因未列入寫入分類而連接 construction 或其他組織。</summary>
    [Fact]
    public void DeploymentCli_InspectRejectsOtherOrganizationsBeforeConnecting()
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter(CultureInfo.InvariantCulture);

        var result = DeploymentCli.RunWithCatalog(
            ["inspect-gs2-seed", "--org", "construction", "--tenant-code", "g301"],
            catalog, connector, output, _ => { }, null);

        Assert.Equal(2, result);
        Assert.Equal(0, connector.Attempts);
    }

    /// <summary>環境鎖必須是線 C 的 G3-0 時段，錯工作包及逾期 owner 都無法進入 SDK 操作。</summary>
    [Fact]
    public void G3SeedEnvironmentLock_RequiresExactLaneOwnerAndLiveWindow()
    {
        var directory = Directory.CreateTempSubdirectory("gs2-seed-lock-");
        try
        {
            var lockPath = Path.Combine(directory.FullName, G3SamplingSdk.EnvironmentLockName);
            var start = new DateTimeOffset(2026, 12, 11, 3, 0, 0, TimeSpan.FromHours(8));
            File.WriteAllText(lockPath, "lane=C wp=G3-0 start=2026-12-11 03:00 purpose=G3Seed" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            using (var borrowed = G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(30), out var remaining, "G3Seed"))
            {
                Assert.True(borrowed.CanRead);
                Assert.Equal(TimeSpan.FromMinutes(15), remaining);
            }

            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(46), out _, "G3Seed"));
            File.WriteAllText(lockPath, "lane=C wp=G3-2 start=2026-12-11 03:00 purpose=G3Seed" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(10), out _, "G3Seed"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>
    /// 經正式 seed 入口合成 61 角色、5 組及其餘種子共 95 列。正向驗逐鍵主鍵及重跑零增量；
    /// 調換兩個 Create 回覆的正式主鍵時，列值即使都正確也不能寫出完成回執或重送。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Seed_ServiceRoles61_Groups5(bool swapCreateResponses)
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var target = catalog.GetTest("goodshepherd20");
        var tenantId = Guid.NewGuid();
        var service = new SeedOrganizationService(tenantId, "g301", swapCreateResponses);
        var connector = new SeedConnector(service);
        var directory = Directory.CreateTempSubdirectory("gs2-seed-command-");
        try
        {
            var sharedLocks = Path.Combine(directory.FullName, "d365-locks");
            Directory.CreateDirectory(sharedLocks);
            var lockDirectory = Path.Combine(directory.FullName, "locks");
            Directory.CreateDirectory(lockDirectory);
            var started = TimeProvider.System.GetLocalNow();
            File.WriteAllText(Path.Combine(lockDirectory, G3SamplingSdk.EnvironmentLockName),
                "lane=C wp=G3-0 start=" + started.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " purpose=G3Seed" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            using var firstOutput = new StringWriter(CultureInfo.InvariantCulture);
            Exception? firstFailure = null;
            var first = Gs2SeedDeployment.Run(["seed-gs2", "--org", "goodshepherd20", "--tenant-code", "g301"],
                target, connector, firstOutput, exception => firstFailure = exception, sharedLocks, Path.Combine(directory.FullName, "artifacts"),
                TimeSpan.FromSeconds(1), default);

            Assert.Equal(1, service.TransactionCount);
            Assert.Equal(95, service.Rows.Count);
            Assert.Equal(61, service.Rows.Count(row => row.LogicalName == "new_servicerole"));
            Assert.Equal(5, service.Rows.Count(row => row.LogicalName == "new_conflictgroup"));
            var receipts = Directory.GetFiles(Path.Combine(directory.FullName, "artifacts", "goodshepherd20"),
                "seed-gs2-readback.json", SearchOption.AllDirectories);
            var submitted = Assert.Single(Directory.GetFiles(Path.Combine(directory.FullName, "artifacts", "goodshepherd20"),
                "seed-gs2-submitted.json", SearchOption.AllDirectories));
            using var submission = System.Text.Json.JsonDocument.Parse(File.ReadAllText(submitted));
            var submittedRows = submission.RootElement.GetProperty("rows");
            Assert.Equal(95, submittedRows.GetArrayLength());
            if (swapCreateResponses)
            {
                Assert.Equal(1, first);
                Assert.IsType<InvalidDataException>(firstFailure);
                Assert.Empty(receipts);
                return;
            }

            Assert.True(first == 0, firstOutput + Environment.NewLine + firstFailure);
            Assert.Contains("created=95", firstOutput.ToString(), StringComparison.Ordinal);
            var receipt = Assert.Single(receipts);
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(receipt));
            var publishedRows = document.RootElement.GetProperty("rows");
            Assert.Equal(submittedRows.GetRawText(), publishedRows.GetRawText());
            var rows = publishedRows.EnumerateArray().ToArray();
            Assert.Equal(95, rows.Length);
            Assert.All(rows, row => Assert.NotEqual(Guid.Empty, row.GetProperty("id").GetGuid()));

            using var secondOutput = new StringWriter(CultureInfo.InvariantCulture);
            var second = Gs2SeedDeployment.Run(["seed-gs2", "--org", "goodshepherd20", "--tenant-code", "g301"],
                target, connector, secondOutput, _ => { }, sharedLocks, Path.Combine(directory.FullName, "artifacts"),
                TimeSpan.FromSeconds(1), default);

            Assert.Equal(0, second);
            Assert.Equal(1, service.TransactionCount);
            Assert.Contains("created=0", secondOutput.ToString(), StringComparison.Ordinal);
            Assert.Contains("retained=95", secondOutput.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>即使 95 列全缺，唯讀盤點也只產生本機證據，不提交 SDK 交易或寫入教會資料。</summary>
    [Fact]
    public void Run_ReadOnlyInspectionReportsMissingSeedRowsWithoutWriting()
    {
        var target = OrganizationCatalog.LoadDefault().GetTest("goodshepherd20");
        var service = new SeedOrganizationService(Guid.NewGuid(), "g301");
        var connector = new SeedConnector(service);
        var directory = Directory.CreateTempSubdirectory("gs2-seed-inspect-");
        try
        {
            var sharedLocks = Path.Combine(directory.FullName, "d365-locks");
            Directory.CreateDirectory(sharedLocks);
            var lockDirectory = Path.Combine(directory.FullName, "locks");
            Directory.CreateDirectory(lockDirectory);
            var started = TimeProvider.System.GetLocalNow();
            File.WriteAllText(Path.Combine(lockDirectory, G3SamplingSdk.EnvironmentLockName),
                "lane=C wp=G3-0 start=" + started.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " purpose=G3Seed" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var result = Gs2SeedDeployment.Run(
                ["inspect-gs2-seed", "--org", "goodshepherd20", "--tenant-code", "g301"], target, connector,
                output, _ => { }, sharedLocks, Path.Combine(directory.FullName, "artifacts"),
                TimeSpan.FromSeconds(1), default);

            Assert.Equal(0, result);
            Assert.Equal(0, service.TransactionCount);
            Assert.Empty(service.Rows);
            Assert.Contains("verified=0; missing=95", output.ToString(), StringComparison.Ordinal);
            var artifacts = Directory.GetFiles(Path.Combine(directory.FullName, "artifacts", "goodshepherd20"),
                "seed-gs2-inspection.json", SearchOption.AllDirectories);
            Assert.Single(artifacts);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Published Create 欄位形狀任一項漂移時，必須在寫入前回傳失敗且交易計數維持零。</summary>
    [Theory]
    [InlineData("string-length")]
    [InlineData("lookup-target")]
    [InlineData("field-type")]
    [InlineData("choice-value")]
    [InlineData("field-audit")]
    [InlineData("required-level")]
    [InlineData("date-behavior")]
    [InlineData("missing-field")]
    public void Run_RejectsPublishedSeedFieldDriftBeforeWriting(string fault)
    {
        var target = OrganizationCatalog.LoadDefault().GetTest("goodshepherd20");
        var service = new SeedOrganizationService(Guid.NewGuid(), "g301", metadataFault: fault);
        var connector = new SeedConnector(service);
        var directory = Directory.CreateTempSubdirectory("gs2-seed-metadata-fault-");
        try
        {
            var sharedLocks = Path.Combine(directory.FullName, "d365-locks");
            Directory.CreateDirectory(sharedLocks);
            var lockDirectory = Path.Combine(directory.FullName, "locks");
            Directory.CreateDirectory(lockDirectory);
            var started = TimeProvider.System.GetLocalNow();
            File.WriteAllText(Path.Combine(lockDirectory, G3SamplingSdk.EnvironmentLockName),
                "lane=C wp=G3-0 start=" + started.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " purpose=G3Seed" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            Exception? failure = null;
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var result = Gs2SeedDeployment.Run(
                ["seed-gs2", "--org", "goodshepherd20", "--tenant-code", "g301"], target, connector,
                output, exception => failure = exception, sharedLocks, Path.Combine(directory.FullName, "artifacts"),
                TimeSpan.FromSeconds(1), default);

            Assert.Equal(1, result);
            Assert.IsType<InvalidDataException>(failure);
            Assert.Equal(0, service.TransactionCount);
            Assert.Empty(service.Rows);
            Assert.Empty(Directory.GetFiles(Path.Combine(directory.FullName, "artifacts", "goodshepherd20"),
                "seed-gs2-in-flight.json", SearchOption.AllDirectories));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>所有路由負例都使用不會回傳租約的連線替身，意外入場會留計數並立即失敗。</summary>
    private sealed class RejectConnection : IOrganizationConnector
    {
        internal int Attempts { get; private set; }

        public OrganizationLease Connect(string organization)
        {
            Attempts++;
            throw new InvalidOperationException("An out-of-scope seed command reached the connector.");
        }
    }

    /// <summary>測試專屬 connector 每次回傳同一 operation-local fake database；lease Dispose 不清資料庫狀態。</summary>
    private sealed class SeedConnector(SeedOrganizationService service) : IOrganizationConnector
    {
        public OrganizationLease Connect(string organization)
        {
            Assert.Equal("goodshepherd20", organization);
            return new OrganizationLease(service, static () => { });
        }
    }

    /// <summary>固定回應 goodshepherd20、g301、四把 Active key，僅支援種子查詢及原子 Create transaction。</summary>
    private sealed class SeedOrganizationService : IOrganizationService
    {
        private readonly Entity account;
        private readonly bool swapCreateResponses;
        private readonly string? metadataFault;

        /// <summary>建立單案合成教會；故障旗標只改變本次metadata回應或Create回覆，不共享案件狀態。</summary>
        internal SeedOrganizationService(Guid tenantId, string code, bool swapCreateResponses = false, string? metadataFault = null)
        {
            this.swapCreateResponses = swapCreateResponses;
            this.metadataFault = metadataFault;
            account = new Entity("account", tenantId)
            {
                ["new_tenantcode"] = code,
                ["new_product"] = "GoodShepherd2",
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            };
        }

        internal Guid TenantId => account.Id;
        internal int TransactionCount { get; private set; }
        internal List<Entity> Rows { get; } = [];

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is RetrieveCurrentOrganizationRequest)
                return new RetrieveCurrentOrganizationResponse
                {
                    Results = { ["Detail"] = new OrganizationDetail
                        { OrganizationId = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), UniqueName = "goodshepherd20", OrganizationVersion = "9.1.49.13" } }
                };
            if (request is RetrieveEntityRequest metadataRequest)
                return ReadMetadata(metadataRequest.LogicalName);
            if (request is ExecuteTransactionRequest transaction)
                return ExecuteTransaction(transaction);
            throw new NotSupportedException("The focused seed service received an unexpected SDK message.");
        }

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            var expression = Assert.IsType<QueryExpression>(query);
            if (expression.EntityName == "account")
                return new EntityCollection([CopySelected(account, expression.ColumnSet)]);
            var candidates = Rows.Where(row => row.LogicalName == expression.EntityName &&
                row.GetAttributeValue<EntityReference>("new_tenantid")?.Id == TenantId).ToArray();
            return new EntityCollection(candidates.Select(row => CopySelected(row, expression.ColumnSet)).ToList());
        }

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotSupportedException();
        public Guid Create(Entity entity) => throw new NotSupportedException("Seeds must use one ExecuteTransactionRequest.");
        public void Update(Entity entity) => throw new NotSupportedException("Seed reruns never update rows.");
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();

        private RetrieveEntityResponse ReadMetadata(string entityName)
        {
            var keyDefinition = entityName switch
            {
                "new_servicerole" => ("new_ak_servicerole", new[] { "new_tenantid", "new_code" }),
                "new_conflictgroup" => ("new_ak_conflictgroup", new[] { "new_tenantid", "new_code" }),
                "new_conflictmember" => ("new_ak_conflictmember", new[] { "new_conflictgroupid", "new_serviceroleid" }),
                "new_leavetype" => ("new_ak_leavetype", new[] { "new_tenantid", "new_code", "new_version" }),
                _ => throw new NotSupportedException()
            };
            var key = new EntityKeyMetadata { MetadataId = Guid.NewGuid(), LogicalName = keyDefinition.Item1, KeyAttributes = keyDefinition.Item2 };
            SchemaMetadataTests.MetadataService.SetResponse(key, "EntityKeyIndexStatus", EntityKeyIndexStatus.Active);
            var metadata = new EntityMetadata
            {
                MetadataId = Guid.NewGuid(), LogicalName = entityName, OwnershipType = OwnershipTypes.UserOwned,
                IsAuditEnabled = new BooleanManagedProperty(true)
            };
            SchemaMetadataTests.MetadataService.SetResponse(metadata, "Attributes", BuildSeedAttributes(entityName));
            ApplyMetadataFault(entityName, metadata.Attributes!);
            SchemaMetadataTests.MetadataService.SetResponse(metadata, "IsOptimisticConcurrencyEnabled", true);
            SchemaMetadataTests.MetadataService.SetResponse(metadata, "Keys", new[] { key });
            return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } };
        }

        /// <summary>建立獨立的四表欄位metadata控制組，選項與Lookup目標不由產品契約常數產生。</summary>
        private static AttributeMetadata[] BuildSeedAttributes(string entityName) => entityName switch
        {
            "new_servicerole" =>
            [
                StringAttribute("new_name", 100, AttributeRequiredLevel.ApplicationRequired),
                LookupAttribute("new_tenantid", "account", AttributeRequiredLevel.ApplicationRequired),
                StringAttribute("new_code", 50, AttributeRequiredLevel.ApplicationRequired),
                ChoiceAttribute("new_category", [100000000, 100000001, 100000002, 100000003, 100000004, 100000005, 100000006, 100000007], AttributeRequiredLevel.None),
                StringAttribute("new_aliases", 200, AttributeRequiredLevel.None),
                IntegerAttribute("new_requiredcount", AttributeRequiredLevel.None),
                ChoiceAttribute("new_isactive", [100000000, 100000001], AttributeRequiredLevel.None),
                StringAttribute("new_qualification", 200, AttributeRequiredLevel.None)
            ],
            "new_conflictgroup" =>
            [
                StringAttribute("new_name", 100, AttributeRequiredLevel.ApplicationRequired),
                LookupAttribute("new_tenantid", "account", AttributeRequiredLevel.ApplicationRequired),
                StringAttribute("new_code", 50, AttributeRequiredLevel.ApplicationRequired),
                ChoiceAttribute("new_level", [100000000, 100000001], AttributeRequiredLevel.None)
            ],
            "new_conflictmember" =>
            [
                StringAttribute("new_name", 100, AttributeRequiredLevel.ApplicationRequired),
                LookupAttribute("new_tenantid", "account", AttributeRequiredLevel.ApplicationRequired),
                LookupAttribute("new_conflictgroupid", "new_conflictgroup", AttributeRequiredLevel.ApplicationRequired),
                LookupAttribute("new_serviceroleid", "new_servicerole", AttributeRequiredLevel.ApplicationRequired)
            ],
            "new_leavetype" =>
            [
                StringAttribute("new_name", 100, AttributeRequiredLevel.ApplicationRequired),
                LookupAttribute("new_tenantid", "account", AttributeRequiredLevel.ApplicationRequired),
                StringAttribute("new_code", 30, AttributeRequiredLevel.ApplicationRequired),
                IntegerAttribute("new_version", AttributeRequiredLevel.ApplicationRequired),
                MemoAttribute("new_rules", 2000, AttributeRequiredLevel.None),
                DateAttribute("new_effectivefrom")
            ],
            _ => throw new NotSupportedException()
        };

        /// <summary>在單一欄位套用一種結構故障，讓每個拒絕斷言都能到達指定 Published gate。</summary>
        private void ApplyMetadataFault(string entityName, AttributeMetadata[] attributes)
        {
            var faultName = metadataFault switch
            {
                "string-length" when entityName == "new_servicerole" => "new_code",
                "lookup-target" when entityName == "new_servicerole" => "new_tenantid",
                "field-type" when entityName == "new_leavetype" => "new_rules",
                "choice-value" when entityName == "new_servicerole" => "new_category",
                "field-audit" when entityName == "new_conflictmember" => "new_tenantid",
                "required-level" when entityName == "new_leavetype" => "new_version",
                "date-behavior" when entityName == "new_leavetype" => "new_effectivefrom",
                "missing-field" when entityName == "new_conflictmember" => "new_serviceroleid",
                _ => null
            };
            if (faultName is null) return;
            var index = Enumerable.Range(0, attributes.Length).Single(position => attributes[position].LogicalName == faultName);
            switch (metadataFault)
            {
                case "string-length": ((StringAttributeMetadata)attributes[index]).MaxLength++; break;
                case "lookup-target": ((LookupAttributeMetadata)attributes[index]).Targets = ["contact"]; break;
                case "field-type": attributes[index] = StringAttribute(faultName, 2000, AttributeRequiredLevel.None); break;
                case "choice-value": ((PicklistAttributeMetadata)attributes[index]).OptionSet.Options.RemoveAt(7); break;
                case "field-audit": attributes[index].IsAuditEnabled = new BooleanManagedProperty(false); break;
                case "required-level": attributes[index].RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None); break;
                case "date-behavior": ((DateTimeAttributeMetadata)attributes[index]).DateTimeBehavior = DateTimeBehavior.UserLocal; break;
                case "missing-field": attributes[index] = StringAttribute("unmapped_field", 100, AttributeRequiredLevel.None); break;
            }
        }

        /// <summary>建立具有明列長度、目標、選項及稽核屬性的單案合成欄位。</summary>
        private static T Configure<T>(T attribute, AttributeRequiredLevel requiredLevel) where T : AttributeMetadata
        {
            attribute.MetadataId = Guid.NewGuid();
            attribute.RequiredLevel = new AttributeRequiredLevelManagedProperty(requiredLevel);
            attribute.IsAuditEnabled = new BooleanManagedProperty(true);
            return attribute;
        }

        private static StringAttributeMetadata StringAttribute(string name, int maxLength, AttributeRequiredLevel requiredLevel) =>
            Configure(new StringAttributeMetadata { LogicalName = name, MaxLength = maxLength }, requiredLevel);

        private static MemoAttributeMetadata MemoAttribute(string name, int maxLength, AttributeRequiredLevel requiredLevel) =>
            Configure(new MemoAttributeMetadata { LogicalName = name, MaxLength = maxLength }, requiredLevel);

        private static LookupAttributeMetadata LookupAttribute(string name, string target, AttributeRequiredLevel requiredLevel) =>
            Configure(new LookupAttributeMetadata { LogicalName = name, Targets = [target] }, requiredLevel);

        private static IntegerAttributeMetadata IntegerAttribute(string name, AttributeRequiredLevel requiredLevel) =>
            Configure(new IntegerAttributeMetadata { LogicalName = name }, requiredLevel);

        private static PicklistAttributeMetadata ChoiceAttribute(string name, int[] values, AttributeRequiredLevel requiredLevel)
        {
            var attribute = new PicklistAttributeMetadata { LogicalName = name, OptionSet = new OptionSetMetadata() };
            foreach (var value in values) attribute.OptionSet.Options.Add(new OptionMetadata(new Label("合成", 1028), value));
            return Configure(attribute, requiredLevel);
        }

        private static DateTimeAttributeMetadata DateAttribute(string name) =>
            Configure(new DateTimeAttributeMetadata { LogicalName = name, Format = DateTimeFormat.DateOnly, DateTimeBehavior = DateTimeBehavior.DateOnly }, AttributeRequiredLevel.None);

        private ExecuteTransactionResponse ExecuteTransaction(ExecuteTransactionRequest transaction)
        {
            TransactionCount++;
            Assert.True(transaction.ReturnResponses);
            var candidateRows = Rows.Select(Clone).ToList();
            var responses = new OrganizationResponseCollection();
            foreach (var request in transaction.Requests)
            {
                var create = Assert.IsType<CreateRequest>(request);
                var row = Clone(create.Target);
                row.Id = Guid.NewGuid();
                foreach (var pair in row.Attributes.ToArray())
                {
                    if (pair.Value is EntityReference { Id: var id } reference && id == Guid.Empty)
                        row[pair.Key] = ResolveReference(reference, candidateRows);
                }
                row["statecode"] = new OptionSetValue(0);
                candidateRows.Add(row);
                responses.Add(new CreateResponse { Results = { ["id"] = row.Id } });
            }
            Rows.Clear();
            Rows.AddRange(candidateRows);
            if (swapCreateResponses)
                (responses[0], responses[1]) = (responses[1], responses[0]);
            return new ExecuteTransactionResponse { Results = { ["Responses"] = responses } };
        }

        private static EntityReference ResolveReference(EntityReference reference, IReadOnlyList<Entity> rows)
        {
            var target = rows.SingleOrDefault(row => row.LogicalName == reference.LogicalName &&
                reference.KeyAttributes.All(pair => AttributeMatches(ReadAttribute(row, pair.Key), pair.Value)));
            if (target is null) throw new InvalidDataException("A seed alternate-key lookup did not resolve in transaction order.");
            return new EntityReference(target.LogicalName, target.Id);
        }

        private static bool AttributeMatches(object? actual, object? expected) => (actual, expected) switch
        {
            (EntityReference left, EntityReference right) => left.Id == right.Id && left.LogicalName == right.LogicalName,
            (EntityReference left, Guid right) => left.Id == right,
            (OptionSetValue left, OptionSetValue right) => left.Value == right.Value,
            _ => Equals(actual, expected)
        };

        private static object? ReadAttribute(Entity row, string name) =>
            row.Attributes.TryGetValue(name, out var value) ? value : null;

        private static Entity CopySelected(Entity source, ColumnSet columns)
        {
            var clone = new Entity(source.LogicalName, source.Id);
            foreach (var name in columns.Columns)
                if (source.Attributes.TryGetValue(name, out var value)) clone[name] = CloneValue(value);
            return clone;
        }

        private static Entity Clone(Entity source)
        {
            var clone = new Entity(source.LogicalName, source.Id);
            foreach (var pair in source.Attributes) clone[pair.Key] = CloneValue(pair.Value);
            foreach (var pair in source.KeyAttributes) clone.KeyAttributes.Add(pair.Key, CloneValue(pair.Value)!);
            return clone;
        }

        private static object? CloneValue(object? value) => value switch
        {
            EntityReference reference => CloneReference(reference),
            OptionSetValue option => new OptionSetValue(option.Value),
            _ => value
        };

        private static EntityReference CloneReference(EntityReference reference)
        {
            var clone = new EntityReference(reference.LogicalName, reference.Id);
            foreach (var pair in reference.KeyAttributes)
                clone.KeyAttributes.Add(pair.Key, CloneValue(pair.Value)!);
            return clone;
        }
    }
}
