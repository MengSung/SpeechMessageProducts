/*
檔案整體說明
目的與定位：CX-034 離線候選的受限 F12 父 Action 核心，實作 C-041 測試建戶、確認及原回執復原。普通 C-041 與既有外掛不呼叫本檔。
主要流程：先核對固定組織、回合、原操作與案件版次，再對保留做 CAS，取得寫入權威後才驗時間。新增帳戶及確認旗標與各自回執同進退；清理先封住原保留，再驗原鍵到基線後退休。
使用邊界與維護：由平台父 Action 交易提供經核實的連接點，無本機時間、SDK 連線、背景工作或可變靜態狀態。時間、Active 鍵、受限執行身分及父子事務須由正式連接點證明。任何衝突、未知列或範圍漂移立即阻斷，借用的交易由環境回滾及釋放。本候選沒有註冊與套用入口。
*/
using System;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>只在單一受限交易內運算與產生回執，將跨程序身分、時鐘及提交交由明確的權威資料源。</summary>
internal static class F12ReservationAction
{
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly TimeSpan OfflineReservationLifetime = TimeSpan.FromMinutes(10);

    /// <summary>保留只接受原案件、正規代碼與原操作唯一鍵。重播回同一權威列，不能建立新的期限。</summary>
    internal static F12Reservation Reserve(IF12ReservationTransaction tx, F12Authorization authorization,
        F12Scope scope, Guid operation)
    {
        ValidateScope(tx, authorization, scope, operation);
        var prior = tx.FindReserveOperation(operation);
        if (prior != null)
        {
            Require(prior.ReserveOperation == operation && prior.Scope == scope &&
                prior.Authorization == authorization && prior.Id != Guid.Empty);
            return prior;
        }

        var clock = tx.ReadClock();
        Require(clock.Utc.Kind == DateTimeKind.Utc && clock.Epoch > 0);
        var row = new F12Reservation(Guid.NewGuid(), authorization, scope, operation,
            clock.Epoch, clock.Utc, clock.Utc.Add(OfflineReservationLifetime));
        tx.Insert(row);
        return row;
    }

    /// <summary>以同一受限父命令建 C-041 帳戶，先保存預定主鍵與作業識別，使子 Action 可比對真實父事務。</summary>
    internal static F12Reservation Create(IF12ReservationTransaction tx, F12Authorization authorization, F12Command command)
    {
        var row = Read(tx, authorization, command);
        if (row.State is F12State.Created or F12State.Confirmed)
        {
            Require(row.CreateOperation == command.Operation && row.CreateRequestGeneration == command.Generation && row.Account != null);
            var current = ReadOwnedAccount(tx, row, row.Account!.Id);
            Require(current.TestTenant == (row.State == F12State.Confirmed));
            return row;
        }

        Require(row.State == F12State.Reserved && row.Account == null &&
            row.CreateOperation == Guid.Empty && row.ReserveOperation != command.Operation);
        var fence = ClaimActive(tx, row, command.Generation);
        var planned = new F12Account(Guid.NewGuid(), row.Scope.ApplicationId, row.Scope.Code, string.Empty, false)
        {
            ApplicationTable = "new_tenantapplication",
            ReservationId = row.Id,
            CreateOperation = command.Operation,
        };
        fence = fence with { Account = planned, CreateOperation = command.Operation, CreateRequestGeneration = command.Generation };
        tx.Save(fence);

        var account = tx.CreateOwnedAccount(fence, planned.Id);
        Require(AccountMatches(fence, account, planned.Id) && !account.TestTenant);
        var created = fence with { State = F12State.Created, Account = account };
        tx.Save(created);
        return created;
    }

    /// <summary>當前歸屬、版本與時間合格才 CAS 旗標，並在同一交易封存固有回執。合法重播只回原回執。</summary>
    internal static F12Confirmation Confirm(IF12ReservationTransaction tx, F12Authorization authorization,
        F12Command command, Guid accountId, string version)
    {
        var row = Read(tx, authorization, command);
        if (row.State == F12State.Confirmed)
        {
            var receipt = row.Confirmation;
            Require(receipt != null && receipt.Id != Guid.Empty && receipt.ReservationId == row.Id &&
                receipt.Scope == row.Scope && receipt.Generation == row.Generation &&
                receipt.OrganizationId == row.Authorization.OrganizationId && receipt.Round == row.Authorization.Round &&
                receipt.Operation == command.Operation && receipt.RequestGeneration == command.Generation &&
                receipt.Account.TestTenant && AccountMatches(row, receipt.Account, accountId) &&
                receipt.Utc == row.LastUtc && receipt.Utc < row.ExpiresUtc);
            Require(ReadOwnedAccount(tx, row, accountId).TestTenant);
            return receipt!;
        }

        Require(row.State == F12State.Created && row.Confirmation == null && row.ReserveOperation != command.Operation &&
            row.CreateOperation != command.Operation);
        var fence = ClaimActive(tx, row, command.Generation);
        var account = ReadOwnedAccount(tx, fence, accountId);
        Require(!account.TestTenant && account.Version == version && fence.Account!.Version == version);
        tx.Save(fence);
        var updated = tx.SetTestFlag(fence, account);
        Require(AccountMatches(fence, updated, accountId) && updated.TestTenant && updated.Version != version);

        var confirmation = new F12Confirmation(Guid.NewGuid(), row.Scope, row.Id, command.Operation,
            command.Generation, fence.Generation, fence.LastUtc, updated)
        {
            OrganizationId = authorization.OrganizationId,
            Round = authorization.Round,
        };
        tx.Save(fence with { State = F12State.Confirmed, Account = updated, Confirmation = confirmation });
        return confirmation;
    }

    /// <summary>在核定回合以原操作封存保留，阻止其他操作接管或仍可寫旗標。到期後仍可開始精確清理。</summary>
    internal static F12Reservation BeginCleanup(IF12ReservationTransaction tx, F12Authorization authorization,
        F12Command command, Guid accountId)
    {
        var row = Read(tx, authorization, command, cleanup: true);
        Require((row.Account?.Id ?? Guid.Empty) == accountId);
        if (row.State is F12State.Cleaning or F12State.Retired)
        {
            Require(row.CleanupOperation == command.Operation && row.CleanupRequestGeneration == command.Generation);
            return row;
        }

        Require(row.State is F12State.Reserved or F12State.Created or F12State.Confirmed);
        Require(command.Operation != row.ReserveOperation && command.Operation != row.CreateOperation &&
            command.Operation != row.Confirmation?.Operation);
        if (row.Account != null)
            _ = ReadOwnedAccount(tx, row, accountId);

        var fence = Claim(tx, row, command.Generation) with
        {
            State = F12State.Cleaning,
            CleanupOperation = command.Operation,
            CleanupRequestGeneration = command.Generation,
        };
        tx.Save(fence);
        return fence;
    }

    /// <summary>只處理原清理操作與原帳戶鍵。基線尚未證成即回滾，先前已提交的 Cleaning 封存仍保持。</summary>
    internal static F12Reservation FinishCleanup(IF12ReservationTransaction tx, F12Authorization authorization,
        F12Command command, Guid accountId)
    {
        var row = Read(tx, authorization, command, cleanup: true);
        Require(row.CleanupOperation == command.Operation && (row.Account?.Id ?? Guid.Empty) == accountId);
        if (row.State == F12State.Retired)
        {
            Require(command.Generation == row.Generation - 1 && tx.CleanupMatchesBaseline(row));
            return row;
        }

        Require(row.State == F12State.Cleaning);
        var fence = Claim(tx, row, command.Generation);
        if (accountId != Guid.Empty && tx.FindAccount(accountId) is F12Account current)
        {
            Require(AccountMatches(fence, current, accountId));
            tx.RemoveOwnedAccount(fence, current);
        }

        Require(tx.CleanupMatchesBaseline(fence));
        var retired = fence with { State = F12State.Retired, Confirmation = null };
        tx.Save(retired);
        return retired;
    }

    /// <summary>所有動詞都先核對執行條件、原始案例及測試範圍，再讀取資料。固定 gNNN 形避免正規化後跨範圍。</summary>
    private static void ValidateScope(IF12ReservationTransaction tx, F12Authorization authorization, F12Scope scope, Guid operation, bool cleanup = false)
    {
        Require(tx.Ready && authorization.OrganizationId == OrganizationId &&
            authorization.OrganizationName == "goodshepherd20" && authorization.Operator != Guid.Empty &&
            authorization.Round != Guid.Empty && scope.ApplicationId != Guid.Empty &&
            !string.IsNullOrWhiteSpace(scope.ApplicationVersion) && scope.ApplicationVersion.Length <= 128 && operation != Guid.Empty);
        var code = scope.Code;
        Require(code is { Length: 4 } && code[0] == 'g' &&
            code[1] is >= '0' and <= '9' && code[2] is >= '0' and <= '9' && code[3] is >= '0' and <= '9');
        var number = (code[1] - '0') * 100 + (code[2] - '0') * 10 + code[3] - '0';
        Require(authorization.IsRehearsal
            ? number is >= 1 and <= 49 && authorization.RehearsalCode == code
            : number is >= 101 and <= 199 && authorization.RehearsalCode == null);
        // 清理依伺服器既存保留核身。原合成案件可能已由其資料 owner 精確移除。
        if (!cleanup)
            Require(tx.IsApprovedOriginal(scope));
    }

    /// <summary>保留必須與同一權威的案件、版次、操作者、用途及回合逐值相符。</summary>
    private static F12Reservation Read(IF12ReservationTransaction tx, F12Authorization authorization, F12Command command, bool cleanup = false)
    {
        ValidateScope(tx, authorization, command.Scope, command.Operation, cleanup);
        Require(command.ReservationId != Guid.Empty && command.Generation >= 0);
        var row = tx.FindReservation(command.ReservationId);
        Require(row != null && row.Id == command.ReservationId && row.Authorization == authorization && row.Scope == command.Scope);
        return row!;
    }

    /// <summary>先成功 CAS 再讀權威 UTC。若等鎖時已到期、UTC 回退或時鐘切世代，整次交易失敗。</summary>
    private static F12Reservation ClaimActive(IF12ReservationTransaction tx, F12Reservation row, int generation)
    {
        var claimed = Claim(tx, row, generation);
        var clock = tx.ReadClock();
        Require(clock.Utc.Kind == DateTimeKind.Utc && clock.Epoch == claimed.ClockEpoch &&
            clock.Utc >= claimed.LastUtc && clock.Utc < claimed.ExpiresUtc);
        return claimed with { LastUtc = clock.Utc };
    }

    /// <summary>鎖只在父 Action 生存期內有效；CAS 回傳須精確等於原權威資料加一個世代。</summary>
    private static F12Reservation Claim(IF12ReservationTransaction tx, F12Reservation row, int generation)
    {
        Require(row.Generation == generation && generation < int.MaxValue);
        var claimed = tx.Claim(row);
        Require(claimed == row with { Generation = generation + 1 });
        return claimed;
    }

    /// <summary>當前帳戶以正式主鍵、原 Lookup 目標、原案與代碼驗證；讀回失敗不替換資料。</summary>
    private static F12Account ReadOwnedAccount(IF12ReservationTransaction tx, F12Reservation row, Guid accountId)
    {
        Require(row.Account?.Id == accountId && accountId != Guid.Empty);
        var account = tx.FindAccount(accountId);
        Require(account != null && AccountMatches(row, account, accountId));
        return account!;
    }

    /// <summary>查回的內容必須為本輪明確主鍵、原 Lookup 型別及正式帳戶版本。</summary>
    private static bool AccountMatches(F12Reservation row, F12Account account, Guid accountId) =>
        account.Id == accountId && accountId != Guid.Empty && account.ApplicationId == row.Scope.ApplicationId &&
        account.ApplicationTable == "new_tenantapplication" && account.Code == row.Scope.Code &&
        account.ReservationId == row.Id && account.CreateOperation == row.CreateOperation &&
        !string.IsNullOrWhiteSpace(account.Version) && account.Version.Length <= 128;

    /// <summary>所有拒絕採固定訊息，避免外部誤以為未授權的案件或帳戶存在。</summary>
    private static void Require(bool isValid)
    {
        if (!isValid)
            throw new InvalidOperationException("GS2_F12_RESERVED_ACCOUNT_REJECTED");
    }
}
