/*
檔案整體說明
目的與定位：離線驗證 F5 實機清理只會採用本輪 c121／c124 的正式發送紀錄，且用當次讀回版本產生條件刪除。
主要功能與流程：建立合成 SDK Entity 與寫前清冊範圍，涵蓋 LINE 接受與政策拒絕的相異終態。
信任與失敗：注入錯租戶、主鍵、批次、產品、終態、筆數及缺版本，必須在組合 SDK 寫入候選前拒絕。
使用邊界與維護：沒有網路、設定、秘密或外部資源；每案獨占可變 Entity，從未把候選送出。
決定性斷言：合法候選僅指向該次正式列與版本，錯誤一律擲出固定例外，合成紀錄不代表實機結果。
*/
using System;
using System.IO;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>合成接縫保護發送讀回及清理的完整所有權，只在本機一般測試執行。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "F5")]
public sealed class F5PushLiveRecordProofTests
{
    /// <summary>接受及非測試政策拒絕各用各的 canonical 批次，只有同主鍵的條件刪除可發布。</summary>
    [Theory]
    [InlineData("c121")]
    [InlineData("c124")]
    public void Record_ExactOwnedTerminalRow_ProducesVersionedDelete(string code)
    {
        var (scope, summary, row) = Sample(code);
        var request = F5PushLiveRecordProof.CreateDelete(scope, summary, row);
        Assert.Equal("new_sendrecord", request.Target.LogicalName);
        Assert.Equal(summary.RecordId, request.Target.Id);
        Assert.Equal("123", request.Target.RowVersion);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, request.ConcurrencyBehavior);
    }

    /// <summary>只改一個安全或驗收欄位；不完整或不同範圍的資料不能交給執行者。</summary>
    [Theory]
    [InlineData("new_sendrecordid", "same-display-other-id")]
    [InlineData("new_tenant", "other-tenant")]
    [InlineData("new_product", "GoodButler")]
    [InlineData("new_channelkey", "9999999999")]
    [InlineData("new_correlationid", "another-operation")]
    [InlineData("new_batchkey", "another-batch-key")]
    [InlineData("new_batchindex", 0)]
    [InlineData("new_recipientcount", 2)]
    [InlineData("new_messagecount", 0)]
    [InlineData("new_result", 100000000)]
    [InlineData("new_attempts", 1)]
    [InlineData("new_errorcode", "ForeignRecipient")]
    public void Record_TerminalRowDoesNotMatchScope_Refused(string field, object changed)
    {
        var (scope, summary, row) = Sample("c124");
        row[field] = changed;
        Assert.Throws<InvalidDataException>(() => F5PushLiveRecordProof.CreateDelete(scope, summary, row));
    }

    /// <summary>缺零嘗試欄或不合法的 RowVersion 都不能以 SDK 預設值代填。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("not-a-version")]
    [InlineData("0")]
    public void Record_BadVersionOrMissingCounter_Refused(string? version)
    {
        var (scope, summary, row) = Sample("c124");
        row.RowVersion = version;
        Assert.Throws<InvalidDataException>(() => F5PushLiveRecordProof.CreateDelete(scope, summary, row));
        row.RowVersion = "123";
        row.Attributes.Remove("new_attempts");
        Assert.Throws<InvalidDataException>(() => F5PushLiveRecordProof.CreateDelete(scope, summary, row));
    }

    /// <summary>用共用鍵演算法與正式純值摘要製作一致資料，避免以硬編碼錯誤鍵讓負向測試假綠。</summary>
    private static (F5LiveJournalTenant Scope, SendBatchSummary Summary, Entity Row) Sample(string code)
    {
        var tenant = Guid.NewGuid();
        var id = Guid.NewGuid();
        var correlation = "f5-" + Guid.NewGuid().ToString("N") + "-" + code;
        var accepted = code == "c121";
        var index = accepted ? 0 : -1;
        var key = SendBatchKeys.Create("GoodShepherd2", "2012804957", tenant, correlation, index);
        var outcome = accepted ? SendRecordOutcome.Accepted : SendRecordOutcome.Rejected;
        return (new F5LiveJournalTenant(code, tenant, "2012804957", correlation, key), new SendBatchSummary(id, 1, outcome),
            new Entity("new_sendrecord", id)
            {
                RowVersion = "123",
                ["new_sendrecordid"] = id,
                ["new_tenant"] = new EntityReference("account", tenant),
                ["new_product"] = "GoodShepherd2",
                ["new_channelkey"] = "2012804957",
                ["new_correlationid"] = correlation,
                ["new_batchkey"] = key,
                ["new_batchindex"] = index,
                ["new_batchcount"] = 1,
                ["new_messagecount"] = 1,
                ["new_recipientcount"] = 1,
                ["new_category"] = new OptionSetValue((int)MessageCategory.Transactional),
                ["new_result"] = new OptionSetValue((int)outcome),
                ["new_attempts"] = accepted ? 1 : 0,
                ["new_errorcode"] = accepted ? null : "NonTestTenant"
            });
    }
}
