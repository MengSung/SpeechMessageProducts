/*
 * 檔案整體說明
 * 目的與定位：保護 G3-2 Dataverse 候選資料端將場地預約與全系列時段鎖提交為單一原子交易。
 * 主要流程：用純 Core 快照建立一筆多週、多格候選，檢查產生的 ExecuteTransactionRequest
 * 同時包含唯一預約列、每一個場地／時段鎖以及可由原始教會、申請人和請求鍵回查的持久業務鍵。
 * 使用邊界與不變條件：測試只用合成 GUID 和候選欄位，不連線 D365、F9、F4 或 LINE；候選 metadata
 * 尚未取得本輪發布讀回，這些測試只證明 SDK request 組裝，不代表正式組織已具有相同結構。
 * 故障注入與決定性斷言：非法跨教會候選必須在交易前拒絕；任一鎖不得拆成多筆 Execute 呼叫，
 * 每把鎖都必須指向同一正式預約與同教會資源，request key 不可由顯示文字或時段值代替。
 * 資源生命週期：本檔不建立連線、Host、背景工作或持久資源；後續 SDK fake 案例由測試本身擁有並釋放 lease。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Venue;
using SpeechMessageProducts.GoodShepherd2.Web.Venue;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Venue;

/// <summary>驗證候選欄位映射和整個場地系列使用單一 Dataverse 交易。</summary>
public sealed class D365VenueBookingStoreTests
{
    private static readonly Guid Organization = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid Contact = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid Resource = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");

    /// <summary>兩週各三格的全部鎖、同一父預約及唯一業務鍵必須只出現在一筆 ExecuteTransactionRequest。</summary>
    [Fact]
    public void BuildCreateTransaction_IncludesBookingAndEverySlotLockInOneAtomicRequest()
    {
        var candidate = Candidate();

        ExecuteTransactionRequest transaction = D365VenueBookingStore.BuildCreateTransaction(candidate);

        Assert.Equal(7, transaction.Requests.Count);
        var booking = Assert.Single(transaction.Requests.OfType<CreateRequest>()
            .Where(request => request.Target.LogicalName == "new_venuebooking")).Target;
        Assert.Equal(candidate.Booking.BookingId, booking.Id);
        Assert.Equal(new EntityReference("account", Tenant), booking.GetAttributeValue<EntityReference>("new_tenantid"));
        Assert.Equal(new EntityReference("contact", Contact), booking.GetAttributeValue<EntityReference>("new_requestercontactid"));
        Assert.Equal(candidate.Booking.RequestKey.ToString("D"), booking.GetAttributeValue<string>("new_originalrequestid"));
        Assert.Equal(64, booking.GetAttributeValue<string>("new_requestkey")?.Length);

        var locks = transaction.Requests.OfType<CreateRequest>()
            .Where(request => request.Target.LogicalName == "new_venueslotlock")
            .Select(request => request.Target)
            .ToArray();
        Assert.Equal(candidate.Slots.Count, locks.Length);
        Assert.Equal(candidate.Slots.Select(slot => slot.Value).Order(StringComparer.Ordinal),
            locks.Select(row => row.GetAttributeValue<string>("new_slotkey")).Order(StringComparer.Ordinal));
        Assert.All(locks, row =>
        {
            Assert.Equal(new EntityReference("new_venue", Resource), row.GetAttributeValue<EntityReference>("new_venueid"));
            Assert.Equal(new EntityReference("new_venuebooking", candidate.Booking.BookingId),
                row.GetAttributeValue<EntityReference>("new_bookingid"));
        });
    }

    /// <summary>租戶與預約候選不一致時不得建立含跨教會 Lookup 的交易候選。</summary>
    [Fact]
    public void BuildCreateTransaction_CrossTenantCandidateIsRejectedBeforeSdkWrite()
    {
        var candidate = Candidate() with
        {
            Booking = Candidate().Booking with { TenantId = Guid.NewGuid() }
        };

        Assert.Throws<ArgumentException>(() => D365VenueBookingStore.BuildCreateTransaction(candidate));
    }

    /// <summary>建立候選重用相同業務請求但變更正式案件 ID 時，仍以同一請求鍵識別而不依賴顯示欄位。</summary>
    [Fact]
    public void BuildCreateTransaction_RequestKeyIsStableAcrossCandidatePrimaryIds()
    {
        var first = Candidate();
        var second = first with { Booking = first.Booking with { BookingId = Guid.NewGuid() } };

        var firstBooking = Assert.Single(D365VenueBookingStore.BuildCreateTransaction(first).Requests
            .OfType<CreateRequest>().Where(request => request.Target.LogicalName == "new_venuebooking")).Target;
        var secondBooking = Assert.Single(D365VenueBookingStore.BuildCreateTransaction(second).Requests
            .OfType<CreateRequest>().Where(request => request.Target.LogicalName == "new_venuebooking")).Target;

        Assert.Equal(firstBooking.GetAttributeValue<string>("new_requestkey"),
            secondBooking.GetAttributeValue<string>("new_requestkey"));
        Assert.NotEqual(firstBooking.Id, secondBooking.Id);
    }

    /// <summary>建立固定雙週候選，所有日期和租戶均為離線純值，供交易欄位測試重複使用。</summary>
    private static VenueCreateCandidate Candidate()
    {
        var booking = new VenueBookingSnapshot(Tenant, Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd"), Contact,
            Guid.Parse("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee"), Resource,
            new DateTimeOffset(2027, 1, 4, 1, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 4, 2, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 5, 0, 0, 0, TimeSpan.Zero), 1,
            VenueBookingState.Pending, null, null, 0)
        {
            Purpose = "合成用途",
            Attendance = 12,
            Quantity = 1,
            WeeklyOccurrences = 2,
            CalendarScope = new CalendarScope(Organization, Tenant, Contact, "Asia/Taipei")
        };
        var policy = new VenueResourcePolicy(Tenant, Resource, 1, true, 24, 0, 0, 100, 2,
            new CalendarScope(Organization, Tenant, Contact, "Asia/Taipei"));
        var slots = Array.AsReadOnly(new[]
        {
            SlotKey.FromInstant(booking.StartsAt),
            SlotKey.FromInstant(booking.StartsAt.AddMinutes(30)),
            SlotKey.FromInstant(booking.StartsAt.AddMinutes(60)),
            SlotKey.FromInstant(booking.StartsAt.AddDays(7)),
            SlotKey.FromInstant(booking.StartsAt.AddDays(7).AddMinutes(30)),
            SlotKey.FromInstant(booking.StartsAt.AddDays(7).AddMinutes(60))
        });
        return new VenueCreateCandidate(booking, policy, slots, Array.Empty<VenueIntent>());
    }
}
