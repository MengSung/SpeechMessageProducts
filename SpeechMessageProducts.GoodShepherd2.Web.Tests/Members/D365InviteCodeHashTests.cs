/*
檔案整體說明
目的與定位：驗證 G1-7 邀請碼產生與 D365 查詢摘要的密碼學邊界。
主要功能與流程：以固定合成教會、Channel、作業及用途建立候選，檢查八碼只含核定 ASCII 字元，
相同公開作業資料不會重複推導出相同明碼；另驗證摘要長度、正規化及不同 LINE 主體隔離。
使用邊界與維護：測試直接呼叫純 helper，不建立 Host、D365 SDK、LINE client 或持久化資源。
隨機候選僅在單次斷言中存活，固定使用 256 個候選使碰撞機率可忽略；決定性契約為格式限制、
明碼不由可見作業識別確定性導出、摘要固定長度且主體摘要互異。正式兌換鎖由另一交易測試負責。
*/
using System;
using System.Collections.Generic;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>防止公開 OperationId 可預測邀請明碼，並驗證摘要輸出不洩漏原 LINE 主體。</summary>
public sealed class D365InviteCodeHashTests
{
    private const string UserA = "U0123456789abcdef0123456789abcdef";
    private const string UserB = "Uabcdef0123456789abcdef0123456789";
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    /// <summary>同一公開作業與範圍重複呼叫仍取得獨立隨機明碼，不可由 OperationId 推導。</summary>
    [Fact]
    public void DeriveCode_UsesIndependentCryptographicCandidates()
    {
        var request = new InviteIssueRequest(new InviteScope(Guid.NewGuid(), Guid.NewGuid()),
            InvitePurpose.MemberBinding, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var values = new HashSet<string>(StringComparer.Ordinal);

        for (var index = 0; index < 256; index++)
        {
            var code = D365InviteCodeHash.DeriveCode(request, index % 8);
            Assert.Equal(8, code.Length);
            Assert.All(code, character => Assert.Contains(character, Alphabet));
            Assert.True(values.Add(code), "隨機候選發生重複，發碼流程必須重新查詢唯一鍵並重試。");
        }
    }

    /// <summary>摘要固定為 D365 欄位長度且大小寫正規化一致，無效格式不降級處理。</summary>
    [Fact]
    public void HashCode_NormalizesCanonicalCodeAndRejectsInvalidInput()
    {
        var digest = D365InviteCodeHash.HashCode("AbCd2345");

        Assert.Equal(64, digest.Length);
        Assert.Equal(digest, D365InviteCodeHash.HashCode("ABCD2345"));
        Assert.Throws<ArgumentException>(() => D365InviteCodeHash.HashCode("ABCD0123"));
    }

    /// <summary>使用者鎖定索引只接受 canonical LINE ID，且不同主體產生不同固定長度摘要。</summary>
    [Fact]
    public void HashSubject_IsBoundedCanonicalAndIsolated()
    {
        var digestA = D365InviteCodeHash.HashSubject(UserA);
        var digestB = D365InviteCodeHash.HashSubject(UserB);

        Assert.Equal(64, digestA.Length);
        Assert.Equal(64, digestB.Length);
        Assert.NotEqual(digestA, digestB);
        Assert.Throws<ArgumentException>(() => D365InviteCodeHash.HashSubject("U-not-canonical"));
    }
}
