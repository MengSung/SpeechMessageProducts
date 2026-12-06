/*
檔案整體說明
目的與定位：離線驗證 G1-9 的 F9 審核結果來源與 Reply 補充資料的完整性。
主要功能與流程：用嚴格 SDK 替身模擬當前會友、原草稿及正式審核聯結，注入不同教會與會友、
錯 F9 主體、不同 LINE 綁定、原 Channel 不符、列版本缺漏或漂移、讀回故障及不完整查詢。固定文字摘要不讀表單或卡片憑證，來源沒有寫入。
使用邊界與維護：資料與 SDK 只屬測試案例，沒有登入、連線、背景工作或外部依賴。來源只借
由外層持有的 SDK，以嚴格替身確認來源只借用本次 SDK，並驗證空來源與查詢異常的差異，正式寫入及手機驗收另依計畫。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Bulletin;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Bulletin;

/// <summary>確保原審核單僅在正式歸屬完整時投影為本人通知。</summary>
public sealed class D365RegistrationApprovalNoticesTests
{
    /// <summary>檢查查詢界線、固定摘要及每種範圍異常均拒絕整批。</summary>
    [Theory]
    [InlineData("approved")]
    [InlineData("returned")]
    [InlineData("empty")]
    [InlineData("other-church")]
    [InlineData("other-member")]
    [InlineData("other-subject")]
    [InlineData("broken-link")]
    [InlineData("truncated")]
    [InlineData("duplicate")]
    [InlineData("reassigned-channel")]
    [InlineData("missing-origin-proof")]
    [InlineData("wrong-origin-approval")]
    [InlineData("missing-origin-writer")]
    [InlineData("missing-draft-version")]
    [InlineData("missing-approval-version")]
    [InlineData("draft-version-drift")]
    [InlineData("approval-version-drift")]
    [InlineData("query-failure")]
    public void Read_RequiresOriginalMemberAndApproval(string scenario)
    {
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var draft = Guid.NewGuid();
        var approval = Guid.NewGuid();
        var viewer = new BulletinViewer(church, contact, true, true, null);
        var now = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        var subject = "U" + new string('a', 32);
        var scope = new BulletinNoticeScope(viewer, Guid.NewGuid(), subject);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Retrieve("contact", contact, It.IsAny<ColumnSet>())).Returns(new Entity("contact", contact)
        {
            ["parentcustomerid"] = new EntityReference("account", church), ["statecode"] = new OptionSetValue(0),
            ["new_lineid"] = subject
        });
        var row = new Entity("new_memberdraft", draft)
        {
            ["new_tenantid"] = new EntityReference("account", scenario == "other-church" ? Guid.NewGuid() : church),
            ["new_contactid"] = new EntityReference("contact", scenario == "other-member" ? Guid.NewGuid() : contact),
            ["new_lineuserid"] = scenario == "other-subject" ? "U" + new string('b', 32) : subject,
            ["new_approvalid"] = new EntityReference("new_approval", approval),
            ["statecode"] = new OptionSetValue(0)
        };
        if (scenario != "missing-draft-version")
            row["versionnumber"] = 101L;
        if (scenario != "missing-approval-version")
            AddProof(row, "versionnumber", 202L);
        AddProof(row, "new_approvalid", approval);
        AddProof(row, "new_tenantid", new EntityReference("account", church));
        AddProof(row, "new_type", "memberregistration");
        AddProof(row, "new_subjectentity", "new_memberdraft");
        AddProof(row, "new_subjectid", (scenario == "broken-link" ? Guid.NewGuid() : draft).ToString("N"));
        AddProof(row, "new_approverfeature", "memberregistration_review");
        AddProof(row, "statecode", new OptionSetValue(0));
        AddProof(row, "new_status", new OptionSetValue(scenario == "returned" ? 100000002 : 100000001));
        AddProof(row, "new_decidedat", now.UtcDateTime.AddHours(-1));
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("new_memberdraft", query.EntityName);
            Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_contactid" && Equals(c.Values[0], contact));
            Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_tenantid" && Equals(c.Values[0], church));
            Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_lineuserid" && Equals(c.Values[0], subject));
            Assert.DoesNotContain("new_payload", query.ColumnSet.Columns);
            var linked = Assert.Single(query.LinkEntities);
            Assert.Equal("new_approval", linked.LinkToEntityName);
            Assert.Contains(linked.LinkCriteria.Conditions, c => c.AttributeName == "new_tenantid" && Equals(c.Values[0], church));
            Assert.DoesNotContain("new_tokenhash", linked.Columns.Columns);
            Assert.DoesNotContain("new_rejectreason", linked.Columns.Columns);
            if (scenario == "query-failure")
                throw new InvalidOperationException("模擬來源不可用。");
            return new EntityCollection(scenario == "empty" ? [] : scenario == "duplicate" ? [row, row] : [row])
            { MoreRecords = scenario == "truncated" };
        });

        var proof = scenario == "missing-origin-proof" ? null : new BulletinRegistrationOrigin(
            draft, Guid.NewGuid(), scenario == "wrong-origin-approval" ? Guid.NewGuid() : approval, church,
            scenario == "reassigned-channel" ? Guid.NewGuid() : scope.ChannelId, contact, subject,
            scenario == "missing-origin-writer" ? Guid.Empty : Guid.NewGuid(),
            scenario == "draft-version-drift" ? 102L : 101L, scenario == "approval-version-drift" ? 203L : 202L);
        var reader = new D365RegistrationApprovalNotices(new OriginAuthority(sdk.Object, scope, draft, approval, proof));

        if (scenario is "approved" or "returned")
        {
            var result = Assert.Single(reader.Read(sdk.Object, scope, now, default));
            Assert.Equal(approval, result.Id);
            Assert.Equal(contact, result.ContactId);
            Assert.Equal(now.AddHours(-1), result.OccurredAt);
            Assert.Equal(scenario == "approved" ? "會友註冊審核已核准" : "會友註冊審核已退回", result.Title);
        }
        else if (scenario == "empty")
            Assert.Empty(reader.Read(sdk.Object, scope, now, default));
        else
            Assert.Throws<InvalidOperationException>(() => reader.Read(sdk.Object, scope, now, default));
    }

    /// <summary>正式唯讀來源只接受原草稿的單一建立稽核，核對原作業、實際寫入者與前後列版本。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("missing-audit")]
    [InlineData("wrong-writer")]
    [InlineData("changed-operation")]
    [InlineData("changed-draft")]
    [InlineData("wrong-channel")]
    public void OriginAuthority_RequiresOriginalAuditAndStableVersions(string scenario)
    {
        var viewer = new BulletinViewer(Guid.NewGuid(), Guid.NewGuid(), false, false, null);
        var scope = new BulletinNoticeScope(viewer, Guid.NewGuid(), "U" + new string('a', 32));
        var draft = Guid.NewGuid();
        var approval = Guid.NewGuid();
        var writer = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var audit = Guid.NewGuid();
        var created = new DateTime(2026, 12, 6, 4, 0, 0, DateTimeKind.Utc);
        static string Payload(Guid channel, Guid operationId) =>
            $"{{\"Version\":1,\"ChannelId\":\"{channel:D}\",\"OperationId\":\"{operationId:D}\"}}";

        var original = new Entity("new_memberdraft", draft)
        {
            ["new_tenantid"] = new EntityReference("account", viewer.ChurchId),
            ["new_contactid"] = new EntityReference("contact", viewer.ContactId), ["new_lineuserid"] = scope.Subject,
            ["statecode"] = new OptionSetValue(0), ["new_approvalid"] = new EntityReference("new_approval", approval),
            ["new_payload"] = Payload(scope.ChannelId, operation), ["createdon"] = created, ["versionnumber"] = 10L,
            ["createdby"] = new EntityReference("systemuser", writer)
        };
        var originalApproval = new Entity("new_approval", approval)
        {
            ["new_subjectentity"] = "new_memberdraft", ["new_subjectid"] = draft.ToString("N"),
            ["new_tenantid"] = new EntityReference("account", viewer.ChurchId),
            ["new_type"] = "memberregistration", ["new_approverfeature"] = "memberregistration_review",
            ["statecode"] = new OptionSetValue(0), ["versionnumber"] = 20L
        };
        var auditRow = new Entity("audit", audit)
        {
            ["objectid"] = new EntityReference("new_memberdraft", draft),
            ["userid"] = new EntityReference("systemuser", scenario == "wrong-writer" ? Guid.NewGuid() : writer),
            ["createdon"] = created, ["operation"] = new OptionSetValue(1)
        };
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Retrieve("new_memberdraft", draft, It.IsAny<ColumnSet>())).Returns(() => original);
        sdk.Setup(x => x.Retrieve("new_approval", approval, It.IsAny<ColumnSet>())).Returns(originalApproval);
        sdk.Setup(x => x.Retrieve("new_linechannel", scope.ChannelId, It.IsAny<ColumnSet>()))
            .Returns(new Entity("new_linechannel", scope.ChannelId)
            {
                ["new_product"] = scenario == "wrong-channel" ? "GoodButler" : GoodShepherd2Product.Name,
                ["statecode"] = new OptionSetValue(0), ["new_channeltype"] = new OptionSetValue(100000001),
                ["versionnumber"] = 30L
            });
        sdk.Setup(x => x.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == "audit")))
            .Returns(new EntityCollection(scenario == "missing-audit" ? [] : [auditRow]));
        sdk.Setup(x => x.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == "new_approval")))
            .Returns(new EntityCollection([originalApproval]));
        sdk.Setup(x => x.Execute(It.Is<RetrieveAuditDetailsRequest>(r => r.AuditId == audit))).Returns(() =>
        {
            if (scenario == "changed-draft")
                original["versionnumber"] = 11L;
            var response = new RetrieveAuditDetailsResponse();
            response.Results["AuditDetail"] = new AttributeAuditDetail
            {
                AuditRecord = auditRow,
                NewValue = new Entity("new_memberdraft", draft)
                {
                    ["new_payload"] = Payload(scope.ChannelId, scenario == "changed-operation" ? Guid.NewGuid() : operation)
                }
            };
            return response;
        });
        var proof = new D365BulletinRegistrationOriginAuthority(writer).Read(sdk.Object, scope, draft, approval, default);
        if (scenario == "valid")
        {
            Assert.NotNull(proof);
            Assert.Equal(operation, proof.OperationId);
            Assert.Equal(writer, proof.WriterId);
            Assert.Equal(10L, proof.DraftVersion);
            Assert.Equal(20L, proof.ApprovalVersion);
        }
        else Assert.Null(proof);
        sdk.Verify(x => x.Create(It.IsAny<Entity>()), Times.Never());
        sdk.Verify(x => x.Update(It.IsAny<Entity>()), Times.Never());
    }

    /// <summary>來源未就緒時不查詢，也不產生代表零筆的快照。</summary>
    [Fact]
    public void Supplement_UnavailableSourceDoesNotRead()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var viewer = new BulletinViewer(Guid.NewGuid(), Guid.NewGuid(), false, false, null);
        var scope = new BulletinNoticeScope(viewer, Guid.NewGuid(), "U" + new string('a', 32));
        Assert.Null(new D365BulletinReplySupplementSource([]).Read(sdk.Object, scope, DateTimeOffset.UtcNow, default));
        sdk.VerifyNoOtherCalls();
    }

    /// <summary>只回本案例提供的原案回執，驗證外層傳入同一租約及正式主鍵。</summary>
    private sealed class OriginAuthority(IOrganizationService sdk, BulletinNoticeScope expected,
        Guid draft, Guid approval, BulletinRegistrationOrigin? proof) : IBulletinRegistrationOriginAuthority
    {
        /// <summary>拒絕用其他來源或跨案的查詢結果充作實機權威。</summary>
        public BulletinRegistrationOrigin? Read(IOrganizationService service, BulletinNoticeScope scope,
            Guid draftId, Guid approvalId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Same(sdk, service);
            Assert.Equal(expected, scope);
            Assert.Equal(draft, draftId);
            Assert.Equal(approval, approvalId);
            return proof;
        }
    }

    /// <summary>建立帶正式來源名稱的審核聯結欄位，只供本案例驗證。</summary>
    private static void AddProof(Entity row, string field, object value) =>
        row["approval." + field] = new AliasedValue("new_approval", field, value);
}
