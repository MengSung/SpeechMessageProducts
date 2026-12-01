/*
檔案整體說明
目的與定位：M1 續跑只採認 18:06 核定的舊輪手機第 1、2 步與清理收據，不複製手機回覆，不借用舊租戶身分。
主要功能與流程：對原固定證據逐檔驗 SHA-256，新輪原子保存跨輪引用；第 3 步要求可信本機 IIS 投影與新回合、挑戰及乙教會正式鍵一致才允許第 4 步。
使用邊界與維護：只讀固定受保護的本機證據檔，拒絕連結、未知 JSON 欄或超限；讀者及暫時資料由呼叫擁有並立即關閉，無網路、秘密、共用狀態或背景工作。
*/
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>接受且僅接受核定舊輪，以及新輪自己產生的探測證明；不替代 LINE 驗證或資料層授權。</summary>
internal static class M1PhoneContinuation
{
    /// <summary>只有固定步驟編號，不對外暴露可變陣列，僅供 JSON 寫入本輪引用。</summary>
    private static readonly int[] AdoptedSteps = [1, 2];

    /// <summary>初次使用後唯讀的純序列化設定，不保存任何回合、身分或資料。</summary>
    private static readonly JsonSerializerOptions StrictProbe = new(SchemaFiles.Json)
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    /// <summary>舊輪證據位於同一固定歷史根；完整且連結安全才寫入跨輪索引，從不產生第 1 或 2 步人員回覆。</summary>
    internal static void RecordAdoption(string root, Guid run, Guid machine)
    {
        const string old = "fec68bddcb5b4b928c41d7e0cb78c4ac";
        const string summary = "step-02-server-verification-and-followup.json";
        const string cleanup = "step-03-interrupted-window-cleanup-reconciled.json";
        const string enroll = "01-enroll.response.json";
        const string church = "02-church-display.response.json";
        string[] names = [enroll, church, summary, cleanup];
        string[] digests =
        [
            "B824829EF15AA2CC95B8AF7860AF89A3447D54AB595655F1EA99E1CED539FC53",
            "27A0723DF8F83317A5B81B8698375C5E22012A4CD23BF9EEFC5C6F8BD5F22F27",
            "6CACFE78D0E9988D73861B274051D130A02BF0B2B61D1133F8C155D77491ABB4",
            "1036A5116B445F0F2B08F5600FD59D18B070EE32D530C19C580A1B122A23DD0F"
        ];
        var prior = Guid.ParseExact(old, "N");
        if (run == Guid.Empty || machine == Guid.Empty || run == prior || run == machine || prior == machine ||
            Path.GetFileName(root) != run.ToString("N") || Path.GetDirectoryName(root) is not { } history)
            throw Rejected();
        var source = Path.Combine(history, old);
        M1PhoneGate.RequirePhoneRestored(source, prior, requireAccepted: false);
        for (var i = 0; i < names.Length; i++)
        {
            using var file = Open(Path.Combine(source, names[i]), 16384);
            if (Convert.ToHexString(SHA256.HashData(file)) != digests[i]) throw Rejected();
        }

        _ = SchemaFiles.WriteNew(root, "phone-continuation-adoption.json", new
        {
            Run = run, MachineRun = machine, AdoptedRun = prior, AdoptedSteps = AdoptedSteps,
            EnrollSha256 = digests[0], ChurchSha256 = digests[1],
            ServerSha256 = digests[2], CleanupSha256 = digests[3],
            DeployedSiteCommit = "33acfb03b6ee85d613953b4d82f73f1987e71c88"
        });
    }

    /// <summary>探測目標及挑戰由本輪產生；與 IIS 投影未一致或沒有實際 403 時，不送審核。</summary>
    internal static void RequireProbe(string root, M1PhoneHandoff.Offer offer, Guid tenant)
    {
        using var stream = Open(Path.Combine(root, "03-whoami-server.json"), 1024);
        using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 2, AllowDuplicateProperties = false });

        var proof = json.RootElement.Deserialize<ProbeProof>(StrictProbe);
        if (offer.Stage != "whoami-isolation" || offer.Run == Guid.Empty || tenant == Guid.Empty ||
            offer.Challenge == Guid.Empty || proof is null || proof.Run != offer.Run || proof.Challenge != offer.Challenge ||
            proof.Tenant != tenant || proof.WhoAmI200 < 1 || proof.ExactProbe403 != 1 || !proof.OrderVerified)
            throw Rejected();
    }

    /// <summary>固定收據小檔只由呼叫擁有，安全核對或任何錯誤後確定關閉。</summary>
    private static FileStream Open(string path, long maximum)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 0 && stream.Length <= maximum) return stream;
        stream.Dispose();
        throw Rejected();
    }

    /// <summary>僅保留新輪的隔離摘要、探測目的地、回覆挑戰；不保留 IIS 查詢、IP 或身分。</summary>
    private sealed record ProbeProof(Guid Run, Guid Challenge, Guid Tenant, int WhoAmI200, int ExactProbe403, bool OrderVerified);

    /// <summary>固定拒絕訊息，不暴露任何檔案內容。</summary>
    private static InvalidDataException Rejected() => new("M1 continuation evidence did not match the approved scope.");
}
