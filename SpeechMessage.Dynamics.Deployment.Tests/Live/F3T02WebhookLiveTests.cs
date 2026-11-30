/*
檔案整體說明
目的與定位：執行好牧人 2.0 專屬 T02 的 F3 Webhook 實機驗收，與配發、T01 及一般離線驗證分開選取，避免重跑資料庫驗收時意外發送驗證事件。
主要功能與流程：持機器固定 D365 與 LINE 鎖，以 HTTPS 確認固定測試站就緒，用 LINE 的 short-lived／long-lived token 驗證端點取得官方 Channel ID，再讀 T02 現行 Webhook。只為尚未有網址的 T02 設定固定路徑；錯址、未啟用及讀回不符均拒絕。只測已讀回的配置且要求 success=true，事件目的地固定為核定測試網址，並在成功後再讀回配置。只查 token 歸屬的輔助方法也供 F5 驗 T01，該方法不查或改 Webhook。
使用邊界與維護：只接受交接的 T02 和核定 ID，不讀其他 Channel、D365 憑據或 LINE userId，不使用 redirect、cookie、token URL 或任意 host。驗證端點只在 HTTPS form body 傳 token，Webhook API 只在單次 Authorization header 傳送。成功與否都不讀取或輸出遠端錯誤本文。
隔離與資源：原驗收各自持有兩把唯讀鎖 handle；唯讀診斷不進入寫入資源鎖。兩者分別擁有自己的 User Secrets 根、HttpClient、deadline 及共用本機診斷。所有操作逐次 await，單次 HTTP 最多十秒、整案最多兩分鐘，回應上限 64 KiB。先釋放 response／request 與 client，再終止設定生命週期、反序放鎖，無跨案狀態。獨立唯讀入口只保存固定網址是否相符及 active 布林，不使用寫入款式或測試事件；初次 PUT 後原驗收只輪詢 404 的快取讀回，每隔 4 秒且最多等待 15 次，其他錯誤不重試。鎖檔由呼叫端釋放，測試不碰檔案內容。
失敗與驗證：異常只交共用 file-only 診斷並回固定操作名稱或例外型別。已明確讀回正確端點才能測試，初次設定結果不明時下輪先讀回，既存精確網址不重送設定。合成案例只驗操作順序與安全拒絕，不代表本實機入口已通過。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using SpeechMessage.Dynamics.Deployment.Schema;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>只在明確選取 F3Webhook 且兩把線 A 資源鎖成立時執行，測試發現不讀取設定或呼叫 HTTP。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "F3Webhook")]
public sealed class F3T02WebhookLiveTests(ITestOutputHelper output)
{
    /// <summary>驗證固定 T02 的已啟用端點和官方測試；不發送訊息或接受產品 Channel 代替。</summary>
    [Fact]
    public async Task T02_WebhookEndpointIsActive_AndLineTestSucceeds()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(root, "evidence", "F3-T02-webhook", "Logs"),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        var stage = "resource-locks";
        try
        {
            var locks = Path.Combine(root, "locks");
            var legacy = Path.Combine(locks, "test-env.lock");
            if (File.Exists(legacy) || Directory.Exists(legacy))
                throw new InvalidDataException("F3 T02 cannot use the legacy resource lock.");
            using var d365 = OpenLock(Path.Combine(locks, "test-env-d365.lock"));
            using var line = OpenLock(Path.Combine(locks, "test-env-line.lock"));

            stage = "configuration";
            var settings = new ConfigurationBuilder()
                .AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
            using var settingsOwner = (IDisposable)settings;
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            {
                Timeout = TimeSpan.FromSeconds(10),
                MaxResponseContentBufferSize = 64 * 1024
            };
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            stage = "test-endpoint";
            await F3T02WebhookProbe.VerifyAsync(client, settings["ThreeProducts:Line:T02:ChannelId"],
                settings["ThreeProducts:Line:T02:ChannelAccessToken"], deadline.Token);
            output.WriteLine("F3 T02 endpoint active; LINE webhook/test success=true.");
        }
        catch (Exception exception)
        {
            _ = diagnostics.Report(exception, "F3T02WebhookLiveTests." + stage, notify: false);
            var reason = exception is F3T02WebhookProbe.RejectedException rejection ? rejection.Reason : exception.GetType().Name;
            throw new InvalidOperationException("F3 T02 failed at " + stage + " (" + reason + ").");
        }
    }

    /// <summary>持有既有線 A／F3 的獨立資源鎖至測試結束，拒絕連結、錯 lane／WP 與過長內容。</summary>
    private static FileStream OpenLock(string path)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length is < 1 or > 1024) throw new InvalidDataException("Invalid F3 T02 lock receipt size.");
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 1024, true);
            var parts = reader.ReadToEnd().TrimStart('\uFEFF').Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 || parts[0] != "lane=A" || parts[1] != "wp=F3" ||
                !parts[2].StartsWith("start=", StringComparison.Ordinal) ||
                !DateTimeOffset.TryParseExact(parts[2][6..], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new InvalidDataException("F3 T02 lock has a different owner.");
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}


/// <summary>獨立選取的 T02 實機唯讀診斷；不替代原 F3Webhook 的驗收或發送驗證事件。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "F3T02EndpointReadOnly")]
public sealed class F3T02EndpointReadOnlyLiveTests(ITestOutputHelper output)
{
    /// <summary>只輸出是否有端點、網址是否核定及 active；短命設定與 HTTP 物件一併排空後釋放。</summary>
    [Fact]
    public async Task T02_ReportsOnlyConfigurationState()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(root, "evidence", "F3-T02-webhook", "Logs"),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        try
        {
            using var settings = (ConfigurationRoot)new ConfigurationBuilder()
                .AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            {
                Timeout = TimeSpan.FromSeconds(10),
                MaxResponseContentBufferSize = 64 * 1024
            };
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var observed = await F3T02WebhookProbe.ReadOnlyEndpointAsync(client, settings["ThreeProducts:Line:T02:ChannelId"],
                settings["ThreeProducts:Line:T02:ChannelAccessToken"], deadline.Token);
            var active = observed.Active switch { true => "true", false => "false", null => "not-observed" };
            output.WriteLine($"F3 T02 read-only: exists={observed.Exists}; exact-endpoint={observed.ExactEndpoint}; active={active}.");
        }
        catch (Exception exception)
        {
            _ = diagnostics.Report(exception, "F3T02EndpointReadOnlyLiveTests", notify: false);
            var reason = exception is F3T02WebhookProbe.RejectedException rejection ? rejection.Reason : exception.GetType().Name;
            throw new InvalidOperationException("F3 T02 read-only diagnosis failed (" + reason + ").");
        }
    }
}

/// <summary>測試擁有的 HTTP 協議，借用單案 client，所有訊息與回應只活在本次 await 的堆疊。</summary>
internal static class F3T02WebhookProbe
{
    private const string Channel = "2012804966";
    private const string Site = "https://gs2-test.speechmessage.com.tw";
    private const string Endpoint = Site + "/webhook/" + Channel;
    private const string Line = "https://api.line.me";
    private const string Settings = Line + "/v2/bot/channel/webhook/endpoint";


    /// <summary>固定站及 T02 身分核對後，只讀回端點；不為 404 設定網址，也不呼叫 webhook/test。</summary>
    internal static async Task<EndpointObservation> ReadOnlyEndpointAsync(HttpClient client, string? id, string? token, CancellationToken ct)
    {
        if (id != Channel || string.IsNullOrWhiteSpace(token) || token.Length > 2048)
            throw new RejectedException("handoff");
        using (var ready = await client.GetAsync(Site + "/health/ready", ct))
            RequireOK(ready, "site-ready");

        await RequireGoodShepherdTestTokenAsync(client, Channel, token, ct);
        using var current = await CallAsync(client, HttpMethod.Get, Settings, token, null, ct);
        if (current.StatusCode == HttpStatusCode.NotFound)
            return new(false, false, null);
        RequireOK(current, "read-endpoint");
        using var body = await ReadObjectAsync(current, ct);
        bool? active = TrySingleProperty(body.RootElement, "active", out var value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
        return new(true, HasExactText(body.RootElement, "endpoint", Endpoint), active);
    }

    /// <summary>只回傳狀態布林，不保留遠端網址、本文、標頭或權杖。</summary>
    /// <param name="Exists">LINE 已返回端點配置。</param>
    /// <param name="ExactEndpoint">其網址逐字符合固定 T02。</param>
    /// <param name="Active">唯一可信 active；格式不符、重複欄位或不存在時不作布林判定。</param>
    internal readonly record struct EndpointObservation(bool Exists, bool ExactEndpoint, bool? Active);

    /// <summary>錯身分或就緒失敗時先拒絕。只有已確認 T02 缺網址才送一次 PUT，接著從遠端再讀回才送驗證。</summary>
    internal static async Task VerifyAsync(HttpClient client, string? id, string? token, CancellationToken ct)
    {
        if (id != Channel || string.IsNullOrWhiteSpace(token) || token.Length > 2048)
            throw new RejectedException("handoff");
        using (var ready = await client.GetAsync(Site + "/health/ready", ct))
            RequireOK(ready, "site-ready");

        await RequireGoodShepherdTestTokenAsync(client, Channel, token, ct);

        using var current = await CallAsync(client, HttpMethod.Get, Settings, token, null, ct);
        if (current.StatusCode == HttpStatusCode.NotFound)
        {
            using var set = await CallAsync(client, HttpMethod.Put, Settings, token, JsonContent.Create(new { endpoint = Endpoint }), ct);
            RequireOK(set, "set-endpoint");
            await ReadAfterSetAsync(client, token, ct);
        }
        else
        {
            await RequireEndpointAsync(current, ct);
        }

        // 明示網址能把 LINE 測試限制到本站，即使外部管理員在兩次讀回之間另改了設定。
        using var test = await CallAsync(client, HttpMethod.Post, Line + "/v2/bot/channel/webhook/test", token,
            JsonContent.Create(new { endpoint = Endpoint }), ct);
        RequireOK(test, "test-http");
        using var result = await ReadObjectAsync(test, ct);
        if (!TrySingleProperty(result.RootElement, "success", out var success) || success.ValueKind != JsonValueKind.True)
            throw new RejectedException("test-result");
        using var final = await CallAsync(client, HttpMethod.Get, Settings, token, null, ct);
        await RequireEndpointAsync(final, ct);
    }

    /// <summary>
    /// 從 LINE 核對 T01 或 T02 的實際 token 歸屬，再允許案例使用該 token。
    /// 只接受核定測試 ID。借用 caller 的有界 client，將兩個 HTTP 物件與身分回應在本次 await 內釋放。
    /// </summary>
    internal static async Task RequireGoodShepherdTestTokenAsync(HttpClient client, string channel, string token, CancellationToken ct)
    {
        if (channel is not ("2012804957" or Channel) || string.IsNullOrWhiteSpace(token) || token.Length > 2048)
            throw new RejectedException("handoff");
        using var verify = new HttpRequestMessage(HttpMethod.Post, Line + "/v2/oauth/verify")
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("access_token", token)])
        };
        using var identity = await client.SendAsync(verify, ct);
        RequireOK(identity, "token-verify");
        using var proof = await ReadObjectAsync(identity, ct);
        if (!HasExactText(proof.RootElement, "client_id", channel))
            throw new RejectedException("token-channel");
    }

    /// <summary>LINE 說明新網址可能快取達一分鐘。只等待已確認 PUT 後的 404，錯址或未啟用立即拒絕。</summary>
    private static async Task ReadAfterSetAsync(HttpClient client, string token, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using (var current = await CallAsync(client, HttpMethod.Get, Settings, token, null, ct))
            {
                if (current.StatusCode != HttpStatusCode.NotFound || attempt == 15)
                {
                    await RequireEndpointAsync(current, ct);
                    return;
                }
            }
            await Task.Delay(TimeSpan.FromSeconds(4), ct);
        }
    }

    /// <summary>單案 caller 負責回應；本方法即使傳輸失敗也釋放 request 與已轉移的內容。</summary>
    private static async Task<HttpResponseMessage> CallAsync(HttpClient client, HttpMethod method, string url, string token,
        HttpContent? content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, ct);
    }

    /// <summary>網址必須逐字符合核定 T02，active 必須是真布林；不使用 URI 對等或預設值代替讀回。</summary>
    private static async Task RequireEndpointAsync(HttpResponseMessage response, CancellationToken ct)
    {
        RequireOK(response, "read-endpoint");
        using var body = await ReadObjectAsync(response, ct);
        if (!HasExactText(body.RootElement, "endpoint", Endpoint) ||
            !TrySingleProperty(body.RootElement, "active", out var active) || active.ValueKind != JsonValueKind.True)
            throw new RejectedException("endpoint-state");
    }

    /// <summary>呼叫端是文件 owner。依 HttpClient 的回應緩衝限制讀取，不在異常中附上回應本文。</summary>
    private static async Task<JsonDocument> ReadObjectAsync(HttpResponseMessage response, CancellationToken ct) =>
        JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct), new JsonDocumentOptions { MaxDepth = 8 });

    /// <summary>讀取單一文字欄位並做精確比較，不轉型供應商的其他 JSON 類型。</summary>
    private static bool HasExactText(JsonElement root, string key, string expected) =>
        TrySingleProperty(root, key, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() == expected;

    /// <summary>拒絕重複欄位與缺少欄位，不讓 JSON 最後一值遮蔽第一值。</summary>
    private static bool TrySingleProperty(JsonElement root, string key, out JsonElement value)
    {
        value = default;
        if (root.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in root.EnumerateObject())
        {
            if (!property.NameEquals(key)) continue;
            if (value.ValueKind != JsonValueKind.Undefined) return false;
            value = property.Value;
        }
        return value.ValueKind != JsonValueKind.Undefined;
    }

    /// <summary>僅允許明確 200。診斷只用呼叫端給定的固定階段，不攜帶 HTTP 原因或 header。</summary>
    private static void RequireOK(HttpResponseMessage response, string reason)
    {
        if (response.StatusCode != HttpStatusCode.OK) throw new RejectedException(reason);
    }

    /// <summary>只承載本檔定義的策略拒絕階段，無遠端資料、憑據或 URI。</summary>
    internal sealed class RejectedException(string reason) : InvalidOperationException("F3 T02 webhook probe rejected.")
    {
        /// <summary>固定階段給測試輸出使用，僅由本檔在契約檢查中建立。</summary>
        internal string Reason { get; } = reason;
    }
}
