/*
檔案整體說明
目的與定位：M1 的單回合本機人員回覆交接，不直接接觸對話或任何手機資料。
主要功能與流程：發布精確步驟與當次挑戰後，只等待同一路徑的原子回覆。回合、步驟、挑戰與通過旗標全部由嚴格 JSON 驗證。提前、錯輪、重複或取消都不允許進下一步。
使用邊界與維護：呼叫端提供本機受保護的既存回合目錄，僅可信操作者在收到人員實際回覆後擁有寫入權；挑戰不是遠端認證。路徑不接受連結。單步的計時器、期限、讀者於作業排空後釋放、不建立背景工作。不保存邀請、會友或自由文字。
*/
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>單輪受信本機端點，用不可覆寫的收據交換純值。</summary>
internal sealed class M1PhoneHandoff
{
    /// <summary>缺欄或額外欄位均拒絕，避免預設布林值充當人員明確回覆。</summary>
    private static readonly JsonSerializerOptions StrictJson = new(SchemaFiles.Json)
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly string root;
    private readonly Guid run;
    // 續跑由具名入口核定六十分鐘的總手機 token；一般輪保留每步八分鐘。
    private readonly bool continuation;

    /// <summary>只借用核定且已存在的本機絕對目錄，不在任意路徑建立資料。</summary>
    internal M1PhoneHandoff(string root, Guid run, bool continuation = false)
    {
        if (!Path.IsPathFullyQualified(root) || run == Guid.Empty || !M1MachineGate.EvidenceDirectoryExists(root))
            throw Rejected();
        this.root = root;
        this.run = run;
        this.continuation = continuation;
    }

    /// <summary>在該步伺服器作業完成後才公開純值挑戰；一般輪單步最多八分鐘；續跑輪只採外層六十分鐘總期限，並拒絕發布步驟 1、2。</summary>
    internal async Task<bool> WaitAsync(M1PhoneWorkflow.Stage stage, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var (number, name) = GetStage(stage);
        if (continuation && stage is M1PhoneWorkflow.Stage.Enroll or M1PhoneWorkflow.Stage.ChurchDisplay) throw Rejected();
        var ready = $"{number}-{name}.ready.json";
        var response = $"{number}-{name}.response.json";
        if (M1TenantCleanupBinding.Exists(Path.Combine(root, ready)) ||
            M1TenantCleanupBinding.Exists(Path.Combine(root, response))) throw Rejected();
        var offer = new Offer(run, name, Guid.NewGuid());
        _ = SchemaFiles.WriteNew(root, ready, offer);
        using var stepDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!continuation) stepDeadline.CancelAfter(TimeSpan.FromMinutes(8));
        using var poll = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (true)
        {
            stepDeadline.Token.ThrowIfCancellationRequested();
            if (M1TenantCleanupBinding.Exists(Path.Combine(root, response)))
            {
                var accepted = Read<Response>(response);
                stepDeadline.Token.ThrowIfCancellationRequested();
                if (accepted.Run != offer.Run || accepted.Stage != offer.Stage || accepted.Challenge != offer.Challenge) throw Rejected();
                return accepted.Passed;
            }
            if (!await poll.WaitForNextTickAsync(stepDeadline.Token).ConfigureAwait(false)) throw Rejected();
        }
    }

    /// <summary>讓本機交接讀者核對剛發布的精確步驟，不解讀圖檔或手機內容。</summary>
    internal Offer ReadOffer(M1PhoneWorkflow.Stage stage)
    {
        var (number, name) = GetStage(stage);
        var offer = Read<Offer>($"{number}-{name}.ready.json");
        if (offer.Run != run || offer.Stage != name || offer.Challenge == Guid.Empty) throw Rejected();
        return offer;
    }

    /// <summary>只允許一個小檔讀者；不能接受被替換為連結、檔案不符或不完整 JSON。</summary>
    private T Read<T>(string name) where T : class
    {
        var path = Path.Combine(root, name);
        if (!M1TenantCleanupBinding.Exists(path)) throw Rejected();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 1024) throw Rejected();
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 2, AllowDuplicateProperties = false });
            return json.RootElement.Deserialize<T>(StrictJson) ?? throw Rejected();
        }
        catch (JsonException) { throw Rejected(); }
    }

    /// <summary>固定輸出順序與名稱，不從操作者輸入選取檔案或下一階段。</summary>
    private static (string Number, string Name) GetStage(M1PhoneWorkflow.Stage stage) => stage switch
    {
        M1PhoneWorkflow.Stage.Enroll => ("01", "enroll"),
        M1PhoneWorkflow.Stage.ChurchDisplay => ("02", "church-display"),
        M1PhoneWorkflow.Stage.WhoAmIIsolation => ("03", "whoami-isolation"),
        M1PhoneWorkflow.Stage.FirstApproval => ("04", "first-approval"),
        M1PhoneWorkflow.Stage.SecondApproval => ("05", "second-approval"),
        M1PhoneWorkflow.Stage.ButlerDisplay => ("06", "butler-display"),
        _ => throw Rejected()
    };

    /// <summary>固定安全錯誤，不回顯檔案本文或狀態。</summary>
    private static InvalidDataException Rejected() => new("M1 phone handoff did not match the offered operation.");

    /// <summary>不可覆寫的等待收據，僅報本輪純值，沒有電話、邀請或登入資料。</summary>
    internal sealed record Offer(Guid Run, string Stage, Guid Challenge);

    /// <summary>可信操作者從實際人員回覆產生的最小結果，無法自動當成伺服器證據。</summary>
    internal sealed record Response(Guid Run, string Stage, Guid Challenge, bool Passed);
}
