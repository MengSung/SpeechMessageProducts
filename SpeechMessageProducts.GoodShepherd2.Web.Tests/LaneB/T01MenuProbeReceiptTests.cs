/*
檔案整體說明
目的與定位：驗證 G1-4 測試只接受 GoodShepherd2Test 單張探測的同輪結案回執。
主要功能與流程：以合成回執重現缺檔、作業錯配、站內失敗、Channel 改派、控制入口未關閉及建立清理鏈不完整。
以正式讀取器核對這些回合皆被拒絕，成功時才能取得原基線。
使用邊界與維護：每案擁有自己的暫存目錄，讀取器同步歸還檔案把手，finally 回收目錄。
測試涵蓋受限回執的關聯規則，檔案來自合成資料，無遠端連線或正式驗收證據。
*/
using System.Security.Cryptography;
using System.Text.Json;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>以純本機回執鎖定探測工作、終態、入口關閉讀回及 Channel 的關聯。</summary>
public sealed class T01MenuProbeReceiptTests
{
    /// <summary>注入缺檔、錯範圍及維運關閉讀回錯配，證明只有同輪且已關閉的入口可進整組驗收。</summary>
    [Theory]
    [InlineData("same-round", true)]
    [InlineData("legacy-final-only", false)]
    [InlineData("foreign-claim", false)]
    [InlineData("foreign-settlement", false)]
    [InlineData("nonterminal", false)]
    [InlineData("failure", false)]
    [InlineData("other-channel", false)]
    [InlineData("other-church", false)]
    [InlineData("missing-closure", false)]
    [InlineData("foreign-closure", false)]
    [InlineData("closure-not-disabled", false)]
    [InlineData("wrong-site", false)]
    [InlineData("wrong-settlement-hash", false)]
    [InlineData("wrong-authority-hash", false)]
    [InlineData("closure-after-lock-window", false)]
    [InlineData("missing-intent", false)]
    [InlineData("wrong-intent-name", false)]
    [InlineData("baseline-changed", false)]
    [InlineData("different-budget-hour", false)]
    [InlineData("create-budget-missing", false)]
    [InlineData("create-id-invalid", false)]
    [InlineData("ownership-operation-mismatch", false)]
    [InlineData("missing-delete-response", false)]
    [InlineData("different-deleted-id", false)]
    public void ReadProbeBaseline_RequiresSuccessfulSameRound(string scenario, bool succeeds)
    {
        var root = Directory.CreateTempSubdirectory("gs2-cx007-receipt-");
        try
        {
            var operation = Guid.NewGuid();
            var channel = Guid.NewGuid();
            var deadline = new DateTimeOffset(2026, 12, 6, 4, 15, 0, TimeSpan.Zero);
            var authorityHash = new string('B', 64);
            var baseline = new MenuChannelBaseline(new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
                scenario == "other-channel" ? Guid.NewGuid() : channel, 0, 0, 0, new string('A', 64));
            Write(root, "menu-probe-final.json", new { OperationId = operation, Baseline = baseline });
            if (scenario != "legacy-final-only")
            {
                Write(root, "claimed.json", new
                {
                    OperationId = scenario == "foreign-claim" ? Guid.NewGuid() : operation,
                    Church = scenario == "other-church" ? "g202" : "g201",
                    AuthoritySha256 = authorityHash,
                    AuthorityExpiresUtc = deadline
                });
                WriteProbeHistory(root, scenario, operation, baseline, deadline.UtcTicks / TimeSpan.TicksPerHour);
                var settlement = Write(root, "settled.json", new
                {
                    OperationId = scenario == "foreign-settlement" ? Guid.NewGuid() : operation,
                    Terminal = scenario != "nonterminal"
                });
                if (scenario != "missing-closure")
                {
                    Write(root, "closed.json", new
                    {
                        OperationId = scenario == "foreign-closure" ? Guid.NewGuid() : operation,
                        AuthoritySha256 = scenario == "wrong-authority-hash" ? new string('C', 64) : authorityHash,
                        SettlementSha256 = scenario == "wrong-settlement-hash" ? new string('D', 64) :
                            Convert.ToHexString(SHA256.HashData(settlement)),
                        SiteName = scenario == "wrong-site" ? "JesusTest" : "GoodShepherd2Test",
                        EnableFileAbsent = scenario != "closure-not-disabled",
                        ObservedUtc = scenario == "closure-after-lock-window" ? deadline : deadline.AddMinutes(-1)
                    });
                }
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

    /// <summary>
    /// 按站內寫入順序建立同輪意圖、額度、服務回覆、歸屬及刪除證據。每案只改一項來源值或省略一檔，
    /// 讓驗收測試能辨識單一不一致，即使終止及關閉回執齊備也不能以完成檔單獨作證。
    /// </summary>
    private static void WriteProbeHistory(DirectoryInfo root, string scenario, Guid operation, MenuChannelBaseline baseline, long hour)
    {
        if (scenario != "missing-intent")
        {
            Write(root, "menu-probe-intent.json", new
            {
                OperationId = operation,
                Name = scenario == "wrong-intent-name" ? "gs2-t01-probe-other" : $"gs2-t01-probe-{operation:N}",
                Baseline = scenario == "baseline-changed" ? baseline with { InventorySha256 = new string('C', 64) } : baseline,
                BudgetHourUtc = hour
            });
        }

        Write(root, "menu-probe-budget.json", new
        {
            OperationId = operation,
            BudgetHourUtc = scenario == "different-budget-hour" ? hour + 1 : hour,
            DeleteConfirmed = true,
            CreateConfirmed = scenario != "create-budget-missing"
        });
        const string menuId = "richmenu-probe0123";
        Write(root, "menu-probe-create-response.json", new
        {
            OperationId = operation,
            MenuId = scenario == "create-id-invalid" ? null : menuId,
            ValidId = scenario != "create-id-invalid"
        });
        Write(root, "menu-probe-created.json", new
        {
            OperationId = scenario == "ownership-operation-mismatch" ? Guid.NewGuid() : operation,
            MenuId = menuId
        });
        if (scenario != "missing-delete-response")
        {
            Write(root, "menu-probe-delete-response.json", new
            {
                OperationId = operation,
                MenuId = scenario == "different-deleted-id" ? "richmenu-other0123" : menuId
            });
        }
    }

    /// <summary>寫入測試自有目錄的單份合成回執並回傳原始位元組，供產生同輪讀回雜湊。</summary>
    private static byte[] Write<T>(DirectoryInfo root, string fileName, T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        File.WriteAllBytes(Path.Combine(root.FullName, fileName), bytes);
        return bytes;
    }
}
