/*
檔案整體說明
目的與定位：F2 T01 與 G1-1 音訊科技 T00 的實機 Webhook 協議。呼叫端持有 D365／LINE 資源鎖，並提供有界、禁止轉址與 Cookie 的 HttpClient。
主要流程：先確認固定測試站就緒及 LINE 權杖的實際 Channel。讀回端點，保存並驗證寫前證據。既有設定僅接受精確網址且已啟用；未設定時至多建立一次固定網址，保留跨程序意圖避免未知結果被重送。測試成功後再次讀回。
使用邊界與維護：只存取固定官方 API 與固定測試站。T01 固定原數字路徑，T00 固定音訊科技路徑，頻道 ID 只由核定測試交接取得，不接受路徑或頻道後備。HTTP、憑證及檔案只在本次有界操作內持有。證據只記白名單狀態、核定 ID 與欄位路徑。未知結果只讀回，並保留固定意圖供核銷。離線替身驗證拒絕、順序、持久意圖與讀回。
*/
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests;

/// <summary>固定測試窗內的 T01 協議與證據守門。只借用傳輸，請求、回應和檔案各在其操作內釋放。</summary>
internal static class T01WebhookProbe
{
    private const string Channel = "2012804957";
    private const string Site = "https://gs2-test.speechmessage.com.tw";
    private const string Endpoint = Site + "/webhook/" + Channel;
    private const string Line = "https://api.line.me";
    private const string Verify = Line + "/v2/oauth/verify";
    private const string Settings = Line + "/v2/bot/channel/webhook/endpoint";
    private const string WebhookTest = Line + "/v2/bot/channel/webhook/test";

    /// <summary>
    /// 核對 T01 身分、持久化 Webhook 寫前狀態、送一次固定測試並再次核對設定。
    /// 一次只處理 T01；遇到不符的既有設定或無法保存證據一律停止。初建網址是受核定的持久設定，未知結果不得重送。
    /// </summary>
    internal static Task<string> RunAsync(HttpClient client, string? id, string? token, string root,
        Func<CancellationToken, Task> wait, CancellationToken ct) =>
        RunVerifiedChannelAsync(client, id == Channel ? Channel : null, Endpoint, token, root, wait, ct);

    /// <summary>使用核定的 T00 測試交接 ID，只能操作音訊科技固定路徑。</summary>
    internal static Task<string> RunSpeechMessageOaAsync(HttpClient client, string? id, string? token, string root,
        Func<CancellationToken, Task> wait, CancellationToken ct)
    {
        if (id == Channel || id is not { Length: >= 1 and <= 20 } || id[0] == '0' || !id.All(char.IsAsciiDigit))
            throw new InvalidDataException("G1-1 T00 test channel handoff is invalid.");
        return RunVerifiedChannelAsync(client, id, Site + "/webhook/speechmessage", token, root, wait, ct);
    }

    /// <summary>依已限制的固定路徑核對 LINE 權杖與設定。證據目錄須由各工作包分開提供。</summary>
    private static async Task<string> RunVerifiedChannelAsync(HttpClient client, string? channel, string endpoint,
        string? token, string root, Func<CancellationToken, Task> wait, CancellationToken ct)
    {
        var run = Guid.NewGuid().ToString("N");
        var stage = "handoff";
        try
        {
            if (channel is null || string.IsNullOrWhiteSpace(token) || token.Length > 2048)
                throw new InvalidDataException();

            stage = "site-ready";
            using (var ready = await client.GetAsync(Site + "/health/ready", ct))
                RequireOK(root, run, stage, channel, "/health/ready", ready);

            stage = "token-channel";
            using (var form = new FormUrlEncodedContent([new KeyValuePair<string, string>("access_token", token)]))
            using (var identity = await client.PostAsync(Verify, form, ct))
            {
                RequireOK(root, run, stage, channel, "/v2/oauth/verify", identity);
                using var document = await ReadJsonAsync(identity, ct);
                var clientId = ReadSingle(document.RootElement, "client_id");
                if (clientId.ValueKind != JsonValueKind.String || !clientId.ValueEquals(channel))
                {
                    Save(root, run + "-identity", new { channelId = channel, path = "$.client_id", matches = false });
                    throw new InvalidDataException();
                }
            }

            stage = "baseline";
            var baseline = await ReadEndpointAsync(client, token, endpoint, ct);
            var baselineHash = SaveEndpoint(root, run + "-baseline", channel, baseline);
            if (baseline.IsMissing)
            {
                stage = "provision-intent";
                // 固定命名跨程序生效。部分寫入、傳輸逾時或讀回不明時，保留原始意圖，禁止再次 PUT。
                Save(root, "provision-intent", new { channelId = channel, endpoint, run, baselineSha256 = baselineHash });

                stage = "provision-readback";
                var setStatus = await SetEndpointOnceAsync(client, token, endpoint, ct);
                Save(root, run + "-provision-response", new { channelId = channel, endpoint, httpStatus = setStatus });
                if (setStatus is not (null or 200 or >= 500))
                    throw new InvalidDataException();

                var afterSet = await WaitForConfiguredEndpointAsync(client, token, endpoint, wait, ct);
                SaveEndpoint(root, run + "-provision-readback", channel, afterSet);
                afterSet.RequireActive(endpoint);
            }
            else
            {
                baseline.RequireActive(endpoint);
            }

            stage = "test";
            Save(root, run + "-test-intent", new { channelId = channel, endpoint, baselineSha256 = baselineHash });
            using (var test = await CallAsync(client, HttpMethod.Post, WebhookTest, token, JsonContent.Create(new { endpoint }), ct))
            {
                RequireOK(root, run, stage, channel, "/v2/bot/channel/webhook/test", test);
                using var document = await ReadJsonAsync(test, ct);
                var success = ReadSingle(document.RootElement, "success").ValueKind == JsonValueKind.True;
                var status = ReadSingle(document.RootElement, "statusCode");
                int? downstreamStatus = status.ValueKind == JsonValueKind.Number && status.TryGetInt32(out var code) ? code : null;
                Save(root, run + "-test-result", new { channelId = channel, endpoint, success, downstreamStatus });
                if (!success || downstreamStatus != 200)
                    throw new InvalidDataException();
            }

            stage = "final";
            var final = await ReadEndpointAsync(client, token, endpoint, ct);
            var finalHash = SaveEndpoint(root, run + "-final", channel, final);
            final.RequireActive(endpoint);
            return finalHash;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or
            HttpRequestException or JsonException or OperationCanceledException or FormatException)
        {
            // 只落盤白名單階段及型別；第三方例外訊息可能帶入未受信任的回應或本機路徑。
            try
            {
                Save(root, run + "-failure", new { channelId = channel, stage, failure = exception.GetType().Name });
            }
            catch (Exception evidenceError) when (evidenceError is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException("LINE webhook evidence unavailable at " + stage + ".");
            }
            throw new InvalidOperationException("LINE webhook rejected at " + stage + ".");
        }
    }

    /// <summary>從真實讀回擷取 endpoint／active。保存批准網址、欄位型別與旗標；其他網址只記指紋，避免其路徑含機密。</summary>
    private static async Task<EndpointReading> ReadEndpointAsync(HttpClient client, string token, string expectedEndpoint, CancellationToken ct)
    {
        using var response = await CallAsync(client, HttpMethod.Get, Settings, token, null, ct);
        var status = (int)response.StatusCode;
        if (response.StatusCode != HttpStatusCode.OK)
            return new(status, null, "unavailable", null, "unavailable", null);

        using var document = await ReadJsonAsync(response, ct);
        var endpoint = ReadSingle(document.RootElement, "endpoint");
        var active = ReadSingle(document.RootElement, "active");
        var address = endpoint.ValueKind == JsonValueKind.String ? endpoint.GetString() : null;
        string? approvedEndpoint = address == expectedEndpoint ? expectedEndpoint : null;
        var unexpectedHash = address is not null && approvedEndpoint is null
            ? Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(address)))
            : null;
        bool? enabled = active.ValueKind is JsonValueKind.True or JsonValueKind.False ? active.GetBoolean() : null;
        return new(status, approvedEndpoint, endpoint.ValueKind.ToString(), enabled, active.ValueKind.ToString(), unexpectedHash);
    }

    /// <summary>只嘗試一次固定 PUT。連線失敗或單一請求逾時改為唯讀核銷，取消整輪時立即退出且保留意圖。</summary>
    private static async Task<int?> SetEndpointOnceAsync(HttpClient client, string token, string endpoint, CancellationToken ct)
    {
        try
        {
            using var response = await CallAsync(client, HttpMethod.Put, Settings, token, JsonContent.Create(new { endpoint }), ct);
            return (int)response.StatusCode;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>LINE 的快取可延遲一分鐘。只允許 404 繼續等候，任何可見的其他狀態直接交回比對，總計最多 17 次 GET。</summary>
    private static async Task<EndpointReading> WaitForConfiguredEndpointAsync(HttpClient client, string token, string endpoint,
        Func<CancellationToken, Task> wait, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            var reading = await ReadEndpointAsync(client, token, endpoint, ct);
            if (!reading.IsMissing || attempt == 16)
                return reading;
            await wait(ct);
        }
    }

    /// <summary>Bearer 屬於單一已驗證的請求。呼叫端接手回應並釋放，request 與內容在送出成功或失敗時均關閉。</summary>
    private static async Task<HttpResponseMessage> CallAsync(HttpClient client, HttpMethod method, string uri, string token,
        HttpContent? content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, uri) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, ct);
    }

    /// <summary>由有界的 HttpClient 緩衝。解析結果的所有權交給呼叫端，原始本文永遠不寫入證據。</summary>
    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct) =>
        JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));

    /// <summary>只接受單一完全同名屬性。缺少、重複或根形狀錯誤即回傳未定義欄位，避免用最後一筆蓋過衝突。</summary>
    private static JsonElement ReadSingle(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return default;
        JsonElement value = default;
        foreach (var property in root.EnumerateObject())
        {
            if (!property.NameEquals(name))
                continue;
            if (value.ValueKind != JsonValueKind.Undefined)
                return default;
            value = property.Value;
        }
        return value;
    }

    /// <summary>非 200 狀態先記固定節點和狀態碼，再由呼叫端關閉回應及中止。</summary>
    private static void RequireOK(string root, string run, string stage, string channel, string path, HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.OK)
            return;
        Save(root, run + "-" + stage, new { channelId = channel, path, httpStatus = (int)response.StatusCode });
        throw new InvalidDataException();
    }

    /// <summary>白名單化此次 LINE 端點讀回。固定通道和節點可定位失敗，原始內容與其他網址不落盤。</summary>
    private static string SaveEndpoint(string root, string name, string channel, EndpointReading reading) =>
        Save(root, name, new
        {
            channelId = channel,
            path = "/v2/bot/channel/webhook/endpoint",
            endpointField = "$.endpoint",
            activeField = "$.active",
            reading.HttpStatus,
            reading.ConfiguredEndpoint,
            reading.EndpointKind,
            reading.Active,
            reading.ActiveKind,
            reading.UnapprovedEndpointSha256
        });

    /// <summary>寫入一次並同步 flush，原 handle 讀回逐位元組相等後才交付 SHA-256。拒絕連結及既有檔；失敗證據原地保留。</summary>
    private static string Save<T>(string root, string name, T value)
    {
        RequireOrdinaryPath(root);
        Directory.CreateDirectory(root);
        RequireOrdinaryPath(root);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        using var file = new FileStream(Path.Combine(root, name + ".json"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        file.Write(bytes);
        file.Flush(flushToDisk: true);
        file.Position = 0;
        var readback = new byte[bytes.Length];
        file.ReadExactly(readback);
        if (file.Length != bytes.Length || !readback.AsSpan().SequenceEqual(bytes))
            throw new IOException("F2 T01 evidence readback differs.");
        return Convert.ToHexString(SHA256.HashData(readback));
    }

    /// <summary>檢查已存在的路徑與每層目錄。缺項由 caller 以 FileMode 或 CreateDirectory 處理，連結立即拒絕。</summary>
    internal static void RequireOrdinaryPath(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("F2 T01 path contains a reparse point.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    /// <summary>僅含核定 Channel 資料及讀回旗標的單次證據，會留下錯誤屬性的路徑與型別，沒有憑證或使用者資料。</summary>
    private sealed record EndpointReading(int HttpStatus, string? ConfiguredEndpoint, string EndpointKind,
        bool? Active, string ActiveKind, string? UnapprovedEndpointSha256)
    {
        /// <summary>唯一允許進入初次設定分支的官方未設定狀態。</summary>
        public bool IsMissing => HttpStatus == 404;

        /// <summary>只允許精確核定網址及 LINE 回傳的真布林啟用狀態。</summary>
        public void RequireActive(string endpoint)
        {
            if (HttpStatus != 200 || ConfiguredEndpoint != endpoint || Active != true)
                throw new InvalidDataException();
        }
    }
}
