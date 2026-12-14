/*
檔案整體說明
目的與定位：離線檢查 G2-6 LiveGS2 的反序清理資格，避免以外部資料或異動後的意圖產生刪除請求。
主要流程：使用嚴格合成 SDK 回傳本案或注入異常的意圖，驗查詢限定主鍵及唯一結果、版本與所有權。
使用邊界與維護：每案獨立產生主鍵與服務，沒有網路、租約或外部檔案，僅執行清理前的讀回驗證。
失敗處理與驗證：有效列須保留對應 CAS 版本，漂移資料必須被斷言拒絕，不能退化為查無資料。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd2.Web.Offering;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Offering;

/// <summary>測試實機清理前置的合成故障，不取得實機鎖，也不計入 D365 寫入回執。</summary>
public sealed class OfferingIntentCleanupTests
{
    /// <summary>同鍵異教會、已入帳、重複列及缺版本都必須拒絕。只有完整匹配的原列能攜帶原版本送交清理。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("tenant")]
    [InlineData("fee")]
    [InlineData("status")]
    [InlineData("version")]
    [InlineData("duplicate")]
    [InlineData("merchant")]
    [InlineData("business")]
    [InlineData("note")]
    public void CleanupRequiresExactPreparedRow(string fault)
    {
        var draft = Guid.NewGuid();
        var order = new OfferingCardOrder(draft, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1m, null,
            OfferingEndpoints.Profile, "GS2O" + draft.ToString("N"), OfferingCardState.Prepared, "");
        var expected = OfferingIntentLiveTests.ExpectedRows(order)[2];
        var actual = OfferingIntentLiveTests.ExpectedRows(order)[2];
        actual.RowVersion = "73";
        actual["statecode"] = new OptionSetValue(0);
        var response = new EntityCollection();
        response.Entities.Add(actual);
        switch (fault)
        {
            case "tenant": actual["new_tenantid"] = new EntityReference("account", Guid.NewGuid()); break;
            case "fee": actual["new_feeid"] = new EntityReference("new_fee", Guid.NewGuid()); break;
            case "status": actual["new_intentstatus"] = new OptionSetValue(100000001); break;
            case "version": actual.RowVersion = null; break;
            case "duplicate": response.Entities.Add(actual); break;
            case "merchant": actual["new_merchantkey"] = "other"; break;
            case "business": actual["new_businesskey"] = "other"; break;
            case "note": actual["new_note"] = "changed"; break;
        }
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns(response);
        if (fault == "valid")
        {
            var target = OfferingIntentLiveTests.ReadOwned(sdk.Object, expected);
            Assert.NotNull(target);
            Assert.Equal(draft, target.Id);
            Assert.Equal("73", target.RowVersion);
        }
        else Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => OfferingIntentLiveTests.ReadOwned(sdk.Object, expected));
        var query = Assert.IsType<QueryExpression>(Assert.Single(sdk.Invocations).Arguments[0]);
        Assert.Equal(2, query.TopCount);
        var condition = Assert.Single(query.Criteria.Conditions);
        Assert.Equal("new_gs2offeringintentid", condition.AttributeName);
        Assert.Equal(ConditionOperator.Equal, condition.Operator);
        Assert.Equal(draft, Assert.Single(condition.Values));
    }
}
