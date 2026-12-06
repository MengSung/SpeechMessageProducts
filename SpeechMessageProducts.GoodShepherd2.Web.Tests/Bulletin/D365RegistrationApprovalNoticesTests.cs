/*
檔案整體說明
目的與定位：離線驗證 G1-9 的 F9 審核結果來源與 Reply 補充資料的完整性。
主要功能與流程：用嚴格 SDK 替身模擬當前會友、原草稿及正式審核聯結，注入不同教會與會友、
錯 F9 主體、不同 LINE 綁定及不完整查詢。固定文字摘要不讀表單或卡片憑證，來源沒有寫入。
使用邊界與維護：資料與 SDK 只屬測試案例，沒有登入、連線、背景工作或外部依賴。來源只借
由外層持有的 SDK，聚合缺項時驗證沒有任何資料查詢，正式寫入及手機驗收另依計畫。
*/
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
    public void Read_RequiresOriginalMemberAndApproval(string scenario)
    {
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var draft = Guid.NewGuid();
        var approval = Guid.NewGuid();
        var viewer = new BulletinViewer(church, contact, true, true, null);
        var now = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        var subject = "U" + new string('a', 32);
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
            return new EntityCollection(scenario == "empty" ? [] : scenario == "duplicate" ? [row, row] : [row])
            { MoreRecords = scenario == "truncated" };
        });

        var reader = new D365RegistrationApprovalNotices();
        if (scenario is "approved" or "returned")
        {
            var result = Assert.Single(reader.Read(sdk.Object, viewer, now, default));
            Assert.Equal(approval, result.Id);
            Assert.Equal(contact, result.ContactId);
            Assert.Equal(now.AddHours(-1), result.OccurredAt);
            Assert.Equal(scenario == "approved" ? "會友註冊審核已核准" : "會友註冊審核已退回", result.Title);
        }
        else if (scenario == "empty")
            Assert.Empty(reader.Read(sdk.Object, viewer, now, default));
        else
            Assert.Throws<InvalidOperationException>(() => reader.Read(sdk.Object, viewer, now, default));
    }

    /// <summary>即使已有審核結果來源，未具其他正式來源時不能查詢或顯示部分卡片。</summary>
    [Fact]
    public void Supplement_MissingKindsDoesNotReadAnySource()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var calendar = new UnusedCalendar();
        var supplement = new D365BulletinReplySupplementSource(calendar, [new D365RegistrationApprovalNotices()]);
        var viewer = new BulletinViewer(Guid.NewGuid(), Guid.NewGuid(), false, false, null);
        Assert.Null(supplement.Read(sdk.Object, viewer, DateTimeOffset.UtcNow, default));
        sdk.VerifyNoOtherCalls();
    }

    /// <summary>未註冊完整來源時的守門替身。若實際讀取立即失敗，無資源需釋放。</summary>
    private sealed class UnusedCalendar : IBulletinWeeklyCalendarSource
    {
        /// <summary>完整性檢查應先於讀取行事曆。</summary>
        public IReadOnlyList<BulletinCalendarRow>? Read(IOrganizationService service, BulletinViewer viewer, DateTimeOffset asOf, CancellationToken ct) =>
            throw new InvalidOperationException("缺少本人通知來源時不得讀取行事曆。");
    }

    /// <summary>建立帶正式來源名稱的審核聯結欄位，只供本案例驗證。</summary>
    private static void AddProof(Entity row, string field, object value) =>
        row["approval." + field] = new AliasedValue("new_approval", field, value);
}
