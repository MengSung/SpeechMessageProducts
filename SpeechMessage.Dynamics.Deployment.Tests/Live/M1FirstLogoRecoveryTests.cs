/*
檔案整體說明
目的與定位：驗證 M1 第一張 Logo 啟動前中斷的回復只接納原回合的精確階段。
主要功能與流程：測試借用純檔名及合成基線，注入後續發送、不同租戶或跨回合證據，以及超出四租戶建立的資料差異。
使用邊界與維護：合成輸入全在單次記憶體，不連線、不建立檔案、不保留秘密。決定性斷言要求所有意外變動都先於刪除被拒絕。
*/
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護原回合精確階段與寫入增量的回復契約。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1FirstLogoRecoveryTests
{
    /// <summary>固定四個合成租戶代碼，測試檔名由獨立的輸入資料產生。</summary>
    private static readonly string[] Codes = ["c001", "c002", "b001", "b002"];

    /// <summary>只有所有四筆 F12 確認和第一張 Logo 意圖，不含任何後續資料，才進入後續唯讀查證。</summary>
    [Theory]
    [InlineData("original", true)]
    [InlineData("missing", false)]
    [InlineData("duplicate", false)]
    [InlineData("later", false)]
    [InlineData("second-logo", false)]
    public void OriginalPhaseMustBeExact(string fault, bool allowed)
    {
        var root = Path.GetTempPath();
        var run = Guid.NewGuid();
        string[] names = [$"{run:N}.machine-intent.json", $"{run:N}.baseline-before.json", $"{run:N}.f12-cleanup-binding.json",
            .. Codes.SelectMany(code => new[]
            {
                $"{run:N}.f12-create-submission-{code}.json", $"{run:N}.f12-cleanup-binding-{code}.json"
            }), $"{run:N}-c001.logo-intent.json"];
        var candidates = fault switch
        {
            "missing" => names.Skip(1),
            "duplicate" => names.Append(names[0]),
            "later" => names.Append($"{run:N}.machine-push-intent.json"),
            "second-logo" => names.Append($"{run:N}-c002.logo-intent.json"),
            _ => names.AsEnumerable()
        };
        if (allowed) M1FirstLogoRecovery.RequirePhase(root, run, candidates);
        else Assert.Throws<InvalidDataException>(() => M1FirstLogoRecovery.RequirePhase(root, run, candidates));
    }

    /// <summary>只允許兩租戶和原聯絡人、名額與申請的精確增量，發送、審核、宮格或其他資料差異拒絕。</summary>
    [Theory]
    [InlineData("exact", true)]
    [InlineData("send", false)]
    [InlineData("approvals", false)]
    [InlineData("menu", false)]
    [InlineData("contact", false)]
    public void RemoteCountsMustMatchOnlyFourCreatedTenants(string fault, bool allowed)
    {
        var first = new M1CleanupBaseline("goodshepherd20", Guid.NewGuid(), "2012804957", 9, 3, 18, 5, 6, 8, 0, 0);
        var second = new M1CleanupBaseline("construction", Guid.NewGuid(), "1578694838", 5, 1, 15, 2, 0, 0, 0, 0);
        var firstAfter = first with { Accounts = 11, Contacts = 4, AvailableSlots = 16, SlotRequests = 7 };
        var secondAfter = second with { Accounts = 7, Contacts = 3, AvailableSlots = 13, SlotRequests = 4 };
        switch (fault)
        {
            case "send": firstAfter = firstAfter with { Sends = 7 }; break;
            case "approvals": firstAfter = firstAfter with { Approvals = 9 }; break;
            case "menu": secondAfter = secondAfter with { Menus = 1 }; break;
            case "contact": secondAfter = secondAfter with { Contacts = 4 }; break;
        }
        void Check() => M1FirstLogoRecovery.RequireCreationDelta(first, second, firstAfter, secondAfter);
        if (allowed) Check();
        else Assert.Throws<InvalidDataException>(Check);
    }
}
