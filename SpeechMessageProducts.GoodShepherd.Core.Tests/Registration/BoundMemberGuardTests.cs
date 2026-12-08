/*
檔案整體說明
目的與定位：驗證 G1-7 已綁定會友換 LINE 主體必須人工審核的純 Core 契約。
主要功能與流程：使用合成教會、Contact 與主體值覆蓋首次綁定、同主體重送、換綁、跨教會及格式錯誤。
每個案例只呼叫純判斷，不連接 D365，也不建立或修改任何會友關係。
使用邊界與維護：測試不持有背景工作、SDK、連線或暫存資源。決定性的斷言是只有同教會未綁定
Contact 可進入 Bind，不同主體永遠回 ManualReview，異教會與無效本次主體回 Rejected。
*/
using System;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Registration;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Registration;

/// <summary>測試已綁定 Contact 不會被另一 LINE 主體的邀請靜默改綁。</summary>
public sealed class BoundMemberGuardTests
{
    private const string CurrentUser = "U0123456789abcdef0123456789abcdef";
    private const string OtherUser = "Uabcdef0123456789abcdef0123456789";

    /// <summary>同教會的首次綁定及相同主體重送可分辨，改綁轉 F9 人工審核。</summary>
    [Fact]
    public void Evaluate_FirstBindingSameSubjectAndDifferentSubjectHaveDistinctOutcomes()
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(BoundMemberDisposition.Bind,
            BoundMemberGuard.Evaluate(scope, scope.ChurchId, null, CurrentUser));
        Assert.Equal(BoundMemberDisposition.AlreadyBound,
            BoundMemberGuard.Evaluate(scope, scope.ChurchId, CurrentUser, CurrentUser));
        Assert.Equal(BoundMemberDisposition.ManualReview,
            BoundMemberGuard.Evaluate(scope, scope.ChurchId, OtherUser, CurrentUser));
    }

    /// <summary>異教會 Contact、本次主體格式錯誤及無法解析的舊綁定都不得自動授權。</summary>
    [Fact]
    public void Evaluate_ForeignOrMalformedIdentityFailsClosed()
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(BoundMemberDisposition.Rejected,
            BoundMemberGuard.Evaluate(scope, Guid.NewGuid(), null, CurrentUser));
        Assert.Equal(BoundMemberDisposition.Rejected,
            BoundMemberGuard.Evaluate(scope, scope.ChurchId, null, "not-a-line-user"));
        Assert.Equal(BoundMemberDisposition.ManualReview,
            BoundMemberGuard.Evaluate(scope, scope.ChurchId, "legacy-invalid", CurrentUser));
    }
}
