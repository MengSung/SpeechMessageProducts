/*
檔案整體說明
目的與定位：核對 F3 網站使用的 Channel 目錄中繼資料契約，區分正確產品、核定的公開 Channel 鍵與登錄／營運狀態。
主要功能與流程：測試以合成資料列驗證精確的資料形狀與固定摘要；錯誤列不得輸出公開鍵、識別、版本或秘密。
資源與隔離：離線案例只建立本案資料陣列，不使用組態、網路或背景資源；不宣稱網站或 Webhook 實機通過。
驗證方式：正控制核對兩個產品的精確列數及摘要；故障注入涵蓋缺列、跨產品、錯鍵或狀態、重複 ID 及非預期密文。
*/
using System;
using System.IO;
using ToolUtilityNameSpace.Channels;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>用固定合成鍵核對唯讀產品檢查，不接觸組織或實際 Channel。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "F3")]
public sealed class F3ChannelDirectoryContractTests
{
    /// <summary>精確驗兩個產品各自的列數及僅登錄列，不輸出任何鍵或資料庫 ID。</summary>
    [Fact]
    public void DirectoryMetadata_ProjectsOnlyProductAndCounts()
    {
        var shepherd = new[]
        {
            Row("GoodShepherd2", "31"),
            Row("GoodShepherd2", "33", DirectoryChannelStatus.Registered),
            Row("GoodShepherd2", "32")
        };
        Assert.Equal("GoodShepherd2 operating=2 registered=1",
            F3ChannelPoolLiveSupport.SummarizeDirectoryMetadata("GoodShepherd2", ["31", "32", "33"], shepherd));
        Assert.Equal("GoodButler operating=1 registered=0",
            F3ChannelPoolLiveSupport.SummarizeDirectoryMetadata("GoodButler", ["41"], [Row("GoodButler", "41")]));
    }

    /// <summary>污染一個完整結果後，整批必須拒絕，且拒絕不包含故障列內容。</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("foreign")]
    [InlineData("key")]
    [InlineData("status")]
    [InlineData("identity")]
    [InlineData("credential")]
    [InlineData("handoff")]
    public void DirectoryMetadata_RejectsUnapprovedResults(string fault)
    {
        var first = Row("GoodShepherd2", "31");
        var rows = fault switch
        {
            "missing" => [first, Row("GoodShepherd2", "33", DirectoryChannelStatus.Registered)],
            _ => new[]
            {
                first,
                new ChannelDirectoryRecord(fault == "identity" ? first.Id : Guid.NewGuid(),
                    fault == "foreign" ? "GoodButler" : "GoodShepherd2", fault == "key" ? "99" : "32",
                    fault == "status" ? DirectoryChannelStatus.Disabled : DirectoryChannelStatus.Operating,
                    "1", first.ModifiedOn, fault == "credential" ? "synthetic-ciphertext" : null),
                Row("GoodShepherd2", "33", DirectoryChannelStatus.Registered)
            }
        };
        string[] keys = fault == "handoff" ? ["31", "31", "33"] : ["31", "32", "33"];
        var error = Assert.Throws<InvalidDataException>(() =>
            F3ChannelPoolLiveSupport.SummarizeDirectoryMetadata("GoodShepherd2", keys, rows));
        Assert.Equal("F3 contract: directory-metadata.", error.Message);
    }

    /// <summary>建立本案獨有正式 ID 模樣的資料列，並使用固定 UTC 時刻避免測試時間相依。</summary>
    private static ChannelDirectoryRecord Row(string product, string key, DirectoryChannelStatus status = DirectoryChannelStatus.Operating) =>
        new(Guid.NewGuid(), product, key, status, "1", new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc));
}
