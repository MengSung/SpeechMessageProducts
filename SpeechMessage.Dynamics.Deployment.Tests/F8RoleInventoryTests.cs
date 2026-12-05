/*
 * 檔案整體說明
 * 目的與定位：保護 C-038 依實際 F8 角色代碼選取種子之前的唯讀部署入口。
 * 主要流程：以合成 SDK 宣告測試組織身分，供應兩個不同教會的角色與其狀態。
 * 驗證查詢只取權威欄位、依代碼計數，錯複本、同教會重複代碼及未知參數皆不得發布結果。
 * 輸入與依賴：以正式部署 CLI、IOrganizationConnector 租約及合成 RetrieveMultiple 結果作為唯讀入口的依賴，輸出僅有角色代碼與狀態計數。
 * 使用邊界與維護：不允許寫入或查詢指派。替身、查詢及輸出只活在案例記憶體，沒有使用者、跨組織共用狀態、背景工作或外部資源。
 * 故障注入與驗證：以錯組織、錯複本、重複身份及附加寫入參數檢查入口拒絕。租約由 CLI 歸還並以計數查證；結果只證明離線契約。
 */
using System;
using System.IO;
using System.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests;

/// <summary>透過部署 CLI 真實入口驗證 F8 代碼盤點資料邊界。</summary>
public sealed class F8RoleInventoryTests
{
    /// <summary>即使兩間教會使用同名角色，兩筆均計入。輸出只有代碼彙總且歸還一次租約。</summary>
    [Fact]
    public void Inventory_ReadsOnlyCodesAndAggregatesAcrossTenants()
    {
        var service = new RoleService();
        var connector = new RoleConnector(service);
        using var output = new StringWriter();
        Assert.Equal(0, DeploymentCli.Run(["inspect-f8-roles", "--org", "goodshepherd20"],
            connector, output, _ => throw new InvalidOperationException("Unexpected inventory failure.")));
        Assert.Contains("member", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("admin", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(service.FirstTenant.ToString(), output.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, service.Queries);
        Assert.Equal(1, connector.Returns);
    }

    /// <summary>錯目標或不允許的參數在建立 SDK 租約前拒絕。</summary>
    [Theory]
    [InlineData("construction", null)]
    [InlineData("association", null)]
    [InlineData("goodshepherd20", "--apply")]
    public void Inventory_RejectsOtherOrganizationsAndWriteOptions(string organization, string? option)
    {
        var connector = new RoleConnector(new RoleService());
        using var output = new StringWriter();
        var args = new[] { "inspect-f8-roles", "--org", organization };
        if (option is not null) args = [.. args, option];
        Assert.Equal(2, DeploymentCli.Run(args, connector, output, _ => { }));
        Assert.Equal(0, connector.Calls);
    }

    /// <summary>錯複本 ID 或相同教會角色重複，失敗時不輸出角色資料並確定釋放租約。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Inventory_RejectsWrongCopyOrDuplicateRole(bool wrongCopy)
    {
        var service = new RoleService { WrongCopy = wrongCopy, DuplicateRole = !wrongCopy };
        var connector = new RoleConnector(service);
        using var output = new StringWriter();
        Assert.Equal(1, DeploymentCli.Run(["inspect-f8-roles", "--org", "goodshepherd20"],
            connector, output, _ => { }));
        Assert.DoesNotContain("member", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(wrongCopy ? 0 : 1, service.Queries);
        Assert.Equal(1, connector.Returns);
    }

    /// <summary>每案提供一個記憶體服務，以計數記錄借用及釋放。</summary>
    private sealed class RoleConnector(RoleService service) : IOrganizationConnector
    {
        internal int Calls { get; private set; }
        internal int Returns { get; private set; }
        /// <summary>借用案例的 SDK 替身，不持有外部連線。</summary>
        public OrganizationLease Connect(string name)
        {
            Assert.Equal("goodshepherd20", name);
            Calls++;
            return new OrganizationLease(service, () => Returns++);
        }
    }

    /// <summary>只支援組織核身與固定角色欄位查詢。所有寫入及停用的查詢入口均失敗。</summary>
    private sealed class RoleService : IOrganizationService
    {
        private static readonly string[] ExpectedColumns = ["new_code", "new_tenantid", "statecode"];
        internal Guid FirstTenant { get; } = Guid.NewGuid();
        internal bool WrongCopy { get; init; }
        internal bool DuplicateRole { get; init; }
        internal int Queries { get; private set; }
        /// <summary>模擬可區分同名其他複本的組織身分。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            Assert.IsType<RetrieveCurrentOrganizationRequest>(request);
            return new RetrieveCurrentOrganizationResponse
            {
                Results =
                {
                    ["Detail"] = new OrganizationDetail
                    {
                        UniqueName = "goodshepherd20",
                        OrganizationId = WrongCopy ? Guid.NewGuid() : new Guid("ec4d281b-bbe7-f111-8cce-00155d007916")
                    }
                }
            };
        }
        /// <summary>以兩筆角色同碼與一筆管理角色，對照逐教會鍵、有限分頁、最小欄位投影。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            Queries++;
            var read = Assert.IsType<QueryExpression>(query);
            Assert.Equal("new_role", read.EntityName);
            Assert.Equal(ExpectedColumns,
                read.ColumnSet.Columns.Order(StringComparer.Ordinal));
            Assert.Equal("new_roleid", Assert.Single(read.Orders).AttributeName);
            Assert.InRange(read.PageInfo.Count, 1, 500);
            return new EntityCollection([
                Role(FirstTenant, "member", 0),
                Role(DuplicateRole ? FirstTenant : Guid.NewGuid(), "member", 1),
                Role(FirstTenant, "admin", 0)]);
        }
        /// <summary>建立本案預期的 detached F8 結果列。</summary>
        private static Entity Role(Guid tenant, string code, int state) => new("new_role", Guid.NewGuid())
        {
            ["new_tenantid"] = new EntityReference("account", tenant), ["new_code"] = code,
            ["statecode"] = new OptionSetValue(state)
        };
        /// <summary>任何單列讀回都超出本案。</summary>
        public Entity Retrieve(string name, Guid id, ColumnSet columns) => throw new NotSupportedException();
        /// <summary>唯讀盤點不得建立角色。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>唯讀盤點不得變更角色。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>唯讀盤點不得刪除角色。</summary>
        public void Delete(string name, Guid id) => throw new NotSupportedException();
        /// <summary>唯讀盤點不得新增角色關聯。</summary>
        public void Associate(string name, Guid id, Relationship relationship, EntityReferenceCollection related) => throw new NotSupportedException();
        /// <summary>唯讀盤點不得移除角色關聯。</summary>
        public void Disassociate(string name, Guid id, Relationship relationship, EntityReferenceCollection related) => throw new NotSupportedException();
    }
}
