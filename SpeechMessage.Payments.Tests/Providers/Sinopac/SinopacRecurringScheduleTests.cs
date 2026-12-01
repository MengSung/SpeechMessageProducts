/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 F10 永豐定期定額建立入口遵守 V2.6 扣款總期數、頻率與週期的輸入契約。
 * 主要功能：把邊界值、錯誤週期及被 Metadata 覆寫的非信用卡類型交給真正的定期 provider。
 * 非法輸入須回固定業務拒絕及空結果，連第一筆 Nonce 都不能發出；合法邊界應進入同一正式傳輸接縫。
 * 測試資料與隔離：每個案例使用自有的合成商店與不可路由的 .invalid 網域設定，使用受控 handler 計數後回 400。
 * 不發出真正網路請求，也不讀環境、憑證設定、銀行頁面或付款資料。計數只跟隨單次測試案例。
 * 生命週期與驗證：HttpClient 擁有 handler 並於案例結束時 Dispose；provider 處置該次假回應，不保存請求或背景工作。
 * 注入的 400 只證明合法資料能走到受控傳輸，永豐簽章內容沿用既有離線協定測試，沙箱另作實機驗收。
 */
using System.Net;
using SpeechMessage.Localization;
using SpeechMessage.Payments.Configuration;
using SpeechMessage.Payments.Models;
using SpeechMessage.Payments.Providers.Sinopac;
using Xunit;

namespace SpeechMessage.Payments.Tests.Providers.Sinopac;

/// <summary>以正式定期建立入口驗證排程輸入；每案只接受自身的合成傳輸觀測。</summary>
public sealed class SinopacRecurringScheduleTests
{
    /// <summary>注入一項不合法的排程值或非信用卡類型，確認拒絕在第一筆 HTTP 前完成。</summary>
    [Theory]
    [InlineData("1", "D", "1", "C")]
    [InlineData("1000", "D", "1", "C")]
    [InlineData("2", "D", "0", "C")]
    [InlineData("2", "D", "100", "C")]
    [InlineData("2", "Q", "1", "C")]
    [InlineData("2", "m", "1", "C")]
    [InlineData("2", "MONTHLY", "1", "C")]
    [InlineData("+2", "D", "1", "C")]
    [InlineData("2", "D", "1", "A")]
    public async Task CreateRecurring_InvalidSchedule_FailsBeforeNonce(
        string periods,
        string unit,
        string frequency,
        string payType)
    {
        var profile = CreateSyntheticProfile();
        var handler = new NonceProbe();
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await provider.CreateRecurringAsync(
            profile, CreateRequest(profile.Name, periods, unit, frequency, payType), CancellationToken.None);

        Assert.Equal(PaymentStatus.Failed, result.Status);
        Assert.Equal(0, handler.Calls);
        Assert.Equal(PaymentErrorKind.RequestInvalid, result.Error.Kind);
        Assert.Equal("RecurringRequestInvalid", result.Error.Message);
        Assert.Empty(result.Charges);
    }

    /// <summary>公開的 V2.6 邊界及四個週期都能走到正式傳輸，避免修正把合法期數一併拒絕。</summary>
    [Theory]
    [InlineData("2", "D", "1")]
    [InlineData("12", "W", "1")]
    [InlineData("12", "M", "20")]
    [InlineData("999", "Y", "99")]
    public async Task CreateRecurring_SupportedSchedule_ReachesNonce(string periods, string unit, string frequency)
    {
        var profile = CreateSyntheticProfile();
        var handler = new NonceProbe();
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await provider.CreateRecurringAsync(
            profile, CreateRequest(profile.Name, periods, unit, frequency, "C"), CancellationToken.None);

        Assert.Equal(PaymentStatus.Unknown, result.Status);
        Assert.Equal(1, handler.Calls);
        Assert.NotEqual(PaymentErrorKind.RequestInvalid, result.Error.Kind);
    }

    /// <summary>建立本案專屬的中立付款請求，刻意從 Metadata 傳送可覆寫的付款種類以保護解析順序。</summary>
    private static PaymentCreateRequest CreateRequest(
        string profileName,
        string periods,
        string unit,
        string frequency,
        string payType) => new()
    {
        ProfileName = profileName,
        ProductOrderId = "SYNTHETIC-F10-SCHEDULE",
        PaymentMethod = "C",
        Total = new Money(100m, "TWD"),
        Metadata = new Dictionary<string, string>
        {
            ["DeductTotalNum"] = periods,
            ["PeriodType"] = unit,
            ["DeductFreq"] = frequency,
            ["PayType"] = payType
        }
    };

    /// <summary>產生只供測試傳輸接縫的公開合成資料，無法用於任何真實商店，設定於本案結束後釋放。</summary>
    private static PaymentMerchantProfile CreateSyntheticProfile() => new()
    {
        Name = "SyntheticF10Schedule",
        Provider = PaymentProviderKind.Sinopac,
        Environment = PaymentEnvironment.Sandbox,
        Credentials = new Dictionary<string, string>
        {
            ["ShopNo"] = "SYNTHETIC-SHOP",
            ["XKeyId"] = "SYNTHETIC-KEY-ID",
            ["A1"] = "0011223344556677",
            ["A2"] = "8899AABBCCDDEEFF",
            ["B1"] = "1021324354657687",
            ["B2"] = "98A9BACBDCEDFE0F"
        },
        Endpoints = new Dictionary<string, string>
        {
            ["ApiBaseUrl"] = "https://sandbox.schedule.invalid/QPay/"
        }
    };

    /// <summary>在第一次 HTTP 呼叫注入固定失敗，只記次數，由目前案例的 HttpClient 擁有。</summary>
    private sealed class NonceProbe : HttpMessageHandler
    {
        /// <summary>本案碰到正式傳輸接縫的次數；不保留 request、Header 或內容。</summary>
        internal int Calls { get; private set; }

        /// <summary>以不可路由網域確認接到該案的 Nonce；用既定回應終止流程，不送往外部。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal("sandbox.schedule.invalid", request.RequestUri!.Host);
            Assert.EndsWith("/Nonce", request.RequestUri.AbsolutePath, StringComparison.Ordinal);
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
        }
    }
}
