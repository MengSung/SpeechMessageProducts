/*
檔案整體說明
目的與定位：離線驗證 M1 c001 接上實際 F9 建單入口，並以獨立的 D365 租約確認正式資料。
主要功能與流程：每案建立合成 F12 清冊、已啟用 account 與 contact、T01 配發及 F9 中繼資料；再注入不同組織或傳輸超時。重用正式建單服務，攔截所有 SDK 呼叫；先確認檔案已安全發布才允許假 Create。
使用邊界與維護：替身沒有網路、秘密或共用狀態；同一案例序列處理 SDK 租約，所有檔案與合成資料僅在本案使用。診斷由單一測試 owner 排空，測試最後移除自己建立的清冊、收據及暫存目錄。
驗證方式：核對只有一次 Create、前後分開連線、所有租約關閉、未知結果後不得送第二次。核准和手機送達仍須另外實機驗收。
*/
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護 M1 組合入口對組織與正式 F12 範圍的驗證，以及一次性寫入和讀回順序。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1ShepherdApprovalCreateTests
{
    /// <summary>讓正式 F9 服務建立，再由新租約按事件讀回並保存兩份證明。</summary>
    [Fact]
    public async Task FixedC001_PersistsIntentBeforeCreateAndConfirmsWithNewLease()
    {
        using var test = new FakeOrganization();
        var returned = await test.RunAsync();

        Assert.Equal(test.ApprovalId, returned.ApprovalId);
        Assert.Equal(1, test.Writes);
        Assert.Equal(3, test.Connections);
        Assert.Equal(test.Connections, test.Disposals);
        Assert.Equal(2, Directory.GetFiles(test.Root, "*.approval-*.json").Length);
    }

    /// <summary>異組織、非本租戶與錯 Channel 都在建單及寫前清冊之前拒絕。</summary>
    [Theory]
    [InlineData("organization")]
    [InlineData("channel")]
    [InlineData("contact")]
    public async Task UnconfirmedScope_StopsBeforeWrite(string fault)
    {
        using var test = new FakeOrganization(fault);
        await Assert.ThrowsAsync<InvalidDataException>(test.RunAsync);
        Assert.Equal(0, test.Writes);
        Assert.Equal(test.Connections, test.Disposals);
        Assert.Empty(Directory.GetFiles(test.Root, "*.approval-*.json"));
    }

    /// <summary>建單可能已提交時，即使找不到原結果也保留清冊，同一回合第二次進入不再寫。</summary>
    [Fact]
    public async Task UnknownSubmit_PreservesIntentAndBlocksSameRunRetry()
    {
        using var test = new FakeOrganization("timeout");
        await Assert.ThrowsAsync<TimeoutException>(test.RunAsync);
        Assert.Single(Directory.GetFiles(test.Root, "*.approval-*.json"));
        await Assert.ThrowsAnyAsync<IOException>(test.RunAsync);
        Assert.Equal(1, test.Writes);
        Assert.Equal(test.Connections, test.Disposals);
    }

    /// <summary>合成組織與 F12／F9 操作的唯一測試替身，不覆寫其他測試的資料或資源。</summary>
    private sealed class FakeOrganization : IOrganizationConnector, IOrganizationService, IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("speechmessage-m1-approval-create-");
        private readonly Guid run = Guid.NewGuid();
        private readonly Guid org = Guid.NewGuid();
        private readonly Guid user = Guid.NewGuid();
        private readonly Guid tenant = Guid.NewGuid();
        private readonly Guid contact = Guid.NewGuid();
        private readonly Guid slot = Guid.NewGuid();
        private readonly Guid channel = Guid.NewGuid();
        private readonly string? fault;
        private Entity? approval;

        /// <summary>當前案例唯一的證據根。</summary>
        internal string Root => directory.FullName;
        /// <summary>SDK 假資料由正式 F9 服務的 Create 候選取得主鍵。</summary>
        internal Guid ApprovalId => approval?.Id ?? Guid.Empty;
        /// <summary>每個呼叫必須是空閒時的新租約。</summary>
        internal int Connections { get; private set; }
        /// <summary>所有租約均先釋放才能下一步或退出。</summary>
        internal int Disposals { get; private set; }
        /// <summary>用來證明未知結果和錯 scope 零重送。</summary>
        internal int Writes { get; private set; }

        /// <summary>只用合成正式 F12 欄位建清冊，為故障注入保留固定分類。</summary>
        internal FakeOrganization(string? fault = null)
        {
            this.fault = fault;
            var manifest = TestTenantManifest.Create("goodshepherd20", "GoodShepherd2", "c001",
                [new("account", tenant), new("contact", contact), new("new_slotrequest", Guid.NewGuid())]);
            _ = manifest.Save(Root);
            _ = manifest.RecordCreationOutcome(Root, TestTenantCreationOutcome.Confirmed);
        }

        /// <summary>同一案例只借用本替身及無輸出的測試診斷，完成才釋放。</summary>
        internal async Task<SpeechMessage.Approvals.ApprovalCard> RunAsync()
        {
            await using var diagnostics = new ExceptionDiagnostics(Root, outputOptions: new(false, false));
            return await M1ShepherdApprovalRun.CreateAsync(Root, run,
                new OrganizationDefinition("goodshepherd20", "test", "https://goodshepherd20.speechmessage.com.tw", "test"),
                org, Root, this, diagnostics, CancellationToken.None);
        }

        /// <summary>只有核定組織才接受；若前一租約仍開啟，測試直接失敗。</summary>
        public OrganizationLease Connect(string organization)
        {
            Assert.Equal("goodshepherd20", organization);
            Assert.Equal(Connections, Disposals);
            Connections++;
            return new OrganizationLease(this, () => Disposals++);
        }

        /// <summary>僅回傳精確 F12／F9 組織身分及發布能力；無權寫入任何非 Create SDK 訊息。</summary>
        public OrganizationResponse Execute(OrganizationRequest request) => request switch
        {
            RetrieveCurrentOrganizationRequest => new RetrieveCurrentOrganizationResponse
            {
                Results = { ["Detail"] = new OrganizationDetail { OrganizationId = org, UniqueName = "goodshepherd20" } }
            },
            WhoAmIRequest => new WhoAmIResponse
            {
                Results = { ["OrganizationId"] = fault == "organization" ? Guid.NewGuid() : org, ["UserId"] = user }
            },
            RetrieveEntityRequest { LogicalName: "new_approval", RetrieveAsIfPublished: false } =>
                new RetrieveEntityResponse { Results = { ["EntityMetadata"] = ApprovalMetadata() } },
            _ => throw new NotSupportedException()
        };

        /// <summary>對照正式 lookup 鏈；只回傳本例所需的有限集合，黏錯租戶或 Channel 時故意偏離。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            Assert.Equal(Connections - 1, Disposals);
            Assert.False(columnSet.AllColumns);
            return (entityName, id) switch
            {
                ("account", var key) when key == tenant => new("account", id)
                {
                    ["accountid"] = id, ["new_tenantcode"] = "c001", ["statecode"] = new OptionSetValue(0),
                    ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001),
                    ["new_channelslot"] = new EntityReference("new_channelslot", slot)
                },
                ("contact", var key) when key == contact => new("contact", id)
                {
                    ["contactid"] = id, ["statecode"] = new OptionSetValue(0),
                    ["parentcustomerid"] = new EntityReference("account", fault == "contact" ? Guid.NewGuid() : tenant)
                },
                ("new_channelslot", var key) when key == slot => new("new_channelslot", id)
                {
                    ["new_tenant"] = new EntityReference("account", tenant), ["new_channel"] = new EntityReference("new_linechannel", channel)
                },
                ("new_linechannel", var key) when key == channel => new("new_linechannel", id)
                {
                    ["new_product"] = "GoodShepherd2", ["new_channelid"] = fault == "channel" ? "2012804966" : "2012804957"
                },
                _ => throw new NotSupportedException()
            };
        }

        /// <summary>只有正式建立進入目前唯一租約、且寫前檔已存在時才接受，未知結果故意回傳超時。</summary>
        public Guid Create(Entity entity)
        {
            Assert.Equal("new_approval", entity.LogicalName);
            Assert.Equal(run.ToString("N"), entity.GetAttributeValue<string>("new_subjectid"));
            Assert.Equal(tenant, entity.GetAttributeValue<EntityReference>("new_tenantid").Id);
            Assert.Single(Directory.GetFiles(Root, "*.approval-*.json"));
            Assert.Equal(1, Disposals);
            Writes++;
            if (fault == "timeout") throw new TimeoutException("Synthetic uncertain create.");
            approval = entity;
            approval["new_approvalid"] = entity.Id;
            approval["statecode"] = new OptionSetValue(0);
            approval.RowVersion = "2";
            return approval.Id;
        }

        /// <summary>區別正式 F9 的單筆確認與 M1 獨立租約的四鍵讀回，後者不要求 hash。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            var read = Assert.IsType<QueryExpression>(query);
            Assert.Equal("new_approval", read.EntityName);
            if (read.Criteria.Conditions.Count == 4)
            {
                Assert.Equal(3, Connections);
                Assert.Equal(2, Disposals);
                Assert.DoesNotContain("new_tokenhash", read.ColumnSet.Columns);
            }
            else
            {
                Assert.Equal("new_approvalid", Assert.Single(read.Criteria.Conditions).AttributeName);
            }
            return approval is null ? new EntityCollection() : new EntityCollection([approval]);
        }

        /// <summary>建單前所需最小發布能力，完全使用合成中繼資料。</summary>
        private static EntityMetadata ApprovalMetadata()
        {
            var entity = new EntityMetadata { LogicalName = "new_approval", OwnershipType = OwnershipTypes.UserOwned };
            var key = new EntityKeyMetadata { LogicalName = "new_ak_approval_event",
                KeyAttributes = ["new_tenantid", "new_type", "new_subjectentity", "new_subjectid"] };
            entity.GetType().GetProperty("IsOptimisticConcurrencyEnabled")!.SetValue(entity, true);
            key.GetType().GetProperty("EntityKeyIndexStatus")!.SetValue(key, EntityKeyIndexStatus.Active);
            entity.GetType().GetProperty("Keys")!.SetValue(entity, new[] { key });
            return entity;
        }

        /// <summary>本案只允許 Create，其他寫入全部 fail closed。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>本案沒有刪除入口。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        /// <summary>本案不變更任何關聯。</summary>
        public void Associate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        /// <summary>本案不變更任何關聯。</summary>
        public void Disassociate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();

        /// <summary>只清除測試本身擁有的暫存檔及 F12 子目錄，退出時沒有仍存活的租約。</summary>
        public void Dispose()
        {
            foreach (var file in directory.EnumerateFiles()) file.Delete();
            var manifests = new DirectoryInfo(Path.Combine(Root, "test-tenants"));
            foreach (var file in manifests.EnumerateFiles()) file.Delete();
            manifests.Delete();
            directory.Delete();
        }
    }
}
