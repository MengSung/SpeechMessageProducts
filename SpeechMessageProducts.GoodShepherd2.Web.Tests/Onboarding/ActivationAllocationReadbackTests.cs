/*
 * 檔案整體說明
 * 目的與定位：離線驗收 G1-3 雙教會正式配發的唯讀核對規則。
 * 主要流程：以嚴格 SDK 替身提供兩間線 A F12 帳戶的付款意圖、F3 申請、名額與 Channel。
 * 將舊申請、池滿、其他教會、重複申請、共用名額等故障分別注入，只有成對完整結果可通過。
 * 使用邊界與維護：替身與資料列由單一案例持有，沒有連線、寫入、共用快取、銀行證據或背景工作。
 * 測試核對替代鍵查詢範圍、固定欄位及唯一性。故障案例不得發布他教會或歷史資料為本輪結果。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>驗證本輪成對讀回的教會隔離、原意圖關聯、正式名額唯一性與拒絕條件。</summary>
public sealed class ActivationAllocationReadbackTests
{
    /// <summary>兩間教會可以同屬一個 Channel，但必須各有獨立名額、已確認的原意圖和本輪 F3 申請。</summary>
    [Theory]
    [InlineData("matching", true)]
    [InlineData("historic", false)]
    [InlineData("unknown-payment", false)]
    [InlineData("wrong-payment-owner", false)]
    [InlineData("duplicate-request", false)]
    [InlineData("paged-request", false)]
    [InlineData("wrong-event", false)]
    [InlineData("waiting", false)]
    [InlineData("shared-slot", false)]
    [InlineData("wrong-account-slot", false)]
    [InlineData("wrong-slot-owner", false)]
    [InlineData("wrong-channel-product", false)]
    public void Readback_RequiresTwoCurrentAllocations(string fault, bool expected)
    {
        DateTime start = new(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
        var first = new ActivationAllocationFixture("g103", Guid.NewGuid(), Guid.NewGuid());
        var second = new ActivationAllocationFixture("g104", Guid.NewGuid(), Guid.NewGuid());
        Guid channel = Guid.NewGuid();
        Guid firstSlot = Guid.NewGuid();
        Guid secondSlot = fault == "shared-slot" ? firstSlot : Guid.NewGuid();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        ArrangeChurch(sdk, first, firstSlot, channel, start, "matching");
        ArrangeChurch(sdk, second, secondSlot, channel, start, fault);
        sdk.Setup(service => service.Retrieve("new_linechannel", channel, It.IsAny<ColumnSet>()))
            .Returns(new Entity("new_linechannel", channel)
            {
                ["new_product"] = fault == "wrong-channel-product" ? "OtherProduct" : "GoodShepherd2",
                ["new_channeltype"] = new OptionSetValue(100000001),
                ["new_channelstatus"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            });

        var readback = new ActivationAllocationReadback(first, second, start, start.AddMinutes(1));
        Assert.Equal(expected, readback.Matches(sdk.Object, CancellationToken.None));
    }

    /// <summary>交接的教會代碼、正式帳戶與原意圖都必須各自獨立，衝突時在任何 SDK 呼叫前停止。</summary>
    [Theory]
    [InlineData("code")]
    [InlineData("account")]
    [InlineData("intent")]
    public void Readback_RefusesOverlappingHandoffBeforeReading(string overlap)
    {
        DateTime start = new(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
        var first = new ActivationAllocationFixture("g103", Guid.NewGuid(), Guid.NewGuid());
        var second = new ActivationAllocationFixture(
            overlap == "code" ? first.Code : "g104",
            overlap == "account" ? first.Account : Guid.NewGuid(),
            overlap == "intent" ? first.Intent : Guid.NewGuid());
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);

        Assert.Throws<InvalidOperationException>(() =>
            new ActivationAllocationReadback(first, second, start, start.AddMinutes(1)).Matches(sdk.Object, CancellationToken.None));
        sdk.VerifyNoOtherCalls();
    }

    /// <summary>為一間教會提供限定欄位的合成資料，查詢必須帶教會、配發操作及原意圖完整鍵。</summary>
    private static void ArrangeChurch(Mock<IOrganizationService> sdk, ActivationAllocationFixture fixture, Guid slot,
        Guid channel, DateTime start, string fault)
    {
        sdk.Setup(service => service.Retrieve("account", fixture.Account, It.IsAny<ColumnSet>()))
            .Returns(new Entity("account", fixture.Account)
            {
                ["new_tenantcode"] = fixture.Code,
                ["new_product"] = "GoodShepherd2",
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0),
                ["new_channelslot"] = new EntityReference("new_channelslot", fault == "wrong-account-slot" ? Guid.NewGuid() : slot)
            });
        sdk.Setup(service => service.Retrieve("new_paymentintent", fixture.Intent, It.IsAny<ColumnSet>()))
            .Returns((string _, Guid _, ColumnSet columns) =>
            {
                Assert.DoesNotContain("new_providerdescription", columns.Columns);
                return new Entity("new_paymentintent", fixture.Intent)
                {
                    ["new_product"] = "GoodShepherd2",
                    ["new_tenantid"] = new EntityReference("account", fault == "wrong-payment-owner" ? Guid.NewGuid() : fixture.Account),
                    ["new_purpose"] = new OptionSetValue(100000000),
                    ["new_intentstatus"] = new OptionSetValue(fault == "unknown-payment" ? 100000001 : 100000002),
                    ["new_merchantorderno"] = fixture.Intent.ToString("N"),
                    ["createdon"] = start.AddSeconds(1)
                };
            });
        sdk.Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(query => query.EntityName == "new_slotrequest" &&
            query.Criteria.Conditions.Any(condition => condition.AttributeName == "new_tenant" &&
                condition.Values.Count == 1 && Equals(condition.Values[0], fixture.Account)))))
            .Returns((QueryExpression query) =>
            {
                Assert.Equal(2, query.TopCount);
                Assert.Equal(3, query.Criteria.Conditions.Count);
                Assert.All(query.Criteria.Conditions, condition => Assert.Equal(ConditionOperator.Equal, condition.Operator));
                Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_operation" &&
                    Equals(Assert.Single(condition.Values), 100000000));
                Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_correlationid" &&
                    Equals(Assert.Single(condition.Values), fixture.Intent.ToString("D")));
                var request = new Entity("new_slotrequest", Guid.NewGuid())
                {
                    ["new_tenant"] = new EntityReference("account", fixture.Account),
                    ["new_operation"] = new OptionSetValue(100000000),
                    ["new_correlationid"] = (fault == "wrong-event" ? Guid.NewGuid() : fixture.Intent).ToString("D"),
                    ["new_result"] = new OptionSetValue(fault == "waiting" ? 100000001 : 100000000),
                    ["new_slot"] = new EntityReference("new_channelslot", slot),
                    ["new_channel"] = new EntityReference("new_linechannel", channel),
                    ["createdon"] = start.AddSeconds(fault == "historic" ? -2 : 2)
                };
                return new EntityCollection(fault == "duplicate-request" ? [request, request] : [request])
                {
                    MoreRecords = fault == "paged-request"
                };
            });
        if (fault != "shared-slot")
        {
            sdk.Setup(service => service.Retrieve("new_channelslot", slot, It.IsAny<ColumnSet>()))
                .Returns(new Entity("new_channelslot", slot)
                {
                    ["new_tenant"] = new EntityReference("account", fault == "wrong-slot-owner" ? Guid.NewGuid() : fixture.Account),
                    ["new_channel"] = new EntityReference("new_linechannel", channel),
                    ["new_slotstatus"] = new OptionSetValue(100000001),
                    ["statecode"] = new OptionSetValue(0)
                });
        }
    }
}
