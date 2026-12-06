/*
 * 檔案整體說明
 * 目的與定位：CX-036 第二版 F12 確認回執的線 A 離線消費契約。
 * 主要功能與流程：以線 C 2a2b1551e 的合成 OrganizationResponse 欄位為輸入，
 * 精確核對版本、範圍、原操作、推進一個保留世代、原 Lookup、測試旗標與 D365 UTC。
 * 使用邊界與維護：這是合成取證，不註冊或啟用 F12 Host、不呼叫實際資料端。測試在單一案例
 * 持有 ParameterCollection，包含的 GUID 和版本為合成值，無跨案例快取、連線、worker 或計時器。
 */
using Microsoft.Xrm.Sdk;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>同一已確認原案的傳輸回執才可供日後接入。正式生效須另驗權威交易。</summary>
public sealed class F12WireConfirmationContractTests
{
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid Round = Guid.Parse("b7cd322a-82bc-413e-870e-b8d8c01c74b6");
    private static readonly Guid Application = Guid.Parse("a7cd322a-82bc-413e-870e-b8d8c01c74b6");
    private static readonly Guid Reservation = Guid.Parse("c7cd322a-82bc-413e-870e-b8d8c01c74b6");
    private static readonly Guid Operation = Guid.Parse("d7cd322a-82bc-413e-870e-b8d8c01c74b6");
    private static readonly Guid Account = Guid.Parse("e7cd322a-82bc-413e-870e-b8d8c01c74b6");
    private static readonly Guid Confirmation = Guid.Parse("f7cd322a-82bc-413e-870e-b8d8c01c74b6");
    private static readonly DateTime AuthorityUtc = new(2026, 12, 6, 11, 0, 0, DateTimeKind.Utc);

    /// <summary>原回覆遺失以同案同鍵重播，兩份獨立回執應核對成同確認識別。</summary>
    [Fact]
    public void Cx036_ReplayedConfirmationMatchesOriginalResult()
    {
        Assert.Equal(Confirmation, ReadConfirmation(Fixture()));
        Assert.Equal(Confirmation, ReadConfirmation(Fixture()));
    }

    /// <summary>隨案例篡改形狀、已驗原案、時間或世代，線 A 離線消費拒絕整筆回執。</summary>
    [Theory]
    [InlineData("version")]
    [InlineData("missing-version")]
    [InlineData("native-guid")]
    [InlineData("large-guid")]
    [InlineData("binding")]
    [InlineData("old-generation")]
    [InlineData("foreign-operation")]
    [InlineData("foreign-round")]
    [InlineData("foreign-tenant")]
    [InlineData("wrong-account")]
    [InlineData("expired")]
    [InlineData("local-time")]
    [InlineData("test-flag")]
    [InlineData("extra-state")]
    [InlineData("extra-expiry")]
    public void Cx036_MalformedOrUnrelatedConfirmationMustNotBeUsed(string fault)
    {
        var fields = Fixture();
        switch (fault)
        {
            case "version": fields["WireVersion"] = 2; break;
            case "missing-version": fields.Remove("WireVersion"); break;
            case "native-guid": fields["ApplicationId"] = Application; break;
            case "large-guid": fields["ApplicationId"] = Application.ToString("D").ToUpperInvariant(); break;
            case "binding": fields["ApplicationLookup"] = new EntityReference("new_tenantapplication", Guid.NewGuid()); break;
            case "old-generation": fields["Generation"] = 4; break;
            case "foreign-operation": fields["OperationId"] = Guid.NewGuid().ToString("D"); break;
            case "foreign-round": fields["RoundId"] = Guid.NewGuid().ToString("D"); break;
            case "foreign-tenant": fields["TenantCode"] = "g175"; break;
            case "wrong-account": fields["AccountId"] = Guid.NewGuid().ToString("D"); break;
            case "expired": fields["ObservedUtc"] = AuthorityUtc.AddMinutes(1); break;
            case "local-time": fields["ObservedUtc"] = DateTime.SpecifyKind(AuthorityUtc, DateTimeKind.Unspecified); break;
            case "test-flag": fields["TestTenant"] = false; break;
            case "extra-state": fields["State"] = 2; break;
            case "extra-expiry": fields["ExpiresUtc"] = AuthorityUtc.AddMinutes(1); break;
            default: throw new InvalidOperationException("Unknown test mutation.");
        }

        Assert.Null(ReadConfirmation(fields));
    }

    /// <summary>只對本次測試的已知原操作檢查線 C 回執，日期來源模擬父端 UTC 與原保留期限。</summary>
    private static Guid? ReadConfirmation(ParameterCollection fields)
    {
        if (fields.Count != 15 || Read<string>(fields, "WireVersion") != "2" ||
            ReadGuid(fields, "OrganizationId") != Organization || ReadGuid(fields, "RoundId") != Round ||
            ReadGuid(fields, "ApplicationId") != Application || Read<string>(fields, "ApplicationVersion") != "31" ||
            Read<string>(fields, "TenantCode") != "g117" || ReadGuid(fields, "ReservationId") != Reservation ||
            ReadGuid(fields, "OperationId") != Operation || ReadGuid(fields, "AccountId") != Account ||
            !fields.TryGetValue("Generation", out var generation) || generation is not 5 ||
            Read<EntityReference>(fields, "ApplicationLookup") is not { LogicalName: "new_tenantapplication" } reference ||
            reference.Id != Application || string.IsNullOrWhiteSpace(Read<string>(fields, "AccountVersion")) ||
            !fields.TryGetValue("TestTenant", out var flag) || flag is not true ||
            !fields.TryGetValue("ObservedUtc", out var time) || time is not DateTime { Kind: DateTimeKind.Utc } observed ||
            observed < AuthorityUtc.AddMinutes(-1) || observed >= AuthorityUtc.AddMinutes(1))
            return null;
        var confirmation = ReadGuid(fields, "ConfirmationId");
        return confirmation == Guid.Empty ? null : confirmation;
    }

    /// <summary>測試欄位須是線 C 原定型別，禁止任何轉型或日期與字串強制轉換。</summary>
    private static T? Read<T>(ParameterCollection fields, string key) where T : class =>
        fields.TryGetValue(key, out var typed) ? typed as T : null;

    /// <summary>只有固定小寫 D 可能通過；回執的空識別永遠無效。</summary>
    private static Guid ReadGuid(ParameterCollection fields, string key)
    {
        var raw = Read<string>(fields, key);
        return raw?.Length == 36 && Guid.TryParseExact(raw, "D", out var id) &&
            string.Equals(raw, id.ToString("D"), StringComparison.Ordinal) ? id : Guid.Empty;
    }

    /// <summary>每次建立自己的合成回執，沒有站台、正式組織 DAL、可寫帳戶、秘密或外部 I/O。</summary>
    private static ParameterCollection Fixture() => new()
    {
        ["WireVersion"] = "2",
        ["OrganizationId"] = Organization.ToString("D"),
        ["RoundId"] = Round.ToString("D"),
        ["ApplicationId"] = Application.ToString("D"),
        ["ApplicationVersion"] = "31",
        ["TenantCode"] = "g117",
        ["ReservationId"] = Reservation.ToString("D"),
        ["Generation"] = 5,
        ["OperationId"] = Operation.ToString("D"),
        ["ObservedUtc"] = AuthorityUtc,
        ["ConfirmationId"] = Confirmation.ToString("D"),
        ["AccountId"] = Account.ToString("D"),
        ["AccountVersion"] = "19",
        ["ApplicationLookup"] = new EntityReference("new_tenantapplication", Application),
        ["TestTenant"] = true,
    };
}
