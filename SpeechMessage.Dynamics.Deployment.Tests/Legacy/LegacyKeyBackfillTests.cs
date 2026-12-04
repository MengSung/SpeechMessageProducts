/*
 * 檔案整體說明
 *
 * 目的與定位：以單案例持有的合成 IOrganizationService 驗證 G2-0 舊資料補鍵。
 * 主要情境：合成來源只公開六個固定舊表的鍵欄與列版本，每次讀取都複製列，模擬伺服器快照與寫入隔離。
 * 驗證缺欄、空字串、非空值、衝突、發布結構、組織不符及資料更新競態，並核對 SDK 寫入欄位與 RowVersion。
 * 使用邊界與維護：替身只持有記憶體資料。CLI 合成案例獨占暫存鎖目錄，確認租約歸還後在 finally 清理。
 * 各測試無網路連線或背景工作，不能當作實機證據。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Legacy;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Legacy;

/// <summary>覆蓋部署核心的組織邊界、唯讀盤點、只補空值與伺服器競態拒絕。</summary>
public sealed class LegacyKeyBackfillTests
{
    private const string Table = "new_present_record";
    private const string Column = "new_dedupekey";

    /// <summary>缺欄與空字串各補一次，已有值及只含空格的非空字串保留，重跑零筆寫入。</summary>
    [Fact]
    public void Legacy_Backfill_OnlyEmptyRows()
    {
        var service = new MemoryService();
        var absent = service.Add(Table, Column, null);
        var empty = service.Add(Table, Column, "");
        var existing = service.Add(Table, Column, "existing");
        var spaces = service.Add(Table, Column, " ");

        var result = LegacyKeyBackfill.Run(service, apply: true, CancellationToken.None);
        var report = Assert.Single(result, item => item.Entity == Table);
        Assert.Equal(2, report.EmptyRows);
        Assert.Equal(2, report.FilledRows);
        Assert.Equal(0, report.Conflicts);
        Assert.Equal($"legacy:{absent.Id:N}", absent.GetAttributeValue<string>(Column));
        Assert.Equal($"legacy:{empty.Id:N}", empty.GetAttributeValue<string>(Column));
        Assert.Equal("existing", existing.GetAttributeValue<string>(Column));
        Assert.Equal(" ", spaces.GetAttributeValue<string>(Column));
        Assert.All(LegacyKeyBackfill.Run(service, apply: true, CancellationToken.None), item => Assert.Equal(0, item.FilledRows));
        Assert.Equal(2, service.Writes);
    }

    /// <summary>付款舊列的編號須容納完整正式 GUID，並符合收費單欄位長度上限 40。</summary>
    [Fact]
    public void Legacy_Backfill_MerchantOrderNumberFitsDeclaredColumn()
    {
        var service = new MemoryService();
        var row = service.Add("new_fee", "new_merchantorderno", null);

        var result = LegacyKeyBackfill.Run(service, apply: true, CancellationToken.None);

        var count = Assert.Single(result, item => item.Entity == "new_fee");
        Assert.Equal(1, count.FilledRows);
        var value = row.GetAttributeValue<string>("new_merchantorderno");
        Assert.Equal(39, value.Length);
        Assert.Equal(row.Id, Guid.ParseExact(value["legacy:".Length..], "N"));
    }

    /// <summary>只讀模式完整盤點六表，回傳筆數且不寫入稽核資料或業務列。</summary>
    [Fact]
    public void Legacy_Backfill_InspectionCountsWithoutWriting()
    {
        var service = new MemoryService();
        service.Add(Table, Column, null);
        service.Add("new_fee", "new_merchantorderno", "kept");

        var result = LegacyKeyBackfill.Run(service, apply: false, CancellationToken.None);

        Assert.Equal(["new_present_record", "new_group_present_weekly_report", "new_registration_form",
            "new_fee", "new_dedication", "new_dedication_booking"], result.Select(item => item.Entity));
        Assert.Equal(1, result[0].EmptyRows);
        Assert.Equal(1, result[3].TotalRows);
        Assert.Equal(0, service.Writes);
    }

    /// <summary>完整產品批次沿用真盤點入口，對空值或衝突停止，準備就緒時六表各只讀一次。</summary>
    /// <param name="fault">空值、最後一表重複，或已準備好的合成資料。</param>
    [Theory]
    [InlineData("empty")]
    [InlineData("duplicate")]
    [InlineData("ready")]
    public void G2_Product_Ready_Gate_Requires_Complete_Conflict_Free_Data(string fault)
    {
        var service = new MemoryService();
        service.Add(Table, Column, fault == "empty" ? null : "prepared");
        service.Add("new_dedication_booking", "new_merchantorderno", "order");
        if (fault == "duplicate")
            service.Add("new_dedication_booking", "new_merchantorderno", "ORDER");
        if (fault == "ready")
            G2ProductPhase.RequirePreparedRows(service, CancellationToken.None);
        else
            Assert.Throws<InvalidDataException>(() => G2ProductPhase.RequirePreparedRows(service, CancellationToken.None));
        Assert.Equal(6, service.Queries);
        Assert.Equal(0, service.Writes);
    }

    /// <summary>最後一個表已有重複值或與產生值衝突時，任何表的第一筆更新都不得提交。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Legacy_Backfill_ConflictsInLastTableStopAllWrites(bool generatedCollision)
    {
        var service = new MemoryService();
        var untouched = service.Add(Table, Column, null);
        var last = service.Add("new_dedication_booking", "new_merchantorderno", generatedCollision ? null : "existing");
        service.Add("new_dedication_booking", "new_merchantorderno",
            generatedCollision ? $"LEGACY:{last.Id:N} " : "EXISTING ");

        var result = LegacyKeyBackfill.Run(service, apply: true, CancellationToken.None);

        Assert.Equal(1, result[^1].Conflicts);
        Assert.False(untouched.Contains(Column));
        Assert.Equal(0, service.Writes);
    }

    /// <summary>在掃描與更新之間寫入另一個非空值，再確認版本拒絕會保留該值及停止後續寫入。</summary>
    [Fact]
    public void Legacy_Backfill_ConcurrentValueIsPreserved()
    {
        var service = new MemoryService { WriteConcurrently = true };
        var row = service.Add(Table, Column, null);

        var failure = Assert.Throws<FaultException<OrganizationServiceFault>>(
            () => LegacyKeyBackfill.Run(service, apply: true, CancellationToken.None));

        Assert.Equal(unchecked((int)0x80060882), failure.Detail.ErrorCode);
        Assert.Equal("concurrent", row.GetAttributeValue<string>(Column));
        Assert.Equal(0, service.Writes);
    }

    /// <summary>連到 construction 時只允許取得組織識別，任何資料列讀取或更新均拒絕。</summary>
    [Fact]
    public void Legacy_Backfill_RejectsWrongOrganizationBeforeReadingRows()
    {
        var service = new MemoryService { Organization = "construction" };

        Assert.Throws<InvalidDataException>(() => LegacyKeyBackfill.Run(service, apply: true, CancellationToken.None));
        Assert.Equal(0, service.Queries);
        Assert.Equal(0, service.Writes);
    }

    /// <summary>最後一表的空值缺列版本時先拒絕整份候選，較早表也不能先寫。</summary>
    [Fact]
    public void Legacy_Backfill_RejectsMissingVersionBeforeAnyWrite()
    {
        var service = new MemoryService();
        service.Add(Table, Column, null);
        var last = service.Add("new_dedication_booking", "new_merchantorderno", null);
        last.Attributes.Remove("versionnumber");

        Assert.Throws<InvalidDataException>(() => LegacyKeyBackfill.Run(service, apply: true, CancellationToken.None));
        Assert.Equal(0, service.Writes);
    }

    /// <summary>最後一表尚未發布正確的鍵欄時，先拒絕整批資料查詢與更新。</summary>
    [Fact]
    public void Legacy_Backfill_RejectsMissingPublishedColumnBeforeReadingRows()
    {
        var service = new MemoryService { MissingColumnTable = "new_dedication_booking" };
        service.Add(Table, Column, null);

        Assert.Throws<InvalidDataException>(() => LegacyKeyBackfill.Run(service, apply: true, CancellationToken.None));
        Assert.Equal(0, service.Queries);
        Assert.Equal(0, service.Writes);
    }

    /// <summary>從真部署分流驗證唯讀及套用的資料差異、計數遮蔽和單一 SDK 租約歸還。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Legacy_Backfill_CliScopesRunAndReturnsLease(bool apply)
    {
        var service = new MemoryService();
        var row = service.Add(Table, Column, null);
        var connector = new MemoryConnector(service);
        var root = Directory.CreateTempSubdirectory("gs2-backfill-test-");
        try
        {
            using var output = new StringWriter();
            var args = new[] { "backfill-legacy-keys", "--org", "goodshepherd20" };
            if (apply) args = [.. args, "--apply"];

            var exit = DeploymentCli.RunSynthetic(args, connector, output, failure => throw failure, root.FullName);

            Assert.Equal(0, exit);
            Assert.Equal(1, connector.Connects);
            Assert.Equal(1, connector.Returns);
            Assert.Equal(apply ? 1 : 0, service.Writes);
            Assert.Contains(apply ? "filled=1" : "empty=1 conflicts=0 filled=0", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(row.Id.ToString("N"), output.ToString(), StringComparison.Ordinal);
            Assert.Equal(apply, File.Exists(Path.Combine(root.FullName, ".synthetic-shared-locks", "goodshepherd20.lock")));
        }
        finally
        {
            // 此路徑由本案例獨占建立，範圍只含合成鎖及本案 artifacts。
            root.Delete(recursive: true);
        }
    }

    /// <summary>錯誤組織與未定義的同名旗標須在 SDK 租用前拒絕。</summary>
    [Theory]
    [InlineData("construction", "--apply")]
    [InlineData("goodshepherd20", "--unknown")]
    public void Legacy_Backfill_CliRejectsOutOfScopeArguments(string org, string option)
    {
        var connector = new MemoryConnector(new MemoryService());
        using var output = new StringWriter();

        var exit = DeploymentCli.Run(["backfill-legacy-keys", "--org", org, option], connector, output, failure => throw failure);

        Assert.Equal(2, exit);
        Assert.Equal(0, connector.Connects);
    }

    /// <summary>合成 CLI 只借用本案服務，歸還時遞增可核對計數，無真正網路連線。</summary>
    private sealed class MemoryConnector(MemoryService service) : IOrganizationConnector
    {
        /// <summary>累計已建立的租約，錯誤目標或參數時應維持零。</summary>
        internal int Connects { get; private set; }

        /// <summary>累計已釋放租約，正常命令退出時等於已建立數。</summary>
        internal int Returns { get; private set; }

        /// <summary>借出單一合成 SDK，核對 CLI 已選定白名單組織。</summary>
        public OrganizationLease Connect(string organization)
        {
            Assert.Equal("goodshepherd20", organization);
            Connects++;
            return new OrganizationLease(service, () => Returns++);
        }
    }

    /// <summary>每個測試獨立持有列與計數，回應只模擬此契約使用的同步 SDK 行為。</summary>
    private sealed class MemoryService : IOrganizationService
    {
        private readonly Dictionary<Guid, Entity> rows = [];

        /// <summary>代表伺服器回傳的組織唯名，測試以不同組織故障注入。</summary>
        internal string Organization { get; init; } = "goodshepherd20";

        /// <summary>指定鍵欄未出現在已發布 metadata 的合成故障。</summary>
        internal string? MissingColumnTable { get; init; }

        /// <summary>第一個更新請求前，在伺服器候選上模擬外部 writer 增加版本。</summary>
        internal bool WriteConcurrently { get; init; }

        /// <summary>觀測成功更新總數，版本衝突不增加筆數。</summary>
        internal int Writes { get; private set; }

        /// <summary>觀測資料列查詢數，組織拒絕時應為零。</summary>
        internal int Queries { get; private set; }

        /// <summary>建立一筆合成伺服器資料，null 模擬沒有屬性的 SDK 回應。</summary>
        internal Entity Add(string table, string column, string? value)
        {
            var row = new Entity(table, Guid.NewGuid()) { ["versionnumber"] = 1L };
            if (value is not null) row[column] = value;
            rows.Add(row.Id, row);
            return row;
        }

        /// <summary>只接受固定兩欄與正式主鍵排序，回傳脫離伺服器集合的單頁資料。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            Queries++;
            var expression = Assert.IsType<QueryExpression>(query);
            Assert.False(expression.ColumnSet.AllColumns);
            Assert.Equal(2, expression.ColumnSet.Columns.Count);
            Assert.Contains("versionnumber", expression.ColumnSet.Columns);
            Assert.Equal(expression.EntityName + "id", Assert.Single(expression.Orders).AttributeName);
            var copies = rows.Values.Where(row => row.LogicalName == expression.EntityName)
                .Select(row =>
                {
                    var copy = new Entity(row.LogicalName, row.Id);
                    copy.Attributes.AddRange(row.Attributes);
                    return copy;
                });
            return new EntityCollection(copies.ToList());
        }

        /// <summary>回應組織識別，或原子比較版本後提交精確欄位，保留真 SDK 故障形狀。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is RetrieveCurrentOrganizationRequest)
                return new RetrieveCurrentOrganizationResponse
                {
                    Results = { ["Detail"] = new OrganizationDetail { UniqueName = Organization, OrganizationId = Guid.NewGuid() } }
                };

            if (request is RetrieveEntityRequest retrieve)
            {
                Assert.False(retrieve.RetrieveAsIfPublished);
                var table = retrieve.LogicalName;
                var (field, length) = table switch
                {
                    "new_present_record" => ("new_dedupekey", 150),
                    "new_group_present_weekly_report" or "new_registration_form" => ("new_dedupekey", 100),
                    "new_fee" or "new_dedication" or "new_dedication_booking" => ("new_merchantorderno", 40),
                    _ => throw new InvalidOperationException("Unexpected synthetic table.")
                };
                var detail = new EntityMetadata { LogicalName = table };
                AttributeMetadata[] attributes = table == MissingColumnTable
                    ? []
                    : [new StringAttributeMetadata { LogicalName = field, MaxLength = length, IsValidForUpdate = true }];
                foreach (var attribute in attributes)
                    typeof(AttributeMetadata).GetProperty(nameof(AttributeMetadata.IsValidForRead))!.SetValue(attribute, true);
                typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(detail, attributes);
                typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(detail, true);
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = detail } };
            }

            var update = Assert.IsType<UpdateRequest>(request);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            var (column, value) = Assert.Single(update.Target.Attributes);
            var row = rows[update.Target.Id];
            Assert.Equal(row.LogicalName, update.Target.LogicalName);
            if (WriteConcurrently)
            {
                row[column] = "concurrent";
                row["versionnumber"] = 2L;
            }

            if (update.Target.RowVersion != row.GetAttributeValue<long>("versionnumber").ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060882) });

            Assert.True(string.IsNullOrEmpty(row.GetAttributeValue<string>(column)));
            row[column] = value;
            row["versionnumber"] = 2L;
            Writes++;
            return new UpdateResponse();
        }

        /// <summary>補鍵不建立列，意外呼叫一律拒絕。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();

        /// <summary>沒有版本條件的更新必須拒絕。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();

        /// <summary>補鍵無刪除權限。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();

        /// <summary>回填作業只以同一分頁讀取投影，禁止額外資料載入。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotSupportedException();

        /// <summary>回填作業不改業務關聯。</summary>
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();

        /// <summary>回填作業不移除業務關聯。</summary>
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
    }
}
