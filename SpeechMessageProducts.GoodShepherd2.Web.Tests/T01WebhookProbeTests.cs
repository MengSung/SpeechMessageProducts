/*
檔案整體說明
目的與定位：以不連網的合成 HTTP 傳輸保護 F2 T01 及 G1-1 T00 Webhook 實機程式的寫入前提、次序與最後讀回。
主要流程：替身交換固定 JSON 及 HTTP 狀態，記住方法和路徑。證據寫入個別暫存目錄，斷言 PUT 與 test 前已落盤，以及未知結果不能藉由下一次執行重送。
使用邊界與維護：無 User Secrets 或真實請求。各案例擁有無共用狀態的輸入佇列、HttpClient 和測試目錄，Dispose 後以目錄 owner 清理。拒絕訊息與落盤證據均不能含回應中的合成憑證。
*/
using System.Net;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests;

/// <summary>建立每案獨立的替身與證據目錄，驗證身分不符、資料缺漏、競態及未定寫入都能拒絕後續請求。</summary>
public sealed class T01WebhookProbeTests
{
    private const string Channel = "2012804957";
    private const string Token = "synthetic-t01-secret";
    private const string Settings = "/v2/bot/channel/webhook/endpoint";
    private const string Verify = "/v2/oauth/verify";
    private const string WebhookTest = "/v2/bot/channel/webhook/test";
    private const string Ready = "/health/ready";
    private const string GoodIdentity = """{"client_id":"2012804957"}""";
    private const string GoodEndpoint = """{"endpoint":"https://gs2-test.speechmessage.com.tw/webhook/2012804957","active":true}""";
    private const string GoodTest = """{"success":true,"statusCode":200}""";

    /// <summary>核對 T00 只使用音訊科技固定路徑，首次設定、LINE 驗收及最後讀回皆一致。</summary>
    [Fact]
    public async Task SpeechMessageOa_FirstProvision_UsesFixedRoute()
    {
        const string t00 = "2012805090";
        const string endpoint = "https://gs2-test.speechmessage.com.tw/webhook/speechmessage";
        const string active = """{"endpoint":"https://gs2-test.speechmessage.com.tw/webhook/speechmessage","active":true}""";
        await RunAsync(async (root, client, seen) =>
        {
            await T01WebhookProbe.RunSpeechMessageOaAsync(client, t00, Token, root,
                static _ => Task.CompletedTask, CancellationToken.None);
            Assert.Equal(["GET " + Ready, "POST " + Verify, "GET " + Settings,
                "PUT " + Settings, "GET " + Settings, "POST " + WebhookTest, "GET " + Settings], seen);
        }, [(200, "{}"), (200, """{"client_id":"2012805090"}"""), (404, "{}"),
            (200, "{}"), (200, active), (200, GoodTest), (200, active)], endpoint);
    }

    /// <summary>T01 憑證誤用於 T00 時，在任何網路請求之前拒絕。</summary>
    [Fact]
    public async Task SpeechMessageOa_RejectsT01()
    {
        await RunAsync((root, client, seen) =>
        {
            Assert.Throws<InvalidDataException>(() =>
            {
                _ = T01WebhookProbe.RunSpeechMessageOaAsync(client, Channel, Token, root,
                    static _ => Task.CompletedTask, CancellationToken.None);
            });
            Assert.Empty(seen);
            return Task.CompletedTask;
        }, []);
    }

    /// <summary>用錯誤、重複、非字串的 client_id 或錯誤 HTTP 驗證身分拒絕，且只送唯讀權杖核對請求。</summary>
    [Theory]
    [InlineData(200, """{"client_id":"2012804966"}""")]
    [InlineData(200, """{"client_id":"2012804957","client_id":"2012804957"}""")]
    [InlineData(200, """{"client_id":2012804957}""")]
    [InlineData(302, "{}")]
    public async Task IdentityRejected_NeverSendsBearer(int status, string identity)
    {
        await RunAsync(async (root, client, seen) =>
        {
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Probe(client, root));
            Assert.Equal(["GET " + Ready, "POST " + Verify], seen);
            Assert.DoesNotContain(Token, string.Concat(Directory.GetFiles(root).Select(File.ReadAllText)), StringComparison.Ordinal);
        }, [(200, "{}"), (status, identity)]);
    }

    /// <summary>精確且已啟用的既有設定只做測試，開始測試前證據已落盤，供下一次讀回比對。</summary>
    [Fact]
    public async Task AlreadyConfigured_BaselineBeforeTestAndFinalRead()
    {
        await RunAsync(async (root, client, seen) =>
        {
            await Probe(client, root);
            Assert.Equal(["GET " + Ready, "POST " + Verify, "GET " + Settings, "POST " + WebhookTest, "GET " + Settings], seen);
            Assert.Single(Directory.GetFiles(root, "*baseline*"));
            Assert.Single(Directory.GetFiles(root, "*final*"));
        }, [(200, "{}"), (200, GoodIdentity), (200, GoodEndpoint), (200, GoodTest), (200, GoodEndpoint)]);
    }

    /// <summary>缺少設定時只允許一次固定 PUT，且持久意圖需可讀，精確讀回後才可送 webhook/test。</summary>
    [Fact]
    public async Task Unset_PutOnceAfterBaselineAndReadBackBeforeTest()
    {
        await RunAsync(async (root, client, seen) =>
        {
            await Probe(client, root);
            Assert.Equal(["GET " + Ready, "POST " + Verify, "GET " + Settings, "PUT " + Settings,
                "GET " + Settings, "GET " + Settings, "POST " + WebhookTest, "GET " + Settings], seen);
            Assert.True(File.Exists(Path.Combine(root, "provision-intent.json")));
        }, [(200, "{}"), (200, GoodIdentity), (404, "{}"), (200, "{}"), (404, "{}"),
            (200, GoodEndpoint), (200, GoodTest), (200, GoodEndpoint)]);
    }

    /// <summary>注入未知 PUT 及持續未設定回應，確認固定意圖會跨兩次執行阻止第二次寫入。</summary>
    [Fact]
    public async Task UncertainPutAndStillMissing_NextRunCannotPutAgain()
    {
        await RunAsync(async (root, client, seen) =>
        {
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Probe(client, root));
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Probe(client, root));
            Assert.Single(seen, call => call == "PUT " + Settings);
            Assert.DoesNotContain("POST " + WebhookTest, seen);
            Assert.True(File.Exists(Path.Combine(root, "provision-intent.json")));
        }, [(200, "{}"), (200, GoodIdentity), (404, "{}"), (503, "{}"),
            .. Enumerable.Repeat((404, "{}"), 17), (200, "{}"), (200, GoodIdentity), (404, "{}")]);
    }

    /// <summary>錯地址、停用或 JSON 偽旗標一律不覆寫，也不將任意 URL 內的合成機密寫進檔案。</summary>
    [Theory]
    [InlineData("""{"endpoint":"https://gs2-test.speechmessage.com.tw/webhook/2012804957","active":false}""")]
    [InlineData("""{"endpoint":"https://gs2-test.speechmessage.com.tw/webhook/2012804957","active":"true"}""")]
    [InlineData("""{"endpoint":"https://gs2-test.speechmessage.com.tw/webhook/synthetic-t01-secret","active":true}""")]
    public async Task UnexpectedState_NeverWrites(string endpoint)
    {
        await RunAsync(async (root, client, seen) =>
        {
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Probe(client, root));
            Assert.Equal(["GET " + Ready, "POST " + Verify, "GET " + Settings], seen);
            Assert.DoesNotContain(Token, string.Concat(Directory.GetFiles(root).Select(File.ReadAllText)), StringComparison.Ordinal);
        }, [(200, "{}"), (200, GoodIdentity), (200, endpoint)]);
    }

    /// <summary>令外部證據路徑無法接受檔案，確認收到 404 也無法在未落盤時呼叫 PUT。</summary>
    [Fact]
    public async Task EvidenceUnavailable_NeverWrites()
    {
        await RunAsync(async (root, client, seen) =>
        {
            var file = Path.Combine(root, "not-a-directory");
            File.WriteAllText(file, "synthetic");
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Probe(client, file));
            Assert.Equal(["GET " + Ready, "POST " + Verify, "GET " + Settings], seen);
        }, [(200, "{}"), (200, GoodIdentity), (404, "{}")]);
    }

    /// <summary>即使 LINE 已回 success=true，仍拒絕最後一次讀回的狀態漂移並保存其固定證據。</summary>
    [Fact]
    public async Task SuccessfulTestWithDrift_IsRejected()
    {
        await RunAsync(async (root, client, seen) =>
        {
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Probe(client, root));
            Assert.Equal("GET " + Settings, seen[^1]);
            Assert.Single(Directory.GetFiles(root, "*final*"));
        }, [(200, "{}"), (200, GoodIdentity), (200, GoodEndpoint), (200, GoodTest), (404, "{}")]);
    }

    /// <summary>公開健康端點未就緒時，不讀 LINE 身分、不查設定也不發出 Webhook 測試。</summary>
    [Fact]
    public async Task SiteUnready_DoesNotContactLine()
    {
        await RunAsync(async (root, client, seen) =>
        {
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Probe(client, root));
            Assert.Equal(["GET " + Ready], seen);
            Assert.Single(Directory.GetFiles(root, "*site-ready*"));
        }, [(503, "{}")]);
    }

    /// <summary>既有未核銷的初建意圖下，精確且已啟用的遠端端點可讀回，測試不會重新設定。</summary>
    [Fact]
    public async Task PreviousIntent_WithExactReadback_DoesNotPutAgain()
    {
        await RunAsync(async (root, client, seen) =>
        {
            var marker = Path.Combine(root, "provision-intent.json");
            File.WriteAllText(marker, "previous intent");
            await Probe(client, root);
            Assert.DoesNotContain("PUT " + Settings, seen);
            Assert.Equal("previous intent", File.ReadAllText(marker));
        }, [(200, "{}"), (200, GoodIdentity), (200, GoodEndpoint), (200, GoodTest), (200, GoodEndpoint)]);
    }

    /// <summary>HTTP 200 但 webhook/test 回報下游失敗時，記錄限定欄位並拒絕成功，供應商自由文字不會落盤。</summary>
    [Fact]
    public async Task UnsuccessfulTest_PersistsOnlySafeResult()
    {
        const string response = """{"success":false,"statusCode":504,"detail":"synthetic-t01-secret"}""";
        await RunAsync(async (root, client, seen) =>
        {
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Probe(client, root));
            Assert.Equal("POST " + WebhookTest, seen[^1]);
            var result = File.ReadAllText(Assert.Single(Directory.GetFiles(root, "*test-result*")));
            Assert.Contains("504", result, StringComparison.Ordinal);
            Assert.DoesNotContain(Token, result, StringComparison.Ordinal);
        }, [(200, "{}"), (200, GoodIdentity), (200, GoodEndpoint), (200, response)]);
    }

    /// <summary>以立即完成的替身延遲測試有限次輪詢，呼叫者仍負責 HTTP 傳輸及檔案的生命週期。</summary>
    private static Task<string> Probe(HttpClient client, string root) =>
        T01WebhookProbe.RunAsync(client, Channel, Token, root, static _ => Task.CompletedTask, CancellationToken.None);

    /// <summary>每案建立獨占的本機資源，驗證所有預期回應恰好消費後才回收暫存目錄。</summary>
    private static async Task RunAsync(Func<string, HttpClient, List<string>, Task> assertion, (int, string)[] responses,
        string endpoint = "https://gs2-test.speechmessage.com.tw/webhook/2012804957")
    {
        var directory = Directory.CreateTempSubdirectory("f2-t01-offline-");
        try
        {
            List<string> seen = [];
            using var handler = new ScriptedHttp(directory.FullName, new Queue<(int, string)>(responses), seen, endpoint);
            using var client = new HttpClient(handler, disposeHandler: false);
            await assertion(directory.FullName, client, seen);
            Assert.Empty(handler.Remaining);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>合成傳輸只借用本案的清單及目錄，監視驗證或寫入次序，沒有網路或背景活動。</summary>
    private sealed class ScriptedHttp(string root, Queue<(int, string)> responses, List<string> seen, string endpoint) : HttpMessageHandler
    {
        /// <summary>測試 owner 用來確認每個預期回應恰好被本案讀取。</summary>
        internal Queue<(int, string)> Remaining => responses;

        /// <summary>驗證 token 只出現在必要請求，檢查正式寫入前可讀到快照及其雜湊。</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            seen.Add(request.Method + " " + path);
            if (path == Ready || path == Verify)
                Assert.Null(request.Headers.Authorization);
            else
                Assert.Equal(Token, request.Headers.Authorization?.Parameter);
            if (request.Method == HttpMethod.Put || path == WebhookTest)
            {
                Assert.NotEmpty(Directory.GetFiles(root, "*baseline*"));
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                Assert.Contains(endpoint, body, StringComparison.Ordinal);
                if (request.Method == HttpMethod.Put)
                    Assert.Contains("baselineSha256", File.ReadAllText(Path.Combine(root, "provision-intent.json")), StringComparison.Ordinal);
            }
            var (status, response) = responses.Dequeue();
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(response) };
        }
    }
}
