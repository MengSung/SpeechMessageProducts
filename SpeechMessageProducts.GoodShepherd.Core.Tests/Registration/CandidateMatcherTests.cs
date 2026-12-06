/*
檔案整體說明
目的與定位：驗證 G1-7 姓名與電話比對的候選邊界，供後續註冊送審流程使用。
主要功能與流程：以合成 Contact ID 驗證同名不同電話可分別命中、同名同電話的不同
正式 ID 保持獨立、他教會資料不出現在候選，並注入正式鍵重複及不完整來源。
使用邊界與維護：測試呼叫純領域規則，所有合成名冊由個別案例擁有。沒有外部寫入、
持久狀態或資源待排空。測試只驗候選輸出，完整送審與綁定流程由後續整合測試驗證。
*/
using System;
using SpeechMessageProducts.GoodShepherd.Core.Registration;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Registration;

/// <summary>鎖定候選比對的教會隔離與正式身分規則。</summary>
public sealed class CandidateMatcherTests
{
    /// <summary>姓名與格式等價的電話相同時，供審核的候選仍保留各自的正式 ID。</summary>
    [Fact]
    public void SameNameAndPhone_PreservesDistinctContactIds()
    {
        var church = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var result = CandidateMatcher.FindForReview(church, " 王小明 ", "0912-345-678",
        [
            new(church, first, "王小明", "0912345678"),
            new(church, second, "王小明", "0912 345 678"),
            new(church, Guid.NewGuid(), "王小美", "0912345678")
        ]);
        Assert.Equal(new[] { first, second }, result);
    }

    /// <summary>相同姓名和不同電話可分別命中各自的正式 Contact，候選不得依姓名合併。</summary>
    [Fact]
    public void Register_SameNameDifferentPhone_NotMerged()
    {
        var church = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        RegistrationCandidate[] records =
        [
            new(church, first, "合成會友", "0912345678"),
            new(church, second, "合成會友", "0987654321")
        ];
        Assert.Equal(first, Assert.Single(CandidateMatcher.FindForReview(church, "合成會友", "0912345678", records)));
        Assert.Equal(second, Assert.Single(CandidateMatcher.FindForReview(church, "合成會友", "0987654321", records)));
    }

    /// <summary>他教會即使姓名和電話完全一致，也不得成為這次送審候選。</summary>
    [Fact]
    public void Register_MatchOnlyWithinTenant()
    {
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        RegistrationCandidate[] records =
        [
            new(church, contact, "合成會友", "0912345678"),
            new(Guid.NewGuid(), Guid.NewGuid(), "合成會友", "0912345678")
        ];
        Assert.Equal(contact, Assert.Single(CandidateMatcher.FindForReview(church, "合成會友", "0912345678", records)));
        Assert.Empty(CandidateMatcher.FindForReview(Guid.NewGuid(), "合成會友", "0912345678", records));
    }

    /// <summary>同教會重複正式 ID 時整批拒絕，即使其中一筆電話不同也不能交付部分結果。</summary>
    [Fact]
    public void DuplicateIdentity_RejectsWholeCandidateSet()
    {
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        Assert.Throws<InvalidOperationException>(() => CandidateMatcher.FindForReview(church, "王小明", "0912345678",
        [
            new(church, contact, "王小明", "0912345678"),
            new(church, contact, "王小明", "0987654321")
        ]));
    }

    /// <summary>缺正式 ID 或資料源已知部分截斷時，禁止把可見資料當成完整候選。</summary>
    [Fact]
    public void MissingIdentityOrIncompleteSource_RejectsCandidateSet()
    {
        var church = Guid.NewGuid();
        Assert.Throws<InvalidOperationException>(() => CandidateMatcher.FindForReview(church, "王小明", "0912345678",
            [new(church, Guid.Empty, "王小明", "0912345678")]));
        Assert.Throws<InvalidOperationException>(() => CandidateMatcher.FindForReview(church, "王小明", "0912345678",
            [], hasMoreRecords: true));
    }
}
