/*
檔案整體說明
目的與定位：保護 E6 電子發票後台路由的授權、買方資料遮罩與錯誤回應契約。
主要功能與流程：透過 ASP.NET Core 實際註冊的路由執行要求，逐一驗證缺少呼叫端範圍時不解析賣方、不建構資料服務；以合成偏好及帶敏感字串的解析故障檢查實際序列化結果。
使用邊界與維護：測試不啟動監聽器、不連 SQL 或平台；每案獨立擁有主機、要求範圍與記憶體串流，依序釋放。測試替身只保留該案合成值，不共享身分或記錄真正的個資。
*/
using System.Collections.Immutable;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.AspNetCore.Endpoints;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Services;
using Xunit;

namespace SpeechMessage.Invoicing.Tests.E6;

/// <summary>直接執行真正映射的要求委派，核對 HTTP 狀態及資料發布邊界，不連任何平台。</summary>
public sealed class InvoicingEndpointTests
{
    /// <summary>六條路由在缺少驗證範圍時，連解析器／資料依賴都不得解析；PUT 不讀輸入。</summary>
    [Theory]
    [InlineData("GET", "/invoicing/invoices")]
    [InlineData("GET", "/invoicing/invoices/{invoiceId:guid}/timeline")]
    [InlineData("GET", "/invoicing/health")]
    [InlineData("GET", "/invoicing/pending")]
    [InlineData("GET", "/invoicing/buyer-preference")]
    [InlineData("PUT", "/invoicing/buyer-preference")]
    public async Task Endpoints_WithoutScope_Return401_NoData(string method, string pattern)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton<IInvoicingCallerScope>(new Caller(null));
        // 工廠若被呼叫就拋出；其他資料服務也刻意不註冊。任何依賴取用都無法偽裝成 401。
        builder.Services.AddScoped<ISellerResolver>(_ => throw new InvalidOperationException("Unexpected resolution"));
        await using var app = builder.Build();
        app.MapInvoicingEndpoints();
        var response = await InvokeAsync(app, method, pattern, "{");
        Assert.Equal(StatusCodes.Status401Unauthorized, response.Status);
        Assert.Empty(response.Body);
        Assert.Equal(0, response.Consumed);
    }

    /// <summary>允許的要求只發布遮罩 DTO，真實解析故障也不將原始例外或賣方秘密混入本文。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Endpoints_ResponseContainsNoSecrets(bool resolverFails)
    {
        const string carrier = "synthetic-carrier-string";
        const string taxId = "00000000";
        const string email = "synthetic-buyer@example.invalid";
        const string credential = "synthetic-credential-reference";
        var scope = new SellerScope(Guid.NewGuid(), "GS", SellerKind.Platform, null);
        var profile = new SellerProfile(scope, taxId, "合成賣方", "Fake", IssueMode.Managed,
            InvoicingEnvironment.Test, 0, false, credential);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton<IInvoicingCallerScope>(new Caller(new InvoicingCaller("GS", SellerKind.Platform, null)));
        builder.Services.AddSingleton<ISellerResolver>(new Resolver(profile, resolverFails));
        builder.Services.AddSingleton<IInvoicingBuyerReferenceProvider, BuyerReference>();
        builder.Services.AddScoped(_ => new BuyerPreferenceService(
            new ReadPreference(new BuyerPreference(scope.SellerId, ImmutableArray<byte>.Empty, CarrierChoice.MobileBarcode,
                carrier, taxId, email, BuyerPreferenceVerificationState.Verified, DateTimeOffset.UnixEpoch)),
            new TestKey(), null!, TimeProvider.System));
        await using var app = builder.Build();
        app.MapInvoicingEndpoints();

        var response = await InvokeAsync(app, "GET", "/invoicing/buyer-preference", "");
        Assert.Equal(resolverFails ? 500 : 200, response.Status);
        if (resolverFails)
            Assert.Empty(response.Body);
        else
            Assert.Contains("maskedCarrier", response.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(carrier, response.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(taxId, response.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(email, response.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(credential, response.Body, StringComparison.Ordinal);
    }

    /// <summary>取得實際路由的要求委派，在獨立要求範圍模擬 HTTP 與回應串流。</summary>
    private static async Task<(int Status, string Body, long Consumed)> InvokeAsync(WebApplication app,
        string method, string pattern, string body)
    {
        var endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Single(item => item.RoutePattern.RawText == pattern
                && item.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains(method));
        await using var scope = app.Services.CreateAsyncScope();
        await using var responseBody = new MemoryStream();
        await using var requestBody = new MemoryStream(Encoding.UTF8.GetBytes(body));
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection(requestBody.Length > 0));
        context.Request.Method = method;
        context.Request.Body = requestBody;
        context.Request.ContentType = "application/json";
        context.Request.RouteValues["invoiceId"] = Guid.NewGuid().ToString("D");
        context.Response.Body = responseBody;
        await endpoint.RequestDelegate!(context);
        return (context.Response.StatusCode, Encoding.UTF8.GetString(responseBody.ToArray()), requestBody.Position);
    }

    /// <summary>替不開網路監聽的 HTTP 測試描述是否有 JSON 負載。</summary>
    private sealed record BodyDetection(bool CanHaveBody) : IHttpRequestBodyDetectionFeature;

    /// <summary>模擬主機已驗證身分或未驗證的空值，沒有跨測試快取。</summary>
    private sealed record Caller(InvoicingCaller? Identity) : IInvoicingCallerScope
    {
        public ValueTask<InvoicingCaller?> GetVerifiedCallerAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(Identity);
    }

    /// <summary>回傳合成設定，或模擬內層例外攜帶敏感的設定參照。</summary>
    private sealed record Resolver(SellerProfile Profile, bool Fails) : ISellerResolver
    {
        public Task<SellerProfile?> ResolveAsync(InvoicingCaller caller, CancellationToken cancellationToken) =>
            Fails ? throw new InvalidOperationException(Profile.CredentialReference) : Task.FromResult<SellerProfile?>(Profile);
    }

    /// <summary>模擬可信主機取得穩定買受人參照，不消費要求欄位。</summary>
    private sealed class BuyerReference : IInvoicingBuyerReferenceProvider
    {
        public ValueTask<string?> GetVerifiedBuyerReferenceAsync(HttpContext context,
            InvoicingCaller caller, CancellationToken cancellationToken) => ValueTask.FromResult<string?>("synthetic-subject");
    }

    /// <summary>僅供當案離線讀取驗證的合成金鑰，不載入任何部署設定。</summary>
    private sealed class TestKey : IBuyerPreferenceKeyProvider
    {
        private readonly byte[] key = new byte[32];

        public ReadOnlyMemory<byte> GetKey() => key;
    }

    /// <summary>只模擬當案單筆偏好讀取；不支援寫入、沒有 SQL 及長期狀態。</summary>
    private sealed record ReadPreference(BuyerPreference Preference) : IBuyerPreferenceStore
    {
        public Task<BuyerPreference?> FindAsync(Guid sellerId, ReadOnlyMemory<byte> buyerKey,
            CancellationToken cancellationToken) => Task.FromResult<BuyerPreference?>(Preference);

        public Task SaveAsync(Guid sellerId, BuyerPreference preference, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
