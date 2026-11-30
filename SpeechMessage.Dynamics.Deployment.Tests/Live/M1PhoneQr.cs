/*
檔案整體說明
目的與定位：把 M1 同輪 T01 加好友、F12 私密邀請與 whoami 隔離探測交付為本機 QR。
主要功能與流程：只接已核定的 app/Login 配對、T01 BotInfo、F12 邀請及原 c002 正式鍵。前兩張沿用既有 F12 產生器，whoami 固定指向測試站及本輪 c002，不能拿探測目的地當授權。
使用邊界與維護：真實呼叫只在目前 Windows 使用者的 .speechmessage/3p-phone 下建立新的回合目錄，不從環境或人員回覆接受輸出根。圖像和暫存檔有唯一 owner，寫入後原子移動。回合結束只清該輪已知檔名及空目錄，未知檔保留；檔案內容不進證據或日誌，離線案例使用合成 app 及 token。
*/
using System;
using System.IO;
using System.Linq;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using ZXing;
using ZXing.QrCode;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>單一手機回合的私有 QR owner，不接受由遠端指定的路徑或寫入目標。</summary>
internal sealed class M1PhoneQr : IDisposable
{
    private readonly string root;

    /// <summary>只保存核定且新建的本輪目錄，沒有邀請憑據或圖像緩衝。</summary>
    private M1PhoneQr(string root) => this.root = root;

    /// <summary>絕對私有目錄的唯一路徑；公開的是所在位置，不讀回或記錄圖像內容。</summary>
    internal string Root => root;

    /// <summary>既有回合不得覆寫，只在核定使用者的交付目錄開新子目錄。</summary>
    internal static M1PhoneQr Create(Guid run)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (run == Guid.Empty || !Path.IsPathFullyQualified(profile)) throw Rejected();
        var path = Path.Combine(profile, ".speechmessage", "3p-phone", "m1-" + run.ToString("N"));
        M1PhonePrivateDirectory.Create(path);
        return new M1PhoneQr(path);
    }

    /// <summary>在原作用域寫入 T01 加好友與 c002 會員邀請的兩張圖，只交付到本機，不回傳網址。</summary>
    internal void WriteInvite(Destinations destinations)
    {
        M1PhonePrivateDirectory.RequireCurrentOwner(root);
        _ = TestTenantInviteQr.Write(root, "c002", destinations.Invite, destinations.Friend);
    }

    /// <summary>只以本輪 c002 的正式鍵製作 whoami 圖，不借短期邀請，也不使用外部 QR 服務。</summary>
    internal void WriteWhoAmI(Guid c002)
    {
        M1PhonePrivateDirectory.RequireCurrentOwner(root);
        var path = Path.Combine(root, "whoami-c002.png");
        SchemaDeploymentCli.EnsureNoLinks(path);
        var temp = Path.Combine(root, "whoami-c002.pending");
        SchemaDeploymentCli.EnsureNoLinks(temp);
        using var image = new Image<Rgba32>(512, 512);
        var matrix = new QRCodeWriter().encode(WhoAmI(c002), BarcodeFormat.QR_CODE, 512, 512);
        image.ProcessPixelRows(access =>
        {
            for (var y = 0; y < access.Height; y++)
            {
                var span = access.GetRowSpan(y);
                for (var x = 0; x < span.Length; x++)
                    span[x] = matrix[x, y] ? new Rgba32(0, 0, 0) : new Rgba32(255, 255, 255);
            }
        });
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            image.SaveAsPng(stream);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path);
    }

    /// <summary>以來自核定來源的 QR 資料組出封閉網址，錯誤不回顯任何邀請字段。</summary>
    internal static Destinations BuildDestinations(string app, string login, string basic, TestInviteResult invite, Guid c002)
    {
        if (login.Length != 10 || !login.All(char.IsAsciiDigit) || app.Length is < 12 or > 106 ||
            !app.StartsWith(login + "-", StringComparison.Ordinal) || !app.All(IsUrlCode) ||
            basic.Length is < 2 or > 64 || basic[0] != '@' ||
            basic.Skip(1).Any(value => !IsUrlCode(value) && value != '.') ||
            invite.InviteId == Guid.Empty || invite.ChannelKey != "2012804957" ||
            invite.Token.Length != 43 || !invite.Token.All(IsUrlCode)) throw Rejected();
        return new("https://liff.line.me/" + app + "?liff.state=enroll#token=" + invite.Token,
            "https://line.me/R/ti/p/" + Uri.EscapeDataString(basic), WhoAmI(c002));
    }

    /// <summary>固定公開測試站 URL；正式探測鍵只在此回合，從不替代伺服器的租戶身分。</summary>
    private static string WhoAmI(Guid id) =>
        id != Guid.Empty ? "https://gs2-test.speechmessage.com.tw/liff/whoami.html?probe=" + id.ToString("D") : throw Rejected();

    /// <summary>URL 安全的 ASCII 白名單，排除斜線、百分號及路由控制字元。</summary>
    private static bool IsUrlCode(char value) => char.IsAsciiLetterOrDigit(value) || value is '-' or '_';

    /// <summary>所有借用及操作完成後由唯一 owner 呼叫，只移除本輪固定的交付檔及空目錄。</summary>
    public void Dispose()
    {
        if (!M1MachineGate.EvidenceDirectoryExists(root)) return;
        M1PhonePrivateDirectory.RequireCurrentOwner(root);
        foreach (var name in new[] { "friend-c002.png", "invite-c002.png", "whoami-c002.png", "whoami-c002.pending" })
        {
            var path = Path.Combine(root, name);
            if (M1TenantCleanupBinding.Exists(path)) File.Delete(path);
        }
        Directory.Delete(root);
    }

    /// <summary>固定拒絕分類，不回顯秘密或動態網址。</summary>
    private static InvalidDataException Rejected() => new("M1 phone QR destinations were refused.");

    /// <summary>邀請網址帶私密資料；預設格式化不提供未遮罩內容。</summary>
    internal sealed record Destinations(string Invite, string Friend, string WhoAmI)
    {
        /// <summary>即使誤由一般格式化呼叫，也不回顯邀請網址。</summary>
        public override string ToString() => "M1PhoneQr.Destinations { values = [REDACTED] }";
    }
}
