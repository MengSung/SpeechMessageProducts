/*
檔案整體說明
目的與定位：驗證 G1-4 測試只接受 GoodShepherd2Test 單張探測的同輪結案回執。
主要功能與流程：以合成回執重現缺檔、作業錯配、站內失敗與 Channel 改派。
以正式讀取器核對這些回合皆被拒絕，成功時才能取得原基線。
使用邊界與維護：每案擁有自己的暫存目錄，讀取器同步歸還檔案把手，finally 回收目錄。
測試涵蓋受限回執的關聯規則，檔案來自合成資料，無遠端連線或正式驗收證據。
*/
using System.Text.Json;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>以純本機回執鎖定探測工作、終態及 Channel 的關聯。</summary>
public sealed class T01MenuProbeReceiptTests
{
    /// <summary>注入缺失或不同作業的回執，證明舊版單份完成檔無法進入整組驗收。</summary>
    [Theory]
    [InlineData("same-round", true)]
    [InlineData("legacy-final-only", false)]
    [InlineData("foreign-claim", false)]
    [InlineData("foreign-settlement", false)]
    [InlineData("nonterminal", false)]
    [InlineData("failure", false)]
    [InlineData("other-channel", false)]
    [InlineData("other-church", false)]
    public void ReadProbeBaseline_RequiresSuccessfulSameRound(string scenario, bool succeeds)
    {
        var root = Directory.CreateTempSubdirectory("gs2-cx007-receipt-");
        try
        {
            var operation = Guid.NewGuid();
            var channel = Guid.NewGuid();
            var baseline = new MenuChannelBaseline(new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
                scenario == "other-channel" ? Guid.NewGuid() : channel, 0, 0, 0, new string('A', 64));
            Write(root, "menu-probe-final.json", new { OperationId = operation, Baseline = baseline });
            if (scenario != "legacy-final-only")
            {
                Write(root, "claimed.json", new
                {
                    OperationId = scenario == "foreign-claim" ? Guid.NewGuid() : operation,
                    Church = scenario == "other-church" ? "g202" : "g201",
                    AuthoritySha256 = new string('B', 64)
                });
                Write(root, "settled.json", new
                {
                    OperationId = scenario == "foreign-settlement" ? Guid.NewGuid() : operation,
                    Terminal = scenario != "nonterminal"
                });
            }
            if (scenario == "failure")
                Write(root, "failure.json", new { OperationId = operation });

            if (succeeds)
                Assert.Equal(baseline, T01MenuLiveTests.ReadProbeBaseline(root.FullName, channel));
            else
                Assert.Throws<InvalidDataException>(() => T01MenuLiveTests.ReadProbeBaseline(root.FullName, channel));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>寫入測試自有目錄的單份合成回執，Stream 由檔案 API 當下開啟及歸還。</summary>
    private static void Write<T>(DirectoryInfo root, string fileName, T value) =>
        File.WriteAllBytes(Path.Combine(root.FullName, fileName), JsonSerializer.SerializeToUtf8Bytes(value));
}
