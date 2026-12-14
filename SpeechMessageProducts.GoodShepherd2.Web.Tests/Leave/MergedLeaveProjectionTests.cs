/*
 * 檔案整體說明
 * 目的與定位：驗證 G3-4 逐日 F4 事件只新增兩組子投遞資料，不另排建立要求。
 * 主要流程：以合成教會、請假明細與事件驅動正式組裝方法，檢查原鍵、關聯與本文保持，
 * 再注入重複寫入與跨案事件，確認不會覆蓋已完成的投遞。以嚴格 SDK 替身攔截候選交易。
 * 使用邊界與維護：固定項目由測試提供，只驗同列組裝與送出數量，不宣稱實機交易、授權或回滾。
 * 資源生命週期：資料只屬本例，不取連線、不排程、不建立檔案，測試結束後無跨案參照。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Moq;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Leave;

/// <summary>用不同日期及明細主鍵驗證 366 筆投影與原始 F4 帳本事件一一對應。</summary>
public sealed class MergedLeaveProjectionTests
{
    /// <summary>驗證每對意圖只增加欄位，錯案與重播均不得重設任一投遞狀態。附件另占最多 32 次 CAS。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    public void EachDaySharesOriginalLedgerEvent(int attachments)
    {
        var tenant = Guid.NewGuid();
        var parent = Guid.NewGuid();
        var scope = new CalendarScope(Guid.NewGuid(), tenant, Guid.NewGuid(), "Asia/Taipei");
        var requests = new OrganizationRequestCollection();
        for (int i = 0; i < 366; i++)
        {
            var day = new DateTime(2024, 1, 2).AddDays(i);
            var date = ChurchDate.FromDateOnly(day);
            var source = new CalendarSource(CalendarSourceKind.ApprovedLeave, Guid.NewGuid());
            var ledger = DeterministicGuid.Create("goodshepherd.leave.ledger", tenant, parent, source.Id, (int)LeaveLedgerKind.Use);
            var operation = DeterministicGuid.Create("gs2.leave.ledger.event", ledger);
            var intent = new CombinedLeaveProjectionIntent(
                new(Guid.NewGuid(), parent, new BlockedDateChange(scope, source, date, date, 2, true)),
                new(Guid.NewGuid(), parent, new CalendarEventChange(scope, source, CalendarEventType.Personal,
                    CalendarAudience.Self, "請假", new LocalDateTimeOfChurch(day, scope.IanaTimeZoneId),
                    new LocalDateTimeOfChurch(day.AddHours(8), scope.IanaTimeZoneId), 2, CalendarEventStatus.Scheduled)));
            var row = new Entity("new_leaveoutbox", Guid.NewGuid())
            {
                ["new_tenantid"] = new EntityReference("account", tenant),
                ["new_leaverequestid"] = new EntityReference("new_leaverequest", parent),
                ["new_operationid"] = operation.ToString("D"), ["new_payload"] = "original",
                ["new_target"] = new OptionSetValue(100000001), ["new_eventkind"] = new OptionSetValue(100000001)
            };
            var original = row.Attributes.ToArray();
            requests.Add(new CreateRequest { Target = new Entity("new_leaveledger", ledger) });
            requests.Add(new CreateRequest { Target = row });
            Assert.Throws<LeavePersistenceContractException>(() => D365LeaveAuthority.AttachProjection(row,
                intent with { CalendarEvent = intent.CalendarEvent with { RequestId = Guid.NewGuid() } }));
            Assert.Equal(original.Length, row.Attributes.Count);
            D365LeaveAuthority.AttachProjection(row, intent);
            foreach (var pair in original) Assert.Equal(pair.Value, row[pair.Key]);
            Assert.Equal(original.Length + 6, row.Attributes.Count);
            Assert.Equal(intent.BlockedDate.Id.ToString("D"), row["new_blockedeventid"]);
            Assert.Equal(intent.CalendarEvent.Id.ToString("D"), row["new_calendareventid"]);
            Assert.Contains(source.Id.ToString("D"), (string)row["new_calendarpayload"], StringComparison.Ordinal);
            Assert.Contains(scope.ContactId.ToString("D"), (string)row["new_blockedpayload"], StringComparison.Ordinal);
            Assert.Equal("Pending", row["new_blockeddeliverystate"]);
            row["new_blockeddeliverystate"] = "Sent";
            Assert.Throws<LeavePersistenceContractException>(() => D365LeaveAuthority.AttachProjection(row, intent));
            Assert.Equal("Sent", row["new_blockeddeliverystate"]);
            Assert.Equal("Pending", row["new_calendardeliverystate"]);
        }
        // 固定 14 筆範圍、案件、收據、稽核與通知由合成要求佔位，沒有提交到平台。
        for (int i = 0; i < 18 + attachments; i++) requests.Add(new OrganizationRequest());
        Assert.Equal(750 + attachments, requests.Count);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Execute(It.Is<ExecuteTransactionRequest>(r => r.Requests == requests)))
            .Returns(new ExecuteTransactionResponse());
        D365LeaveAuthority.ExecuteBoundedTransaction(sdk.Object, requests);
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
    }
}
