/*
檔案整體說明
目的與定位：F9純postback語法及不可變輸入契約的離線測試，保護正式解析入口。
主要功能與流程：以固定合成正式GUID與32byte十六進位憑證驗approve／reject，注入重複鍵、錯順序、空白、URL編碼、範圍溢位及附加欄位；驗拒絕時out為null且字串摘要不回顯憑證。
使用邊界與維護：沒有網路、SDK、外部秘密或資源owner，所有候選由當次測試保留；以真RED→GREEN保護正式語法，不把離線測試當實機驗證。
*/
using Xunit;

namespace SpeechMessage.Approvals.Tests;

/// <summary>固定canonical語法是處理器接受的唯一入口；不存在模糊URL解碼或未知參數後門。</summary>
public sealed class ApprovalPostbackParserTests
{
    private const string Id = "01020304050607080910111213141516";
    private const string Token = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    /// <summary>固定approve精確解析正式主鍵及憑證，不憑token授權，也不容許approve帶退回序號。</summary>
    [Fact]
    public void Postback_Approve_ProducesExactDetachedCandidate()
    {
        Assert.True(ApprovalPostbackParser.TryParse($"ap={Id}&t={Token}&d=approve", out var input));
        Assert.NotNull(input);
        Assert.Equal(Guid.ParseExact(Id, "N"), input.ApprovalId);
        Assert.Equal(Token, input.Token);
        Assert.Equal(ApprovalDecision.Approve, input.Decision);
        Assert.Null(input.ReasonIndex);
        Assert.DoesNotContain(Token, input.ToString(), StringComparison.Ordinal);
    }

    /// <summary>退回可以沒有原因或選0到9；是否必填與索引是否存在由伺服器保存的清單再次驗證。</summary>
    [Theory]
    [InlineData("", null)]
    [InlineData("&r=0", 0)]
    [InlineData("&r=9", 9)]
    public void Postback_Reject_ParsesOnlyCanonicalReason(string suffix, int? reason)
    {
        Assert.True(ApprovalPostbackParser.TryParse($"ap={Id}&t={Token}&d=reject{suffix}", out var input));
        Assert.NotNull(input);
        Assert.Equal(ApprovalDecision.Reject, input.Decision);
        Assert.Equal(reason, input.ReasonIndex);
    }

    /// <summary>每個變形都須在SDK或Actor解析前拒絕，防止額外鍵、重複鍵、編碼與序號歧義。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("ap={id}&t={token}&d=approve&r=0")]
    [InlineData("ap={id}&t={token}&d=reject&r=10")]
    [InlineData("ap={id}&t={token}&d=reject&r=01")]
    [InlineData("ap={id}&t={token}&d=reject&r=-1")]
    [InlineData("ap={id}&t={token}&d=approve&d=reject")]
    [InlineData("t={token}&ap={id}&d=approve")]
    [InlineData("ap={id}&t={token}&d=APPROVE")]
    [InlineData("ap={id}&t={token}&d=approve ")]
    [InlineData("ap={id}&t={token}&d=approve%20")]
    [InlineData("ap={id}&t={token}&d=approve&unknown=x")]
    [InlineData("ap=00000000000000000000000000000000&t={token}&d=approve")]
    [InlineData("ap={id}&t=short&d=approve")]
    [InlineData("ap={id}&t={token}&d=reject&r=９")]
    public void Postback_MalformedData_Invalid(string template)
    {
        string data = template.Replace("{id}", Id, StringComparison.Ordinal).Replace("{token}", Token, StringComparison.Ordinal);
        Assert.False(ApprovalPostbackParser.TryParse(data, out var input));
        Assert.Null(input);
    }
}
