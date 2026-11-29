/*
檔案整體說明
目的與定位：離線核對 M1 好管家兩個測試租戶共用同一個 Channel 時，清理只使用各自的正式推播列。
主要功能與流程：以共用批次鍵演算法建立兩組合成 Gateway 結果、HTTP 狀態和 Dataverse 資料列。注入不同租戶、錯產品、同一正式列、外部結果不明及版本缺失故障。
使用邊界與維護：不連網、不讀秘密、不送出刪除，合成物件只存活於個別測試。
驗證方式：決定性斷言為合法雙案只產生兩個各自帶版本的條件刪除候選，任一案不明或矛盾則整批拒絕。
*/
using System;
using System.IO;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>以離線 SDK 資料保護機器預演兩案的證據與條件清理邊界。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1GoodButlerSendProofTests
{
    private const string Channel = "1999999999";

    /// <summary>共用相同 Channel 時，新舊正式 ID 不可被顯示文字或候選位置取代。</summary>
    [Fact]
    public void BothExactGoodButlerResults_ProduceIndependentVersionedDeletes()
    {
        var run = Guid.NewGuid();
        var first = Sample(run, "b001", "101");
        var second = Sample(run, "b002", "102", attempts: 2);

        var deletes = M1GoodButlerSendProof.CreateDeletes(run, Channel, first, second);

        Assert.Collection(deletes,
            firstDelete =>
            {
                Assert.Equal(first.Row.Id, firstDelete.Target.Id);
                Assert.Equal("101", firstDelete.Target.RowVersion);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, firstDelete.ConcurrencyBehavior);
            },
            secondDelete =>
            {
                Assert.Equal(second.Row.Id, secondDelete.Target.Id);
                Assert.Equal("102", secondDelete.Target.RowVersion);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, secondDelete.ConcurrencyBehavior);
            });
    }

    /// <summary>篡改一項驗收或身分欄位後不發布任何候選，清理由正式而非推測的版本保護。</summary>
    [Theory]
    [InlineData("new_product", "GoodShepherd2")]
    [InlineData("new_channelkey", "1888888888")]
    [InlineData("new_batchkey", "foreign-batch")]
    [InlineData("new_correlationid", "foreign-operation")]
    [InlineData("new_attempts", 2)]
    [InlineData("new_batchindex", -1)]
    [InlineData("new_recipientcount", 0)]
    [InlineData("new_errorcode", "transport-unconfirmed")]
    public void OneChangedRow_RefusesTheWholeProof(string field, object value)
    {
        var run = Guid.NewGuid();
        var first = Sample(run, "b001", "101");
        var second = Sample(run, "b002", "102");
        second.Row[field] = value;

        Assert.Throws<InvalidDataException>(() => M1GoodButlerSendProof.CreateDeletes(run, Channel, first, second));
    }

    /// <summary>交換共用 Channel 的租戶或複用 ID 時，即使兩筆各有 HTTP 200 也不得跨租戶清理。</summary>
    [Fact]
    public void SwappedTenantOrReusedSendId_RefusesTheWholeProof()
    {
        var run = Guid.NewGuid();
        var first = Sample(run, "b001", "101");
        var second = Sample(run, "b002", "102");

        Assert.Throws<InvalidDataException>(() => M1GoodButlerSendProof.CreateDeletes(run, Channel, second, first));
        Assert.Throws<InvalidDataException>(() => M1GoodButlerSendProof.CreateDeletes(run, Channel, first,
            Sample(run, "b002", "102", recordId: first.Row.Id)));
        Assert.Throws<InvalidDataException>(() => M1GoodButlerSendProof.CreateDeletes(run, Channel, first,
            Sample(run, "b002", "102", tenantId: first.TenantId)));
        second.Row["new_tenant"] = new EntityReference("account", first.TenantId);
        Assert.Throws<InvalidDataException>(() => M1GoodButlerSendProof.CreateDeletes(run, Channel, first, second));
    }

    /// <summary>外部送出結果未知、HTTP 次數不符或讀回沒有版本時，保留清冊供原批次對帳。</summary>
    [Fact]
    public void UnknownResultOrMissingVersion_RefusesTheWholeProof()
    {
        var run = Guid.NewGuid();
        var first = Sample(run, "b001", "101");
        var second = Sample(run, "b002", "102");

        Assert.Throws<InvalidDataException>(() => M1GoodButlerSendProof.CreateDeletes(run, Channel, first,
            second with { HttpStatus = 202 }));
        Assert.Throws<InvalidDataException>(() => M1GoodButlerSendProof.CreateDeletes(run, Channel, first,
            second with { HttpAttempts = 2 }));
        Assert.Throws<InvalidDataException>(() => M1GoodButlerSendProof.CreateDeletes(run, Channel, first,
            second with { Summary = second.Summary with { Outcome = SendRecordOutcome.Uncertain } }));
        Assert.Throws<InvalidDataException>(() => M1GoodButlerSendProof.CreateDeletes(run, Channel, first,
            second with { RequestIdHash = first.RequestIdHash }));
        second.Row.RowVersion = "0";
        Assert.Throws<InvalidDataException>(() => M1GoodButlerSendProof.CreateDeletes(run, Channel, first, second));
    }

    /// <summary>依實際 Gateway 紀錄形狀建立合成已讀回列，ID 互斥及欄位故障分別由測試控制。</summary>
    private static M1GoodButlerSendEvidence Sample(Guid run, string code, string version, Guid? recordId = null,
        Guid? tenantId = null, int attempts = 1)
    {
        var tenant = tenantId ?? Guid.NewGuid();
        var id = recordId ?? Guid.NewGuid();
        var correlation = "m1-" + run.ToString("N") + "-" + code;
        var key = SendBatchKeys.Create("GoodButler", Channel, tenant, correlation, 0);
        var row = new Entity("new_sendrecord", id)
        {
            RowVersion = version,
            ["new_sendrecordid"] = id,
            ["new_tenant"] = new EntityReference("account", tenant),
            ["new_product"] = "GoodButler",
            ["new_channelkey"] = Channel,
            ["new_correlationid"] = correlation,
            ["new_batchkey"] = key,
            ["new_batchindex"] = 0,
            ["new_batchcount"] = 1,
            ["new_recipientcount"] = 1,
            ["new_messagecount"] = 1,
            ["new_category"] = new OptionSetValue((int)MessageCategory.Transactional),
            ["new_result"] = new OptionSetValue((int)SendRecordOutcome.Accepted),
            ["new_attempts"] = attempts
        };
        var receipt = new string(code == "b001" ? 'A' : 'B', 64);
        return new(tenant, new(id, 1, SendRecordOutcome.Accepted), 200, attempts, receipt, row);
    }
}
