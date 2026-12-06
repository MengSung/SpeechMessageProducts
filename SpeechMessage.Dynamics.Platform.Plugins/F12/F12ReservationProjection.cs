/*
檔案整體說明
目的與定位：CX-034 的 Xrm 保留列投影，將同一伺服器的受限交易模型映射到 new_f12reservation。
主要流程：保存原案件、用途、各動詞作業、世代及原確認回執；新主機從同一正式列依型別、版次和主鍵重新組裝交易模型。
保留 CAS 推進時，原確認回執的提交世代仍獨立保存。清理保留原帳戶投影，退休時清除確認資料。
使用邊界與維護：固定 goodshepherd20 持久層的純值轉換，不取得連線、交易、權限或時間。上層必須先核對組織及執行身分，
在同一受限交易借用 SDK 並由平台釋放。每次呼叫的 Entity 與模型都由呼叫端擁有，無全球可變物件或保留資源。
任何不完整或錯型識別、跨狀態矛盾及 UTC 判斷失敗都拋固定拒絕。確認狀態或欄位改動須同步維護只新增定義並驗回讀。
*/
using System;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>精確保存保留列中的不變識別及可重播回執，讓應用程序不必保有原請求記憶。</summary>
internal static class F12ReservationProjection
{
    internal const string Table = "new_f12reservation";
    private const int BaseOption = 100000000;
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>以正式 GUID 及固定選項保存全列純值。明列空值以便條件式更新能清除已退休回執。</summary>
    internal static Entity Write(F12Reservation row)
    {
        Validate(row);
        var account = row.Account;
        var receipt = row.Confirmation;
        return new Entity(Table, row.Id)
        {
            ["new_name"] = row.Id.ToString("N"),
            ["new_applicationguid"] = row.Scope.ApplicationId.ToString("N"),
            ["new_applicationversion"] = row.Scope.ApplicationVersion,
            ["new_code"] = row.Scope.Code,
            ["new_reserveoperation"] = row.ReserveOperation.ToString("N"),
            ["new_operatorguid"] = row.Authorization.Operator.ToString("N"),
            ["new_roundguid"] = row.Authorization.Round.ToString("N"),
            ["new_purpose"] = new OptionSetValue(BaseOption + (row.Authorization.IsRehearsal ? 1 : 0)),
            ["new_status"] = new OptionSetValue(BaseOption + (int)row.State),
            ["new_generation"] = row.Generation,
            ["new_clockepoch"] = row.ClockEpoch,
            ["new_lastutc"] = row.LastUtc,
            ["new_expiresutc"] = row.ExpiresUtc,
            ["new_accountguid"] = account?.Id.ToString("N"),
            ["new_accountversion"] = account?.Version,
            ["new_accounttestflag"] = account is null ? null : account.TestTenant ? 1 : 0,
            ["new_createoperation"] = OperationText(row.CreateOperation),
            ["new_createexpectedgeneration"] = row.CreateOperation == Guid.Empty ? null : row.CreateRequestGeneration,
            ["new_confirmoperation"] = receipt?.Operation.ToString("N"),
            ["new_confirmexpectedgeneration"] = receipt?.RequestGeneration,
            ["new_confirmgeneration"] = receipt?.Generation,
            ["new_receiptguid"] = receipt?.Id.ToString("N"),
            ["new_confirmedutc"] = receipt?.Utc,
            ["new_cleanupoperation"] = OperationText(row.CleanupOperation),
            ["new_cleanupexpectedgeneration"] = row.CleanupOperation == Guid.Empty ? null : row.CleanupRequestGeneration
        };
    }

    /// <summary>從單一已驗組織的正式列重建模型。核對 SDK RowVersion，並拒絕缺一部分的原動詞回執。</summary>
    internal static F12Reservation Read(Entity source)
    {
        Require(source.LogicalName == Table && source.Id != Guid.Empty &&
            RequireGuid(source, "new_name") == source.Id && F12ReservationRowClaim.ValidVersion(source.RowVersion));
        var state = Required<OptionSetValue>(source, "new_status").Value - BaseOption;
        var purpose = Required<OptionSetValue>(source, "new_purpose").Value - BaseOption;
        Require(purpose is 0 or 1 && state is >= (int)F12State.Reserved and <= (int)F12State.Retired);
        var scope = new F12Scope(RequireGuid(source, "new_applicationguid"),
            Required<string>(source, "new_applicationversion"), Required<string>(source, "new_code"));
        var authorization = new F12Authorization("goodshepherd20", OrganizationId,
            RequireGuid(source, "new_operatorguid"), RequireGuid(source, "new_roundguid"), purpose == 1,
            purpose == 1 ? scope.Code : null);
        var create = ReadOperation(source, "new_createoperation", "new_createexpectedgeneration");
        var cleanup = ReadOperation(source, "new_cleanupoperation", "new_cleanupexpectedgeneration");
        var accountId = Optional<GuidText>(source, "new_accountguid", ParseGuidValue);
        var version = ReadValue(source, "new_accountversion");
        var flag = ReadValue(source, "new_accounttestflag");
        F12Account? account = null;

        if (accountId is { } recorded)
        {
            Require(flag is int value && value is 0 or 1 && (version is null or string));
            account = new F12Account(recorded.Value, scope.ApplicationId, scope.Code, (string?)version ?? string.Empty, (int)flag! == 1)
            {
                ApplicationTable = "new_tenantapplication",
                ReservationId = source.Id,
                CreateOperation = create.Id,
            };
        }
        else
            Require(version is null && flag is null);

        var confirmation = ReadConfirmation(source, scope, authorization, account);
        var row = new F12Reservation(source.Id, authorization, scope, RequireGuid(source, "new_reserveoperation"),
            Required<int>(source, "new_clockepoch"), Required<DateTime>(source, "new_lastutc"), Required<DateTime>(source, "new_expiresutc"))
        {
            Generation = Required<int>(source, "new_generation"),
            State = (F12State)state,
            Account = account,
            CreateOperation = create.Id,
            CreateRequestGeneration = create.Generation,
            Confirmation = confirmation,
            CleanupOperation = cleanup.Id,
            CleanupRequestGeneration = cleanup.Generation,
        };
        Validate(row);
        return row;
    }

    /// <summary>原確認欄位須全部存在或全部缺省，包括確認提交當時的世代；部分投影或錯帳戶拒絕。</summary>
    private static F12Confirmation? ReadConfirmation(Entity source, F12Scope scope, F12Authorization authorization, F12Account? account)
    {
        var original = ReadOperation(source, "new_confirmoperation", "new_confirmexpectedgeneration");
        if (original.Id == Guid.Empty)
        {
            Require(ReadValue(source, "new_receiptguid") is null && ReadValue(source, "new_confirmgeneration") is null &&
                ReadValue(source, "new_confirmedutc") is null);
            return null;
        }

        Require(account is { TestTenant: true });
        return new F12Confirmation(RequireGuid(source, "new_receiptguid"), scope, source.Id, original.Id,
            original.Generation, Required<int>(source, "new_confirmgeneration"), Required<DateTime>(source, "new_confirmedutc"), account!)
        {
            OrganizationId = authorization.OrganizationId,
            Round = authorization.Round,
        };
    }

    /// <summary>原動詞的操作與預期世代不可分開缺省，遺失欄位不會解讀為初次執行。</summary>
    private static (Guid Id, int Generation) ReadOperation(Entity source, string operation, string generation)
    {
        var id = Optional<GuidText>(source, operation, ParseGuidValue);
        var value = ReadValue(source, generation);
        if (id is null)
        {
            Require(value is null);
            return (Guid.Empty, 0);
        }

        return (id.Value.Value, Required<int>(source, generation));
    }

    /// <summary>核對資料層內部一致性。清理可保留原確認，但退休只能留下原操作與原主鍵。</summary>
    private static void Validate(F12Reservation row)
    {
        var scope = row.Scope;
        var auth = row.Authorization;
        var code = scope.Code;
        Require(auth.OrganizationId == OrganizationId && auth.OrganizationName == "goodshepherd20" &&
            auth.Operator != Guid.Empty && auth.Round != Guid.Empty && scope.ApplicationId != Guid.Empty &&
            !string.IsNullOrWhiteSpace(scope.ApplicationVersion) && scope.ApplicationVersion.Length <= 128 &&
            code is { Length: 4 } && code[0] == 'g' && code[1] is >= '0' and <= '9' &&
            code[2] is >= '0' and <= '9' && code[3] is >= '0' and <= '9' &&
            row.Id != Guid.Empty && row.ReserveOperation != Guid.Empty &&
            row.ClockEpoch > 0 && row.Generation >= 0 && row.LastUtc.Kind == DateTimeKind.Utc &&
            row.ExpiresUtc.Kind == DateTimeKind.Utc && row.LastUtc < row.ExpiresUtc &&
            (int)row.State is >= (int)F12State.Reserved and <= (int)F12State.Retired);
        var number = (code![1] - '0') * 100 + (code[2] - '0') * 10 + code[3] - '0';
        Require(auth.IsRehearsal
            ? number is >= 1 and <= 49 && auth.RehearsalCode == code
            : number is >= 101 and <= 199 && auth.RehearsalCode is null);

        var account = row.Account;
        if (account is not null)
        {
            Require(account.Id != Guid.Empty && account.ReservationId == row.Id &&
                account.ApplicationId == scope.ApplicationId && account.ApplicationTable == "new_tenantapplication" &&
                account.Code == code && account.CreateOperation == row.CreateOperation && row.CreateOperation != Guid.Empty &&
                row.CreateOperation != row.ReserveOperation && row.CreateRequestGeneration >= 0 &&
                row.CreateRequestGeneration < row.Generation);
            Require(row.State == F12State.Reserved ? account.Version.Length == 0 && !account.TestTenant :
                F12ReservationRowClaim.ValidVersion(account.Version));
        }
        else
            Require(row.CreateOperation == Guid.Empty && row.CreateRequestGeneration == 0 &&
                row.State is not (F12State.Created or F12State.Confirmed));

        Require(row.State is F12State.Cleaning or F12State.Retired
            ? row.CleanupOperation != Guid.Empty && row.CleanupOperation != row.ReserveOperation &&
                row.CleanupOperation != row.CreateOperation && row.CleanupRequestGeneration >= 0 &&
                row.CleanupRequestGeneration < row.Generation
            : row.CleanupOperation == Guid.Empty && row.CleanupRequestGeneration == 0);

        var receipt = row.Confirmation;
        if (receipt is null)
        {
            Require(row.State != F12State.Confirmed &&
                (row.State == F12State.Retired || account?.TestTenant != true));
            return;
        }

        Require(row.State is F12State.Confirmed or F12State.Cleaning && account is { TestTenant: true } &&
            receipt.Id != Guid.Empty && receipt.ReservationId == row.Id && receipt.Scope == scope &&
            receipt.Round == auth.Round && receipt.OrganizationId == auth.OrganizationId && receipt.Account == account &&
            receipt.Operation != Guid.Empty && receipt.Operation != row.ReserveOperation &&
            receipt.Operation != row.CreateOperation && receipt.Operation != row.CleanupOperation &&
            receipt.RequestGeneration >= 0 && receipt.RequestGeneration < receipt.Generation &&
            receipt.Generation == receipt.RequestGeneration + 1 && receipt.Generation <= row.Generation &&
            (row.State != F12State.Confirmed || receipt.Generation == row.Generation) &&
            receipt.Utc.Kind == DateTimeKind.Utc && receipt.Utc == row.LastUtc);
    }

    /// <summary>從 SDK 值集合取出原型別，缺欄仍維持空值供組合契約分辨。</summary>
    private static object? ReadValue(Entity source, string key) =>
        source.Attributes.TryGetValue(key, out var value) ? value : null;

    /// <summary>必填資料不可因 SDK 對數值給預設零而通過。</summary>
    private static T Required<T>(Entity source, string key) =>
        ReadValue(source, key) is T value ? value : throw Rejected();

    /// <summary>可空欄位可以缺省。若有值，唯一允許的格式轉換由對應欄位明列。</summary>
    private static T? Optional<T>(Entity source, string key, Func<object, T> convert) where T : struct =>
        ReadValue(source, key) is object value ? convert(value) : null;

    /// <summary>以平台既有 SDK 格式之外的固定 N 格式保留權威 GUID；拒絕空值及別名。</summary>
    private static Guid RequireGuid(Entity source, string key) => ParseGuidValue(Required<string>(source, key)).Value;

    /// <summary>固定小寫 N 格式的正式主鍵或原操作識別。</summary>
    private static GuidText ParseGuidValue(object value) =>
        value is string text && Guid.TryParseExact(text, "N", out var id) && id != Guid.Empty && text == id.ToString("N")
            ? new(id) : throw Rejected();

    /// <summary>未建立的動詞在 SDK 上保持真正空值。</summary>
    private static string? OperationText(Guid operation) => operation == Guid.Empty ? null : operation.ToString("N");

    /// <summary>拒絕時不輸出列識別、版本或原案資料。</summary>
    private static void Require(bool valid)
    {
        if (!valid)
            throw Rejected();
    }

    /// <summary>所有資料完整性錯誤透過固定例外交上層回滾。</summary>
    private static InvalidOperationException Rejected() => new("GS2_F12_RESERVATION_PROJECTION_REJECTED");

    /// <summary>將已轉換識別與原始 SDK 文字區分，保持可空欄位契約。</summary>
    private readonly record struct GuidText(Guid Value);
}
