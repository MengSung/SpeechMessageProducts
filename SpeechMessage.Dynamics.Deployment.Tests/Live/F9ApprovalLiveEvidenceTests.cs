/*
檔案整體說明
目的與定位：F9 實機判定條件的離線故障注入，不建立測試租戶、呼叫 Dataverse 或發送 LINE。
主要功能與流程：以合成決定、F5批次與HTTP純值驗證兩個獨立成功門檻；兩次決定一勝一敗、失敗決定保留實際勝者資訊，且第二張卡有真正單一HTTP 200及已持久化接受結果才可通過。
故障注入與斷言：注入雙贏、雙輸、缺名稱或UTC、已接受但沒有本輪HTTP、409、空或重複request-id、未對帳以及錯誤正式批次ID；任何差異不得產生驗收純值。
使用邊界與維護：所有輸入合成，不涵蓋遠端送達、手機畫面或租戶復原；測試不帶Live3P，沒有連線、timer、檔案或待清理資源。
*/
using System;
using System.IO;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessage.Approvals;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>分開驗證D365競爭與LINE平台接受，不讓任一半的成功替代另一半的證據。</summary>
public sealed class F9ApprovalLiveEvidenceTests
{
    private static readonly DateTimeOffset DecisionTime = new(2026, 11, 29, 1, 0, 0, TimeSpan.Zero);

    /// <summary>競爭順序無關，只要一Applied及一AlreadyDecided，且名稱精確等於權威勝者名稱並有UTC。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Race_OneWinnerWithAuthoritativeName_Confirms(bool reverse)
    {
        var applied = new ApprovalOutcome(ApprovalOutcomeKind.Applied);
        var already = new ApprovalOutcome(ApprovalOutcomeKind.AlreadyDecided, "合成勝者", DecisionTime);
        F9ApprovalLiveEvidence.RequireRace(reverse ? already : applied, reverse ? applied : already, "合成勝者");
    }

    /// <summary>第二人資料缺失、錯名、非UTC或沒有真正一勝一已決定，整輪不符合成功證據。</summary>
    [Theory]
    [InlineData(ApprovalOutcomeKind.Applied, "合成勝者", 0)]
    [InlineData(ApprovalOutcomeKind.Forbidden, "合成勝者", 0)]
    [InlineData(ApprovalOutcomeKind.AlreadyDecided, "別人", 0)]
    [InlineData(ApprovalOutcomeKind.AlreadyDecided, "", 0)]
    [InlineData(ApprovalOutcomeKind.AlreadyDecided, "合成勝者", 8)]
    public void Race_MissingExpectedResult_Refused(ApprovalOutcomeKind second, string name, int offset)
    {
        var one = new ApprovalOutcome(ApprovalOutcomeKind.Applied);
        var two = new ApprovalOutcome(second, name, DecisionTime.ToOffset(TimeSpan.FromHours(offset)));
        Assert.Throws<InvalidDataException>(() => F9ApprovalLiveEvidence.RequireRace(one, two, "合成勝者"));
    }

    /// <summary>本輪單次HTTP200、單一有界有效request-id及已接受正式批次是獨立且同時必要的輸出證據。</summary>
    [Fact]
    public void Delivery_ValidHttpAndPersistentBatch_ReturnsOnlySafeEvidence()
    {
        Guid formal = Guid.NewGuid();
        var result = F9ApprovalLiveEvidence.RequireDelivery(1, false, PushRejectedReason.None,
            [new SendBatchSummary(formal, 1, SendRecordOutcome.Accepted)], 1, 200, ["line-test-01"]);
        Assert.Equal(formal, result.RecordId);
        Assert.Equal("line-test-01", result.RequestId);
    }

    /// <summary>HTTP與批次證據不可互相代替；注入status、空ID、對帳、空GUID或錯批次即拒絕。</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("repeat")]
    [InlineData("http409")]
    [InlineData("missing")]
    [InlineData("multi")]
    [InlineData("bad-id")]
    [InlineData("uncertain")]
    [InlineData("foreign")]
    [InlineData("not-final")]
    [InlineData("no-formal-id")]
    [InlineData("no-batch")]
    public void Delivery_IncompleteOrAmbiguous_Refused(string fault)
    {
        var batch = new SendBatchSummary(fault == "no-formal-id" ? Guid.Empty : Guid.NewGuid(), 1,
            fault == "not-final" ? SendRecordOutcome.Uncertain : SendRecordOutcome.Accepted);
        string[] requestIds = fault switch { "missing" => [], "multi" => ["a", "b"], "bad-id" => ["bad id"], _ => ["line-test-01"] };
        Assert.Throws<InvalidDataException>(() => F9ApprovalLiveEvidence.RequireDelivery(1, fault == "uncertain",
            fault == "foreign" ? PushRejectedReason.ForeignScope : PushRejectedReason.None,
            fault == "no-batch" ? [] : [batch], fault == "none" ? 0 : fault == "repeat" ? 2 : 1,
            fault == "http409" ? 409 : 200, requestIds));
    }
}
