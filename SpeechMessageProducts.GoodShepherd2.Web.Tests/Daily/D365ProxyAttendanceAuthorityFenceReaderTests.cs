/*
檔案整體說明
目的與定位：保護好牧人 G2-1 代登在交易前重讀 F6、Channel、F8 與小組關係的契約。
主要功能與流程：由每案獨立的合成 HTTP scope、伺服器時鐘與嚴格 SDK 替身交付十列版本，
核對所有 CAS 的正式主鍵、最小投影與條件。逐列注入撤權、資料漂移、重複列及取消，拒絕部分發布。
使用邊界與維護：僅重播記憶體資料，實際部署仍需另驗 Published 結構、交易競爭與復原。
單案結束即釋放區域模擬物件，取消來源由測試以 using 清理，HTTP 替身無全域環境狀態。
*/
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>每個測試重建獨立的 F6 與資料表，嚴格模擬只准有界查詢，任何直接寫入都使案例失敗。</summary>
public sealed class D365ProxyAttendanceAuthorityFenceReaderTests
{
    private readonly DefaultHttpContext http = new();
    private readonly Mock<IOrganizationService> sdk = new(MockBehavior.Strict);
    private readonly D365ProxyAuthorityContext context;
    private readonly D365ProxyAttendanceAuthorityFenceReader reader;
    private readonly List<Entity> rows = [];
    private readonly DateTimeOffset now = new(2026, 12, 11, 1, 0, 0, TimeSpan.Zero);
    private LiffIdentity? identity;
    private Action? onQuery;

    /// <summary>建立相互指向的教會與配額、兩位不同會友及唯一小組長授權，使用本案專屬的 HTTP Items。</summary>
    public D365ProxyAttendanceAuthorityFenceReaderTests()
    {
        var tenant = Add("account");
        var leader = Add("contact");
        var member = Add("contact");
        var slot = Add("new_channelslot");
        var channel = Add("new_linechannel");
        var role = Add("new_role");
        var assignment = Add("new_roleassignment");
        var permission = Add("new_rolepermission");
        var list = Add("list");
        var node = Add("new_pastoralnode");
        tenant["new_product"] = GoodShepherd2Product.Name;
        tenant["new_istesttenant"] = new OptionSetValue(100000001);
        tenant["new_lifecyclestatus"] = new OptionSetValue(100000002);
        tenant["new_istenant"] = new OptionSetValue(100000001);
        tenant["new_channelslot"] = slot.ToEntityReference();
        slot["new_tenant"] = tenant.ToEntityReference();
        slot["new_channel"] = channel.ToEntityReference();
        slot["new_slotstatus"] = new OptionSetValue(100000001);
        channel["new_channelid"] = "12345";
        channel["new_product"] = GoodShepherd2Product.Name;
        channel["new_channeltype"] = new OptionSetValue(100000001);
        channel["new_channelstatus"] = new OptionSetValue(100000002);
        leader["new_lineid"] = "subject-A";
        leader["parentcustomerid"] = member["parentcustomerid"] = tenant.ToEntityReference();
        leader["new_cell_list_contact"] = member["new_cell_list_contact"] = list.ToEntityReference();
        role["new_code"] = "gs2.groupleader";
        role["new_tenantid"] = tenant.ToEntityReference();
        assignment["new_contactid"] = leader.ToEntityReference();
        assignment["new_roleid"] = permission["new_roleid"] = role.ToEntityReference();
        permission["new_feature"] = "gs2.daily.proxy-attendance";
        permission["new_operation"] = new OptionSetValue(100000002);
        permission["new_scope"] = new OptionSetValue(100000002);
        list["new_pastoralnodeid"] = node.ToEntityReference();
        node["new_isactive"] = new OptionSetValue(100000001);
        node["new_tenantid"] = tenant.ToEntityReference();

        var actor = new LiffActor(leader.Id, tenant.Id, []);
        http.Items[LiffAuthenticationFilter.ActorItemKey] = actor;
        identity = new LiffIdentity("subject-A", null, now.AddHours(1));
        var scope = new AttendanceScope(D365VerseReplySchemaCapability.GoodsShepherd20Organization, tenant.Id);
        var sunday = new DateTime(2026, 12, 6);
        var id = DeterministicGuid.Create("Gs2.CheckIn.Record.v1", scope.OrganizationId, tenant.Id,
            member.Id, (int)AttendanceMeeting.SmallGroup, sunday);
        context = new("12345", leader.Id, list.Id,
            new AttendanceRecord(id, scope, member.Id, list.Id, AttendanceMeeting.SmallGroup, sunday, now));
        var accessor = new Mock<IHttpContextAccessor>();
        accessor.SetupGet(x => x.HttpContext).Returns(http);
        var clock = new Mock<IChurchClock>();
        clock.SetupGet(x => x.UtcNow).Returns(now);
        reader = new(accessor.Object, new LiffOptions("67890", "12345", "app"), clock.Object,
            current => ReferenceEquals(current, actor) ? identity : null);
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase query) =>
        {
            onQuery?.Invoke();
            var q = Assert.IsType<QueryExpression>(query);
            Assert.Equal(2, q.TopCount);
            Assert.Contains("versionnumber", q.ColumnSet.Columns);
            var key = q.Criteria.Conditions.SingleOrDefault(c => c.AttributeName == q.EntityName + "id");
            return new EntityCollection(rows.Where(row => row.LogicalName == q.EntityName &&
                (key is null || Equals(row.Id, key.Values.Single()))).ToList());
        });
    }

    /// <summary>逐列提供可識別的版本與正式主鍵，讓測試能檢出任何兩個 CAS 對錯列。</summary>
    private Entity Add(string table)
    {
        var row = new Entity(table, Guid.NewGuid()) { RowVersion = (rows.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) };
        row["statecode"] = new OptionSetValue(0);
        row["versionnumber"] = (long)rows.Count + 1;
        rows.Add(row);
        return row;
    }

    /// <summary>驗簽事件只用原主體，LIFF 只用本次已驗 actor。失去原通道配發、身分或任一版本即拒絕。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Prayer_RevalidatesBindingAndAllocationWithoutCopyingSubject(bool webhook)
    {
        const string subject = "U12345678901234567890123456789012";
        var leader = rows.Single(row => row.Id == context.LeaderContactId);
        leader["new_lineid"] = subject;
        identity = new LiffIdentity(subject, null, now.AddMinutes(5));
        var scope = context.Attendance.Scope;
        var origin = webhook
            ? PrayerSubmissionOrigin.FromWebhook(scope.OrganizationId, context.ChannelId, subject, "event-01")
            : PrayerSubmissionOrigin.FromLiff(context.ChannelId, Guid.NewGuid());
        var request = new D365PrayerAuthorityContext(scope, leader.Id, origin);
        ID365PrayerSubmissionAuthorityFenceReader prayer = reader;
        if (webhook)
            http.Items.Clear();
        var fences = prayer.ReadFences(sdk.Object, request, default);
        Assert.Equal(4, fences.Count);
        Assert.All(fences, fence =>
        {
            var target = fence.Request.Target;
            Assert.False(target.Contains("new_lineid"));
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, fence.Request.ConcurrencyBehavior);
            Assert.Equal(rows.Single(row => row.Id == target.Id).RowVersion, target.RowVersion);
        });
        leader["new_lineid"] = "U0123456789abcdef0123456789abcdef";
        Assert.Throws<DailyPrayerDeniedException>(() => prayer.ReadFences(sdk.Object, request, default));
        leader["new_lineid"] = subject;
        var slot = rows.Single(row => row.LogicalName == "new_channelslot");
        slot["new_tenant"] = new EntityReference("account", Guid.NewGuid());
        Assert.Throws<DailyPrayerDeniedException>(() => prayer.ReadFences(sdk.Object, request, default));
    }

    /// <summary>成功案例要求各列唯一、條件版本相符，並確認修改已交付的候選無法污染借入的 SDK 列。</summary>
    [Fact]
    public void AllAuthorityRowsHaveDetachedConditionalUpdates()
    {
        var fences = reader.ReadFences(sdk.Object, context, default);
        Assert.Equal(rows.Count, fences.Count);
        Assert.Equal(Enum.GetValues<D365ProxyFenceKind>().Order(), fences.Select(f => f.Kind).Order());
        foreach (var row in rows)
        {
            var request = Assert.Single(fences, f => f.Request.Target.Id == row.Id).Request;
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, request.ConcurrencyBehavior);
            Assert.Equal(row.LogicalName, request.Target.LogicalName);
            Assert.Equal(row.RowVersion, request.Target.RowVersion);
            var field = Assert.Single(request.Target.Attributes);
            Assert.NotEqual("new_lineid", field.Key);
            Assert.Equal(row[field.Key], field.Value);
            request.Target.Attributes.Clear();
            Assert.True(row.Contains(field.Key));
        }
    }

    /// <summary>F6 尚未登入、原 actor 被替換、主體失效或部署頻道不符時，應在首次 SDK 查詢前拒絕。</summary>
    [Fact]
    public void RequiresCurrentVerifiedActorBeforeDataAccess()
    {
        Assert.Throws<ProxyAttendanceDeniedException>(() => reader.ReadFences(sdk.Object, context with { ChannelId = "9" }, default));
        identity = new LiffIdentity("subject-A", null, now);
        Denied();
        http.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(context.LeaderContactId, context.Attendance.Scope.ChurchId, []);
        identity = new LiffIdentity("subject-A", null, now.AddMinutes(5));
        Denied();
        http.Items.Clear();
        Denied();
        sdk.VerifyNoOtherCalls();
    }

    /// <summary>代禱讀到最後一筆時若 F6 身分到期，整份版本條件不得交付寫入器。</summary>
    [Fact]
    public void Prayer_LiffExpiryDuringReadRejectsBeforeReturningFences()
    {
        var origin = PrayerSubmissionOrigin.FromLiff(context.ChannelId, Guid.NewGuid());
        var request = new D365PrayerAuthorityContext(context.Attendance.Scope, context.LeaderContactId, origin);
        ID365PrayerSubmissionAuthorityFenceReader prayer = reader;
        onQuery = () => identity = null;
        Assert.Throws<DailyPrayerDeniedException>(() => prayer.ReadFences(sdk.Object, request, default));
    }

    /// <summary>成功讀回後逐列模擬停用與版本遺失，檢查讀取器沒有沿用前一次授權或發出無條件更新。</summary>
    [Fact]
    public void EveryRevocationAndMissingVersionBlocksTheWholeCandidate()
    {
        foreach (var row in rows)
        {
            row["statecode"] = new OptionSetValue(1);
            Denied();
            row["statecode"] = new OptionSetValue(0);
            var version = row.RowVersion;
            row.RowVersion = null;
            Denied();
            row.RowVersion = version;
        }
    }

    /// <summary>替身刻意忽略查詢篩選，測試仍須逐欄辨認跨教會、錯人、錯角色與錯誤權限。</summary>
    [Fact]
    public void RejectsScopeDriftAndAmbiguousPermissions()
    {
        foreach (var row in rows)
        {
            foreach (var pair in row.Attributes.ToArray())
            {
                if (pair.Key is "versionnumber" or "statecode") continue;
                row[pair.Key] = pair.Value switch
                {
                    EntityReference reference => new EntityReference(reference.LogicalName, Guid.NewGuid()),
                    OptionSetValue => new OptionSetValue(-1),
                    _ => "other"
                };
                Denied();
                row[pair.Key] = pair.Value;
            }
        }
        rows.Add(rows.Single(row => row.LogicalName == "new_rolepermission"));
        Denied();
    }

    /// <summary>SDK 完成當下取消或 F6 已失效，須阻止候選發布，並保留原 caller token。</summary>
    [Fact]
    public void DrainsReadBeforePropagatingCancellationAndRechecksIdentity()
    {
        using var source = new CancellationTokenSource();
        onQuery = source.Cancel;
        var error = Assert.Throws<OperationCanceledException>(() => reader.ReadFences(sdk.Object, context, source.Token));
        Assert.Equal(source.Token, error.CancellationToken);
        onQuery = () => identity = null;
        Denied();
    }

    /// <summary>所有預期拒絕都必須以 owner 已能辨認的固定例外結束。</summary>
    private void Denied() =>
        Assert.Throws<ProxyAttendanceDeniedException>(() => reader.ReadFences(sdk.Object, context, default));
}
