/*
檔案整體說明
目的與定位：驗證 G3-1 D365 行事曆事件及無法服事日 writer 候選。
主要流程：以合成 IOrganizationService 回放固定組織 WhoAmI 和兩個投影表的 Published metadata 請求，再確認 Phase 11 欄鍵缺件時兩個 writer 都拒絕。
使用邊界與維護：不連線 D365、F4、F5、SQL 或 LINE。合成 SDK 不代表正式 metadata 已發布。
每個案例獨立擁有 mock 與 lease。決定性斷言是只讀事件與封鎖日 metadata、缺 fence 時 Forbidden 且零 SDK 呼叫、零資料列查詢／寫入、lease fault 及 Dispose 各一次。沒有正式來源、版本、受眾及同交易授權 owner 時不得建立成功結果。無背景工作或跨案例狀態。
*/
#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Calendar;

/// <summary>合成 D365 SDK 驗證 writer 僅在固定租約中讀 Published metadata，並於資料列 I/O 前 fail closed。</summary>
public sealed class D365CalendarWriterTests
{
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>Phase 11 欄鍵缺來源版次時，兩 writer 都不發資料列請求。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_IncompletePublishedShapeFailsBeforeRows(bool blockedDate)
    {
        var fixture = new Fixture();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => blockedDate
            ? fixture.Blocked.ApplyAsync(BlockedChange(fixture.Scope), default)
            : fixture.Event.ApplyAsync(EventChange(fixture.Scope), default));

        Assert.Contains("已發布結構不完整", error.Message, StringComparison.Ordinal);
        Assert.True(fixture.Tables is ["new_calendarevent", "new_blockeddate"]);
        Assert.Equal(0, fixture.RowReads);
        Assert.Equal(0, fixture.Writes);
        Assert.Equal(1, fixture.LeaseFaults);
        Assert.Equal(1, fixture.LeaseDisposals);
    }

    /// <summary>錯誤部署與原已取消 token 在取得 lease 前停止，沒有 metadata 或資料列操作。</summary>
    [Fact]
    public async Task ApplyAsync_InvalidDeploymentAndCancellationDoNotAcquireLease()
    {
        var invalid = new Fixture(Guid.NewGuid());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            invalid.Event.ApplyAsync(EventChange(invalid.Scope), default));
        Assert.Equal(0, invalid.LeaseAcquisitions);

        using var cancellation = new System.Threading.CancellationTokenSource();
        cancellation.Cancel();
        var canceled = new Fixture();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            canceled.Blocked.ApplyAsync(BlockedChange(canceled.Scope), cancellation.Token));
        Assert.Equal(0, canceled.LeaseAcquisitions);
        Assert.Empty(canceled.Tables);
        Assert.Equal(0, canceled.Writes);
    }

    /// <summary>事件或封鎖日沒有提交期來源 fence 時立即回 Forbidden，證明 Host 解析 writer 不會授權或接觸 SDK。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Projection_WithoutCommitFenceReturnsForbiddenBeforeSdkCalls(bool blockedDate)
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        var scope = new CalendarScope(Organization, Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");

        var receipt = blockedDate
            ? D365CalendarProjection.ApplyBlockedDate(service.Object, BlockedChange(scope), null, default)
            : D365CalendarProjection.ApplyEvent(service.Object, EventChange(scope),
                (DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1)), null, default);

        Assert.Equal(CalendarWriteOutcome.Forbidden, receipt.Outcome);
        service.VerifyNoOtherCalls();
    }

    /// <summary>事件純值使用固定 scope、原來源 ID 及教會時區，時間順序明確有效。</summary>
    private static CalendarEventChange EventChange(CalendarScope scope) =>
        new(scope, new CalendarSource(CalendarSourceKind.Manual, Guid.NewGuid()),
            CalendarEventType.Personal, CalendarAudience.Self, "合成事件",
            new LocalDateTimeOfChurch(new DateTime(2026, 12, 8, 10, 0, 0), scope.IanaTimeZoneId),
            new LocalDateTimeOfChurch(new DateTime(2026, 12, 8, 11, 0, 0), scope.IanaTimeZoneId),
            1, CalendarEventStatus.Scheduled);

    /// <summary>無法服事日只保存 ChurchDate 純日期，不執行午夜時區轉換。</summary>
    private static BlockedDateChange BlockedChange(CalendarScope scope) =>
        new(scope, new CalendarSource(CalendarSourceKind.Manual, Guid.NewGuid()),
            new ChurchDate(2026, 12, 8), new ChurchDate(2026, 12, 9), 1, true);

    /// <summary>每案例獨立持有合成 SDK 與 lease，lease 是唯一確定性清理 owner。</summary>
    private sealed class Fixture
    {
        internal Fixture(Guid? deploymentOrganization = null)
        {
            var service = new Mock<IOrganizationService>(MockBehavior.Strict);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(item => item.Service).Returns(service.Object);
            lease.Setup(item => item.MarkFaulted()).Callback(() => LeaseFaults++);
            lease.Setup(item => item.Dispose()).Callback(() => LeaseDisposals++);
            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(item => item.Acquire(It.IsAny<System.Threading.CancellationToken>())).Returns(() =>
            {
                LeaseAcquisitions++;
                return lease.Object;
            });
            service.Setup(item => item.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
            {
                if (request is WhoAmIRequest)
                {
                    var identity = new WhoAmIResponse();
                    identity.Results["OrganizationId"] = Organization;
                    identity.Results["UserId"] = Guid.NewGuid();
                    identity.Results["BusinessUnitId"] = Guid.NewGuid();
                    return identity;
                }
                if (request is RetrieveEntityKeyRequest keyRead)
                {
                    Assert.False(keyRead.RetrieveAsIfPublished);
                    return new RetrieveEntityKeyResponse();
                }
                var read = Assert.IsType<RetrieveEntityRequest>(request);
                Assert.False(read.RetrieveAsIfPublished);
                Tables.Add(read.LogicalName);
                var response = new RetrieveEntityResponse();
                response.Results["EntityMetadata"] = new EntityMetadata { LogicalName = read.LogicalName };
                return response;
            });
            service.Setup(item => item.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(_ =>
            {
                RowReads++;
                throw new InvalidOperationException("Unexpected row read.");
            });
            service.Setup(item => item.Create(It.IsAny<Entity>())).Returns<Entity>(_ =>
            {
                Writes++;
                throw new InvalidOperationException("Unexpected create.");
            });
            service.Setup(item => item.Update(It.IsAny<Entity>())).Callback<Entity>(_ =>
            {
                Writes++;
                throw new InvalidOperationException("Unexpected update.");
            });

            var options = new SchedulingOptions("GoodShepherd2", deploymentOrganization ?? Organization,
                "Server=localhost;Database=CalendarWriterTests;Encrypt=True;TrustServerCertificate=False;");
            Event = new D365CalendarEventWriter(manager.Object, options, new ChurchClock());
            Blocked = new D365BlockedDateWriter(manager.Object, options);
            Scope = new CalendarScope(Organization, Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");
        }

        internal D365CalendarEventWriter Event { get; }
        internal D365BlockedDateWriter Blocked { get; }
        internal CalendarScope Scope { get; }
        internal int LeaseAcquisitions { get; private set; }
        internal int LeaseFaults { get; private set; }
        internal int LeaseDisposals { get; private set; }
        internal List<string> Tables { get; } = [];
        internal int RowReads { get; private set; }
        internal int Writes { get; private set; }
    }
}
