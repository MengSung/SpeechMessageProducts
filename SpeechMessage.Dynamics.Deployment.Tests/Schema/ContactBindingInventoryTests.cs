/*
 * 檔案整體說明
 * 目的與定位：透過部署工具的正式命令入口驗證 CR-A-007 舊會友綁定唯讀盤點。
 * 主要情境：以同一 LINE 識別在兩個教會各有一列，並於其中一教會注入另一正式 Contact。
 * 加入空值、格式錯誤、重複正式主鍵、錯組織及取消，證明完整讀回才發布計數。
 * 使用邊界與維護：合成 SDK 限定帳戶與會友的查詢欄位、篩選和排序，拒絕所有寫入與真實 I/O。
 * 每案例獨占替身、輸出及同步借用租約。錯誤回報前租約須歸還，輸出無 LINE 或資料列識別。
 */
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>用合成 SDK 驗證診斷命令的測試組織、分頁與資料最小化契約。</summary>
public sealed class ContactBindingInventoryTests
{
    private static readonly string[] Command = ["inspect-contact-bindings", "--org", "goodshepherd20"];

    /// <summary>同人跨教會保留兩組，只有同教會同識別的額外正式列算重複。缺值和格式異常各自計數。</summary>
    [Fact]
    public void Read_Counts_Only_Within_Church_And_Returns_Lease_Before_Publication()
    {
        var sdk = new ReadService();
        var connector = new ReadConnector(sdk);
        using var output = new StringWriter();
        Assert.Equal(0, DeploymentCli.Run(Command, connector, output, failure => throw failure));
        Assert.Equal(1, connector.Connections);
        Assert.Equal(1, connector.Returns);
        Assert.Equal(1, sdk.ContactReads);
        using var receipt = JsonDocument.Parse(output.ToString());
        var result = receipt.RootElement;
        Assert.Equal("goodshepherd20", result.GetProperty("organization").GetString());
        Assert.Equal(2, result.GetProperty("churches").GetInt32());
        Assert.Equal(5, result.GetProperty("contacts").GetInt32());
        Assert.Equal(1, result.GetProperty("empty").GetInt32());
        Assert.Equal(1, result.GetProperty("invalid").GetInt32());
        Assert.Equal(3, result.GetProperty("canonical").GetInt32());
        Assert.Equal(1, result.GetProperty("duplicateGroups").GetInt32());
        Assert.Equal(1, result.GetProperty("duplicateRows").GetInt32());
        Assert.DoesNotContain(sdk.SampleUser, output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(sdk.FirstChurch.ToString("D"), output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>同名錯組織或 SDK 回傳重複正式列時保留原始故障供共用告警，並拒絕部分計數。</summary>
    [Theory]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 1)]
    public void Read_Rejects_Wrong_Identity_And_Duplicate_Primary_Id(bool wrongIdentity, bool duplicateRow, int contactReads)
    {
        var sdk = new ReadService { WrongIdentity = wrongIdentity, DuplicateRow = duplicateRow };
        var connector = new ReadConnector(sdk);
        Exception? fault = null;
        using var output = new StringWriter();
        var exit = DeploymentCli.Run(Command, connector, output, error =>
        {
            Assert.Equal(1, connector.Returns);
            fault = error;
        });
        Assert.Equal(1, exit);
        Assert.IsType<InvalidDataException>(fault);
        Assert.Equal(contactReads, sdk.ContactReads);
        Assert.DoesNotContain("\"contacts\"", output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>其他測試組織與多餘旗標不能借用 SDK。取消在連線前回傳 130 且不告警。</summary>
    [Fact]
    public void Read_Rejects_Wrong_Arguments_And_Avoids_Connection_When_Cancelled()
    {
        var connector = new ReadConnector(new ReadService());
        using var output = new StringWriter();
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Equal(2, DeploymentCli.Run(["inspect-contact-bindings", "--org", "construction"], connector, output, error => throw error));
        Assert.Equal(2, DeploymentCli.Run([.. Command, "--apply"], connector, output, error => throw error));
        Assert.Equal(130, DeploymentCli.Run(Command, connector, output, error => throw error, cancellationToken: stop.Token));
        Assert.Equal(0, connector.Connections);
    }

    /// <summary>單一測試擁有的租約替身，藉借還計數驗證命令的確定性清理。</summary>
    private sealed class ReadConnector(ReadService sdk) : IOrganizationConnector
    {
        internal int Connections { get; private set; }
        internal int Returns { get; private set; }

        /// <summary>只接收核准的組織名稱，不建立網路連線。</summary>
        public OrganizationLease Connect(string organization)
        {
            Assert.Equal("goodshepherd20", organization);
            Connections++;
            return new OrganizationLease(sdk, () => Returns++);
        }
    }

    /// <summary>依測試生命週期保存固定資料，驗證白名單查詢而不代為篩掉不合法的結果。</summary>
    private sealed class ReadService : IOrganizationService
    {
        internal Guid FirstChurch { get; } = Guid.NewGuid();
        internal string SampleUser { get; } = "U" + new string('a', 32);
        internal bool WrongIdentity { get; init; }
        internal bool DuplicateRow { get; init; }
        internal int ContactReads { get; private set; }
        private readonly Guid secondChurch = Guid.NewGuid();
        private static readonly string[] AccountColumns = ["new_istenant", "new_product"];
        private static readonly string[] ContactColumns = ["new_lineid", "parentcustomerid"];

        /// <summary>唯讀核身回覆固定測試組織；可注入同名不同正式 GUID。</summary>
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
                        OrganizationId = WrongIdentity ? Guid.NewGuid() : new Guid("ec4d281b-bbe7-f111-8cce-00155d007916")
                    }
                }
            };
        }

        /// <summary>驗證產品篩選、父查閱及投影範圍，按正式主鍵模擬唯讀分頁來源。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            var expression = Assert.IsType<QueryExpression>(query);
            Assert.Equal(expression.EntityName + "id", Assert.Single(expression.Orders).AttributeName);
            Assert.Equal(1, expression.PageInfo.PageNumber);
            var filter = Assert.Single(expression.Criteria.Conditions);
            Assert.Equal(ConditionOperator.In, filter.Operator);
            if (expression.EntityName == "account")
            {
                Assert.Equal(AccountColumns, expression.ColumnSet.Columns.Order().ToArray());
                Assert.Equal("new_product", filter.AttributeName);
                Assert.Equal("GoodShepherd2", Assert.Single(filter.Values));
                return new EntityCollection([Church(FirstChurch), Church(secondChurch)]);
            }

            Assert.Equal("contact", expression.EntityName);
            Assert.Equal(ContactColumns, expression.ColumnSet.Columns.Order().ToArray());
            Assert.Equal("parentcustomerid", filter.AttributeName);
            Assert.Equal(new[] { FirstChurch, secondChurch }.Order(), filter.Values.Cast<Guid>().Order());
            ContactReads++;
            var initial = Contact(FirstChurch, SampleUser);
            return new EntityCollection([
                initial,
                DuplicateRow ? initial : Contact(FirstChurch, "U" + new string('A', 32)),
                Contact(secondChurch, SampleUser),
                Contact(secondChurch, null),
                Contact(secondChurch, "legacy-unknown")]);
        }

        /// <summary>建立合成教會，只回傳來源應有的產品和教會旗標。</summary>
        private static Entity Church(Guid id) => new("account", id)
        {
            ["new_product"] = "GoodShepherd2",
            ["new_istenant"] = new OptionSetValue(100000001)
        };

        /// <summary>每筆會友使用不同的正式主鍵，只有特定故障案例會重複整列。</summary>
        private static Entity Contact(Guid church, string? line) => new("contact", Guid.NewGuid())
        {
            ["parentcustomerid"] = new EntityReference("account", church),
            ["new_lineid"] = line
        };

        /// <summary>唯讀盤點不得新增資料。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>唯讀盤點不得更新資料。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>唯讀盤點不得刪除資料。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        /// <summary>不得新增逐筆查詢，範圍由有界分頁讀取。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotSupportedException();
        /// <summary>唯讀盤點不得新增關聯。</summary>
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        /// <summary>唯讀盤點不得移除關聯。</summary>
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
    }
}
