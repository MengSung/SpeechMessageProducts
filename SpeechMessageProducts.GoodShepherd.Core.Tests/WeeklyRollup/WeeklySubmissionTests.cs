/*
檔案整體說明
目的與定位：驗證 G2-2 週報表單純值的欄位界限，對齊線 C 已發布的 R2-C-024 Memo(400) 欄位。
主要功能與流程：以純值輸入測試代禱及備註恰為 400 字元時可接受，超過一字元或含控制字元時拒絕；不建立 D365 連線、不保存輸入，也不截斷內容。
使用邊界與維護：測試只使用合成文字，沒有租約、身分、租戶狀態或外部資源。若 D365 欄位長度變更，必須先有 Published readback，並同步修改 Core 上限與此測試。
失敗處理與驗證：此測試保護寫入前的資料容量契約；任何超長內容被接受都可能造成 D365 交易拒絕或內容被截斷，故以邊界值斷言作為決定性驗收。
*/
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.WeeklyRollup;

/// <summary>保護週報文字與已發布 400 字元 Memo 欄位的相容界限。</summary>
public sealed class WeeklySubmissionTests
{
    /// <summary>確認兩欄各自接受容量邊界，不把有效本文縮短。</summary>
    [Fact]
    public void IsValid_AcceptsBothPublishedMemoLimits()
    {
        var value = new string('字', WeeklySubmission.MaximumTextLength);

        Assert.True(new WeeklySubmission(0, 0, value, value).IsValid());
    }

    /// <summary>確認任一欄超出容量即在 D365 呼叫前拒絕整個輸入。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IsValid_RejectsTextLongerThanPublishedMemo(bool prayer)
    {
        var value = new string('字', WeeklySubmission.MaximumTextLength + 1);
        var submission = prayer
            ? new WeeklySubmission(0, 0, value, null)
            : new WeeklySubmission(0, 0, null, value);

        Assert.False(submission.IsValid());
    }

    /// <summary>控制字元拒絕仍適用，避免容量調整放寬輸入本文規則。</summary>
    [Fact]
    public void IsValid_RejectsControlCharacters()
    {
        Assert.False(new WeeklySubmission(0, 0, "不可見\u0001字元", null).IsValid());
    }
}
