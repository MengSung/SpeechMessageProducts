/*
檔案整體說明

目的與定位：驗證線 C F12 錨點盤點命令只讀固定 goodshepherd20 的單一 `new_f12clockauthority` 列，並將資料列作者與修改者明確區分於時鐘權威來源證明。
主要流程：每個測例建立全新的記憶體 SDK 替身，回傳固定複本與 caller，再以有界查詢回傳錨點資料。測試核對完整欄位、主鍵、建立／修改／代辦身分、UTC、版本與十進位計數，並驗證不存在、重複、欄型錯誤及錯複本處理。
擁有權與隔離：替身只屬單一同步測例，不共享可變狀態或連線；所有 Create、Update、Delete、Associate、Disassociate 呼叫均記錄後拒絕。每個結果在測例中立即解析並釋放 JSON 文件，不留持有資料列或 SDK 租約的背景工作。
故障注入及決定性斷言：注入重複列、非規範 GUID、錯組織及缺少作者時，核心必須拒絕整份結果且不得發生寫入。成功回執明確標示 `ReadbackOnly_IndependentWriterNotVerified`，因此不會把資料列存在誤當成獨立錨點 writer 或高水位服務已核實。
驗證方式：部署測試專案的 F12ClockAuthorityInventory 定向 Release 測試；此合成驗證不連線 D365，也不代表實機資料已讀回。
*/
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests;

/// <summary>保護 F12 時鐘錨點唯讀盤點的複本、欄位完整性及不冒充權威契約。</summary>
public sealed class F12ClockAuthorityInventoryTests
{
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid CallerId = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid CreatedById = new("22222222-2222-4222-8222-222222222222");
    private static readonly Guid ModifiedById = new("33333333-3333-4333-8333-333333333333");
    private static readonly Guid OnBehalfById = new("44444444-4444-4444-8444-444444444444");
    private static readonly string[] ExpectedColumns =
    [
        "createdby", "createdon", "modifiedby", "modifiedon", "modifiedonbehalfby", "new_anchorticks",
        "new_anchorutc", "new_bootidentity", "new_epoch", "new_highwaterutc", "new_host", "new_maxwallskewms",
        "new_name", "new_tickfrequency", "new_validthroughutc", "versionnumber"
    ];

    /// <summary>唯一錨點讀回作者與更新者及版本，並明確保留「非獨立權威證明」結論。</summary>
    [Fact]
    public void Inventory_ReadsExactRowAndAuditPrincipalsWithoutWriting()
    {
        var service = new ClockAuthorityService();
        using var document = JsonDocument.Parse(DeploymentCli.ReadF12ClockAuthorityInventory(service, default));
        var root = document.RootElement;
        var row = Assert.Single(root.GetProperty("rows").EnumerateArray());

        Assert.True(root.GetProperty("exists").GetBoolean());
        Assert.Equal("goodshepherd20", root.GetProperty("organization").GetString());
        Assert.Equal(CallerId, root.GetProperty("collectorUserId").GetGuid());
        Assert.Equal("ReadbackOnly_IndependentWriterNotVerified", root.GetProperty("authorityConclusion").GetString());
        Assert.Equal(ClockAuthorityService.RowId, row.GetProperty("rowId").GetGuid());
        Assert.Equal("D365APP01", row.GetProperty("name").GetString());
        Assert.Equal("D365APP01", row.GetProperty("host").GetString());
        Assert.Equal(CreatedById, row.GetProperty("createdBy").GetGuid());
        Assert.Equal(ModifiedById, row.GetProperty("modifiedBy").GetGuid());
        Assert.Equal(OnBehalfById, row.GetProperty("modifiedOnBehalfBy").GetGuid());
        Assert.Equal(41L, row.GetProperty("versionNumber").GetInt64());
        Assert.Equal("Utc", row.GetProperty("createdOnKind").GetString());
        Assert.Equal("Utc", row.GetProperty("modifiedOnKind").GetString());
        Assert.Equal(900000000000L, row.GetProperty("anchorTicks").GetInt64());
        Assert.Equal(10000000L, row.GetProperty("tickFrequency").GetInt64());
        Assert.Equal(1, service.QueryCount);
        Assert.Equal(0, service.WriteCalls);
    }

    /// <summary>唯讀查無錨點仍回報明確不存在，不補造資料或以本機時間代替。</summary>
    [Fact]
    public void Inventory_ReportsMissingAuthorityRowWithoutInventingOne()
    {
        var service = new ClockAuthorityService { Missing = true };
        using var document = JsonDocument.Parse(DeploymentCli.ReadF12ClockAuthorityInventory(service, default));

        Assert.False(document.RootElement.GetProperty("exists").GetBoolean());
        Assert.Empty(document.RootElement.GetProperty("rows").EnumerateArray());
        Assert.Equal("ReadbackOnly_IndependentWriterNotVerified",
            document.RootElement.GetProperty("authorityConclusion").GetString());
        Assert.Equal(0, service.WriteCalls);
    }

    /// <summary>重複名稱、錯複本及稽核作者缺漏均拒絕完整回執，寫入 API 不可被碰觸。</summary>
    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    public void Inventory_RejectsDuplicateOrInvalidAuthorityEvidence(bool wrongOrganization, bool duplicate, bool missingAuthor)
    {
        var service = new ClockAuthorityService
        {
            WrongOrganization = wrongOrganization,
            Duplicate = duplicate,
            MissingAuthor = missingAuthor
        };

        Assert.Throws<InvalidDataException>(() => DeploymentCli.ReadF12ClockAuthorityInventory(service, default));
        Assert.Equal(wrongOrganization ? 0 : 1, service.QueryCount);
        Assert.Equal(0, service.WriteCalls);
    }

    /// <summary>非規範開機 GUID 或非 UTC 時間不得被正規化後誤認為有效錨點。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Inventory_RejectsNoncanonicalBootOrNonUtcTimestamp(bool malformedBoot, bool localTimestamp)
    {
        var service = new ClockAuthorityService { MalformedBoot = malformedBoot, LocalTimestamp = localTimestamp };

        Assert.Throws<InvalidDataException>(() => DeploymentCli.ReadF12ClockAuthorityInventory(service, default));
        Assert.Equal(0, service.WriteCalls);
    }

    /// <summary>系統稽核時間保留 SDK DateTime.Kind，不將其誤當錨點的 UTC 欄位校驗。</summary>
    [Fact]
    public void Inventory_PreservesSystemAuditTimestampKindWithoutPromotingItToAuthority()
    {
        var service = new ClockAuthorityService { LocalAuditTimestamp = true };
        using var document = JsonDocument.Parse(DeploymentCli.ReadF12ClockAuthorityInventory(service, default));
        var row = Assert.Single(document.RootElement.GetProperty("rows").EnumerateArray());

        Assert.Equal("Local", row.GetProperty("createdOnKind").GetString());
        Assert.Equal("Local", row.GetProperty("modifiedOnKind").GetString());
        Assert.Equal("ReadbackOnly_IndependentWriterNotVerified",
            document.RootElement.GetProperty("authorityConclusion").GetString());
        Assert.Equal(0, service.WriteCalls);
    }

    /// <summary>正式命令將建置／測試組織以外的要求在 connector 前拒絕。</summary>
    [Fact]
    public void Command_RejectsConstructionBeforeConnecting()
    {
        var connector = new ClockAuthorityConnector(new ClockAuthorityService());
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var args = new[]
        {
            "inspect-f12-clock-authority", "--org", "construction", "--output",
            @"C:\outside\clock-authority-20261216-012800.json"
        };

        Assert.Equal(2, DeploymentCli.Run(args, connector, output, _ => { }));
        Assert.Equal(0, connector.Calls);
        Assert.DoesNotContain("rowId", output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>每個測例各自擁有一次性合成租約，關閉時立即歸還。</summary>
    private sealed class ClockAuthorityConnector(ClockAuthorityService service) : IOrganizationConnector
    {
        internal int Calls { get; private set; }

        /// <summary>只為固定測試組織借出當案記憶體服務。</summary>
        public OrganizationLease Connect(string name)
        {
            Assert.Equal("goodshepherd20", name);
            Calls++;
            return new OrganizationLease(service, static () => { });
        }
    }

    /// <summary>只接受固定組織核身及錨點列查詢，所有修改 API 一律拒絕。</summary>
    private sealed class ClockAuthorityService : IOrganizationService
    {
        internal static readonly Guid RowId = new("55555555-5555-4555-8555-555555555555");
        private static readonly DateTime Anchor = new(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);
        internal bool Missing { get; init; }
        internal bool WrongOrganization { get; init; }
        internal bool Duplicate { get; init; }
        internal bool MissingAuthor { get; init; }
        internal bool MalformedBoot { get; init; }
        internal bool LocalTimestamp { get; init; }
        internal bool LocalAuditTimestamp { get; init; }
        internal int QueryCount { get; private set; }
        internal int WriteCalls { get; private set; }

        /// <summary>僅回答本測例要求的固定複本與呼叫者識別。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is RetrieveCurrentOrganizationRequest)
            {
                var response = new RetrieveCurrentOrganizationResponse();
                response.Results["Detail"] = new OrganizationDetail
                {
                    UniqueName = "goodshepherd20",
                    OrganizationId = WrongOrganization ? Guid.NewGuid() : OrganizationId
                };
                return response;
            }
            if (request is WhoAmIRequest)
            {
                var response = new WhoAmIResponse();
                response.Results["OrganizationId"] = OrganizationId;
                response.Results["UserId"] = CallerId;
                return response;
            }
            throw new InvalidOperationException("Unexpected SDK request.");
        }

        /// <summary>核對固定實體、唯一鍵名、TopCount 與完整欄位集合後回傳可控的合成列。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            QueryCount++;
            var read = Assert.IsType<QueryExpression>(query);
            Assert.Equal("new_f12clockauthority", read.EntityName);
            Assert.Equal(2, read.TopCount);
            Assert.Equal(ExpectedColumns, read.ColumnSet.Columns.Order(StringComparer.Ordinal));
            var nameCondition = Assert.Single(read.Criteria.Conditions);
            Assert.Equal("new_name", nameCondition.AttributeName);
            Assert.Equal(ConditionOperator.Equal, nameCondition.Operator);
            Assert.Equal("D365APP01", Assert.Single(nameCondition.Values));
            if (Missing)
                return new EntityCollection();
            var rows = new System.Collections.Generic.List<Entity> { CreateRow(RowId) };
            if (Duplicate)
                rows.Add(CreateRow(Guid.NewGuid()));
            return new EntityCollection(rows);
        }

        /// <summary>此唯讀盤點不使用單列讀取，任何替身偏差都必須讓測例失敗。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) =>
            throw new InvalidOperationException("Unexpected SDK read.");

        /// <summary>拒絕新增以證明命令沒有資料列寫入權。</summary>
        public Guid Create(Entity entity) { WriteCalls++; throw new InvalidOperationException("Read-only inventory."); }
        /// <summary>拒絕更新以證明命令沒有資料列寫入權。</summary>
        public void Update(Entity entity) { WriteCalls++; throw new InvalidOperationException("Read-only inventory."); }
        /// <summary>拒絕刪除以證明命令沒有資料列寫入權。</summary>
        public void Delete(string entityName, Guid id) { WriteCalls++; throw new InvalidOperationException("Read-only inventory."); }
        /// <summary>拒絕關聯新增以證明命令沒有資料列寫入權。</summary>
        public void Associate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection relatedEntities)
        { WriteCalls++; throw new InvalidOperationException("Read-only inventory."); }
        /// <summary>拒絕關聯移除以證明命令沒有資料列寫入權。</summary>
        public void Disassociate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection relatedEntities)
        { WriteCalls++; throw new InvalidOperationException("Read-only inventory."); }

        /// <summary>建立欄位齊全的合成錨點列，測試可獨立注入結構與稽核差異。</summary>
        private Entity CreateRow(Guid id)
        {
            var row = new Entity("new_f12clockauthority", id)
            {
                ["new_name"] = "D365APP01",
                ["new_host"] = "D365APP01",
                ["new_bootidentity"] = MalformedBoot ? "55555555-5555-4555-8555-555555555555 " :
                    "55555555-5555-4555-8555-555555555555",
                ["new_epoch"] = 2,
                ["new_anchorutc"] = LocalTimestamp ? DateTime.SpecifyKind(Anchor, DateTimeKind.Local) : Anchor,
                ["new_anchorticks"] = "900000000000",
                ["new_tickfrequency"] = "10000000",
                ["new_highwaterutc"] = Anchor.AddMinutes(1),
                ["new_validthroughutc"] = Anchor.AddHours(1),
                ["new_maxwallskewms"] = 1000,
                ["createdon"] = LocalAuditTimestamp
                    ? DateTime.SpecifyKind(Anchor.AddMinutes(-1), DateTimeKind.Local)
                    : Anchor.AddMinutes(-1),
                ["modifiedon"] = LocalAuditTimestamp
                    ? DateTime.SpecifyKind(Anchor.AddMinutes(1), DateTimeKind.Local)
                    : Anchor.AddMinutes(1),
                ["modifiedby"] = new EntityReference("systemuser", ModifiedById),
                ["modifiedonbehalfby"] = new EntityReference("systemuser", OnBehalfById),
                ["versionnumber"] = 41L
            };
            if (!MissingAuthor)
                row["createdby"] = new EntityReference("systemuser", CreatedById);
            return row;
        }
    }
}
