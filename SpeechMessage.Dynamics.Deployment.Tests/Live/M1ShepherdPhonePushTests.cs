/*
檔案整體說明
目的與定位：以合成租戶、品牌、手機和發送收據驗證 M1 手機步驟的三筆固定操作。
主要流程：執行兩筆租戶內正向與一筆跨租戶反例，對照執行順序、固定鍵、收據及重入行為。
使用邊界與驗證：替身不連 D365 或 LINE，不代表實機送達；注入相同圖片、未知傳輸及拒絕案誤送。
資源與隔離：每案獨占暫存收據與替身清單，沒有共用背景工作、真手機識別或憑據，結束只移除本案檔案。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessage.Assets;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>離線驗證 M1 的發送次序與失敗即停契約，不模擬使用者實際收件。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1ShepherdPhonePushTests
{
    private const string PhoneOne = "U00000000000000000000000000000001";
    private const string PhoneTwo = "U00000000000000000000000000000002";

    /// <summary>正案各用自己的租戶與品牌，第三筆用甲教會及第二手機並須零傳輸。已落意圖的回合不能重送。</summary>
    [Fact]
    public async Task Push_BindsEachTenantAndUsesSecondPhoneForTheNegativeCase()
    {
        using var run = new Fixture();
        await run.RunAsync();
        Assert.Equal(3, run.Calls.Count);
        Assert.Equal((run.First, PhoneOne, run.FirstLogo), run.Calls[0]);
        Assert.Equal((run.Second, PhoneTwo, run.SecondLogo), run.Calls[1]);
        Assert.Equal((run.First, PhoneTwo, run.FirstLogo), run.Calls[2]);
        Assert.Equal(4, run.EvidenceCount);
        Assert.Equal(3, run.Operations.Select(operation => operation.BatchKey).Distinct(StringComparer.Ordinal).Count());
        await Assert.ThrowsAsync<IOException>(() => run.RunAsync());
        Assert.Equal(3, run.Calls.Count);
        foreach (var file in run.Evidence)
        {
            Assert.DoesNotContain(PhoneOne, file, StringComparison.Ordinal);
            Assert.DoesNotContain(PhoneTwo, file, StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-request", file, StringComparison.Ordinal);
        }
    }

    /// <summary>相同內容的兩枚圖片不得進入發送；單筆結果不明或不小心發送反例時不得生成成功收據。</summary>
    [Theory]
    [InlineData("same-logo", 0, 0)]
    [InlineData("second-logo-mismatch", 0, 0)]
    [InlineData("uncertain", 1, 1)]
    [InlineData("unverified-version", 1, 1)]
    [InlineData("negative-sent", 3, 3)]
    [InlineData("repeat-record", 2, 2)]
    public async Task Push_StopsWithoutPublishingUnverifiedResult(string fault, int calls, int evidence)
    {
        using var run = new Fixture(fault);
        await Assert.ThrowsAsync<InvalidDataException>(() => run.RunAsync());
        Assert.Equal(calls, run.Calls.Count);
        Assert.Equal(evidence, run.EvidenceCount);
    }

    /// <summary>每案擁有純合成送出與 SDK 收據，不建立共用服務、HTTP 或背景資源。</summary>
    private sealed class Fixture(string fault = "") : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("m1-phone-push-");
        private readonly Guid run = Guid.NewGuid();
        private readonly Guid organization = Guid.NewGuid();
        private readonly Guid firstRecord = Guid.NewGuid();

        /// <summary>兩個互異的本案正式主鍵形狀。</summary>
        internal Guid First { get; } = Guid.NewGuid();
        /// <summary>第二支手機的本案權威租戶。</summary>
        internal Guid Second { get; } = Guid.NewGuid();
        /// <summary>甲教會名稱及 Logo 只在合成請求被驗證，沒有對外發布。</summary>
        internal PublicAsset FirstLogo => Logo(First, 'a');
        /// <summary>可注入相同 SHA，模擬兩邊誤用同一張圖片。</summary>
        internal PublicAsset SecondLogo => Logo(Second, fault == "same-logo" ? 'a' : 'b');
        /// <summary>發送替身的輸入，單案所有，供精確對照發送路由。</summary>
        internal List<(Guid Tenant, string Phone, PublicAsset Logo)> Calls { get; } = [];
        /// <summary>正式批次鍵的先後順序與唯一性。</summary>
        internal List<M1ShepherdPhonePush.Operation> Operations { get; } = [];
        /// <summary>只從本案目錄讀取寫前和個別已驗終態。</summary>
        internal IEnumerable<string> Evidence => root.EnumerateFiles().Select(file => File.ReadAllText(file.FullName));
        /// <summary>每一個已通過的步驟才會增加收據。</summary>
        internal int EvidenceCount => root.EnumerateFiles().Count();

        /// <summary>以合成已確認的手機範圍呼叫相同三步協調器；實機外層必須透過同輪收據取得該範圍。</summary>
        internal Task RunAsync() => M1ShepherdPhonePush.RunVerifiedAsync(root.FullName, run, organization,
            new M1ShepherdPhoneEnrollment.Scope(First, Second, PhoneTwo), PhoneOne, FirstLogo, SecondLogo,
            VerifyLogo, SendAsync, ReadVersion, CancellationToken.None);

        /// <summary>確認兩枚圖都在首筆前驗證，第二張可模擬讀回不全。</summary>
        private Task VerifyLogo(PublicAsset asset, Guid tenant, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(tenant == First ? FirstLogo : SecondLogo, asset);
            return tenant == Second && fault == "second-logo-mismatch"
                ? Task.FromException(new InvalidDataException("Synthetic logo mismatch."))
                : Task.CompletedTask;
        }

        /// <summary>只在有效的本輪正式鍵返回版本，可注入不合法版本以驗失敗保留意圖。</summary>
        private string ReadVersion(M1ShepherdPhonePush.Operation operation, Guid record, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Contains(operation, Operations);
            Assert.NotEqual(Guid.Empty, record);
            return fault == "unverified-version" ? "0" : "7";
        }

        /// <summary>將回應和觀察結果一起交回，精確注入未知、重用正式主鍵及反例有傳輸。</summary>
        private Task<M1ShepherdPhonePush.Delivery> SendAsync(M1ShepherdPhonePush.Operation operation, string phone,
            PublicAsset logo, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add((operation.Tenant, phone, logo));
            Operations.Add(operation);
            var rejected = operation.Reason != PushRejectedReason.None;
            var record = Calls.Count == 1 || fault == "repeat-record" ? firstRecord : Guid.NewGuid();
            var result = new M1ShepherdPhonePush.Delivery(rejected ? 0 : 1, fault == "uncertain", operation.Reason,
                [new(record, 1, rejected ? SendRecordOutcome.Rejected : SendRecordOutcome.Accepted)],
                !rejected || fault == "negative-sent" ? 1 : 0, rejected ? 0 : 200,
                rejected ? [] : ["synthetic-request" + Calls.Count]);
            return Task.FromResult(result);
        }

        /// <summary>供 F7 既有格式檢查的合成公開資產，不發出任何 GET。</summary>
        private static PublicAsset Logo(Guid tenant, char digest)
        {
            var sha = new string(digest, 64);
            return new(new Uri("https://gs2-test.speechmessage.com.tw/assets/GoodShepherd2/" + tenant.ToString("N") +
                "/" + sha[..16] + "-0123456789abcdef.png"), sha);
        }

        /// <summary>只清除此案建立的單層收據目錄。</summary>
        public void Dispose()
        {
            foreach (var file in root.EnumerateFiles()) file.Delete();
            root.Delete();
        }
    }
}
