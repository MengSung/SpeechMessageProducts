/*
檔案整體說明
目的與定位：驗證 CX-034 受限父 Action 的離線交易核心及線 A 回執欄位。
主要流程：以合成資料競爭同案與同碼，注入到期、權威時鐘倒退、旗標與回執之間的故障及提交後回覆遺失，並驗回收逐鍵回到基線。另驗壓力彩排二十碼逐筆授權、持久化及跨回合拒絕。
使用邊界與維護：各測試擁有單一記憶體替身。事務內只操作工作快照，失敗即捨棄；並行工作在測試方法內全部等待完成。沒有遠端、憑證或跨測試共享資料；真實 D365 父子交易須另驗。
*/
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>由已提交列及回執驗證保留、到期、原操作續作及精確清理。</summary>
public sealed class F12ReservationActionTests
{
    private static readonly F12Authorization Authorization = new("goodshepherd20",
        new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
        new Guid("cc9dfa16-25ee-481c-9ea0-5de6e2347afb"),
        new Guid("f90dff80-3807-469f-a8ff-f57d328f4049"), false, null);

    /// <summary>兩個獨立 caller 爭同案／同碼，只有勝者能留帳戶與確認，其他原案無法取其回執。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompetingCallersLeaveOnlyOneConfirmedAccount(bool sameCase)
    {
        var store = new Authority();
        var first = NewScope("g101");
        var second = sameCase ? first with { Code = "g102" } : NewScope("g101");
        var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<F12Reservation?> TryReserve(F12Scope scope)
        {
            await start.Task;
            try { return Reserve(store, scope); }
            catch (InvalidOperationException) { return null; }
        }

        var calls = new[] { TryReserve(first), TryReserve(second) };
        start.SetResult(true);
        var row = Assert.Single((await Task.WhenAll(calls)).OfType<F12Reservation>());
        var created = Create(store, row);
        var command = Command(created);
        var receipt = Confirm(store, command, created.Account!);
        Assert.Equal(row.Scope.ApplicationId, receipt.Account.ApplicationId);
        Assert.Equal(row.Scope.Code, receipt.Account.Code);
        Assert.Equal(created.Generation + 1, receipt.Generation);
        Assert.Single(store.Reservations);
        Assert.Single(store.Accounts);
        var otherScope = row.Scope == first ? second : first;
        Assert.Throws<InvalidOperationException>(() => Confirm(store, command with { Scope = otherScope }, created.Account!));
    }

    /// <summary>權威時間等於到期即拒絕，UTC 倒退或世代切換不能復活。到期前下個 tick 可確認。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChecksAuthoritativeClockInsideTheClaim(bool expires)
    {
        var store = new Authority();
        var row = Create(store, Reserve(store, NewScope("g101")));
        var command = Command(row);
        store.Utc = expires ? row.ExpiresUtc : row.ExpiresUtc.AddTicks(-1);
        if (!expires)
        {
            Assert.Equal(store.Utc, Confirm(store, command, row.Account!).Utc);
            return;
        }

        Assert.Throws<InvalidOperationException>(() => Confirm(store, command, row.Account!));
        store.Utc = row.ExpiresUtc.AddSeconds(-1);
        Assert.Throws<InvalidOperationException>(() => Confirm(store, command, row.Account!));
        store.Epoch++;
        Assert.Throws<InvalidOperationException>(() => Confirm(store, command, row.Account!));
        Assert.False(Assert.Single(store.Accounts).TestTenant);
        Assert.Null(Assert.Single(store.Reservations).Confirmation);
    }

    /// <summary>回執寫入失敗時旗標回滾；提交後遺失回覆，只讀回原帳戶、原版次與原時間。</summary>
    [Fact]
    public void RollsBackOrReplaysSameReceipt()
    {
        var store = new Authority();
        var created = Create(store, Reserve(store, NewScope("g101")));
        var command = Command(created);
        store.FailReceipt = true;
        Assert.Throws<InvalidOperationException>(() => Confirm(store, command, created.Account!));
        Assert.False(Assert.Single(store.Accounts).TestTenant);
        Assert.Equal(created.Generation, Assert.Single(store.Reservations).Generation);
        store.FailReceipt = false;
        store.DropResponse = true;
        Assert.Throws<TimeoutException>(() => Confirm(store, command, created.Account!));
        var persisted = Assert.Single(store.Reservations).Confirmation!;
        store.Utc = created.ExpiresUtc.AddMinutes(1);
        var received = Confirm(store, command, created.Account!);
        Assert.Equal(persisted, received);
        Assert.Equal(created.Scope, received.Scope);
        Assert.Equal(created.Id, received.ReservationId);
        Assert.Equal(Authorization.OrganizationId, received.OrganizationId);
        Assert.Equal(Authorization.Round, received.Round);
        Assert.Equal(created.Account!.Id, received.Account.Id);
        Assert.True(received.Account.TestTenant);
        Assert.Throws<InvalidOperationException>(() => Confirm(store, command with { Operation = Guid.NewGuid() }, created.Account));
        Assert.Throws<InvalidOperationException>(() => Confirm(store, command with { Generation = received.Generation }, created.Account));
        Assert.Equal(1, store.FlagCommits);
    }

    /// <summary>錯主鍵、錯原作業及未回基線均拒絕。已回收終態可用原操作重播，保留既有帳戶及永久封存代碼。</summary>
    [Fact]
    public void CleanupIsExactAndRequiresIndependentBaseline()
    {
        var store = new Authority();
        var existing = new F12Account(Guid.NewGuid(), Guid.NewGuid(), "g201", "1", true);
        store.Accounts.Add(existing);
        var row = Create(store, Reserve(store, NewScope("g101")));
        var cleanup = Command(row);
        var accountId = row.Account!.Id;
        Assert.Throws<InvalidOperationException>(() => store.Run(tx =>
            F12ReservationAction.BeginCleanup(tx, Authorization, cleanup, existing.Id)));
        var fenced = store.Run(tx => F12ReservationAction.BeginCleanup(tx, Authorization, cleanup, accountId));
        var finish = cleanup with { Generation = fenced.Generation };
        Assert.Throws<InvalidOperationException>(() => store.Run(tx =>
            F12ReservationAction.FinishCleanup(tx, Authorization, finish with { Operation = Guid.NewGuid() }, accountId)));

        var original = Assert.Single(store.Accounts, item => item.Id == accountId);
        store.Accounts[store.Accounts.IndexOf(original)] = original with { ApplicationTable = "contact" };
        Assert.Throws<InvalidOperationException>(() => store.Run(tx =>
            F12ReservationAction.FinishCleanup(tx, Authorization, finish, accountId)));
        store.Accounts[store.Accounts.FindIndex(item => item.Id == accountId)] = original;
        store.OtherRowsMatch = false;
        Assert.Throws<InvalidOperationException>(() => store.Run(tx =>
            F12ReservationAction.FinishCleanup(tx, Authorization, finish, accountId)));
        Assert.Equal(2, store.Accounts.Count);
        store.OtherRowsMatch = true;
        store.DropResponse = true;
        Assert.Throws<TimeoutException>(() => store.Run(tx => F12ReservationAction.FinishCleanup(tx, Authorization, finish, accountId)));
        var retired = store.Run(tx => F12ReservationAction.FinishCleanup(tx, Authorization, finish, accountId));
        Assert.Equal(F12State.Retired, retired.State);
        Assert.Equal(cleanup.Operation, retired.CleanupOperation);
        Assert.Equal(accountId, retired.Account!.Id);
        Assert.Equal(existing, Assert.Single(store.Accounts));
        Assert.Throws<InvalidOperationException>(() => Reserve(store, NewScope("g101")));
    }

    /// <summary>拒絕錯誤組織、其他回合、未授權的 M2 代碼及非正規輸入。</summary>
    [Fact]
    public void RejectsForeignScopeAndNonCanonicalCode()
    {
        var store = new Authority();
        var scope = NewScope("g101");
        Assert.Throws<InvalidOperationException>(() => store.Run(tx =>
            F12ReservationAction.Reserve(tx, Authorization with { OrganizationId = Guid.NewGuid() }, scope, Guid.NewGuid())));
        Assert.Throws<InvalidOperationException>(() => Reserve(store, scope with { Code = " G101 " }));
        Assert.Throws<InvalidOperationException>(() => Reserve(store, scope with { Code = "g010" }));
        var row = Reserve(store, scope);
        Assert.Throws<InvalidOperationException>(() => store.Run(tx =>
            F12ReservationAction.Create(tx, Authorization with { Round = Guid.NewGuid() }, Command(row))));
        Assert.Empty(store.Accounts);
    }

    /// <summary>同一壓力回合的二十案各自核准。投影往返維持原用途，跨回合及一般彩排不能清理，逐鍵回收後僅留下退休保留。</summary>
    [Fact]
    public void StressRoundPreservesEachOriginalAuthorizationAcrossReadbackAndCleanup()
    {
        var store = new Authority();
        foreach (var number in Enumerable.Range(50, 20))
        {
            var code = FormattableString.Invariant($"g{number:D3}");
            var scope = NewScope(code);
            var auth = Authorization with { IsRehearsal = true, RehearsalCode = code, IsStressRound = true };
            var row = store.Run(tx => F12ReservationAction.Reserve(tx, auth, scope, Guid.NewGuid()));
            var entity = F12ReservationProjection.Write(row);
            entity.RowVersion = "17";
            Assert.Equal(row, F12ReservationProjection.Read(entity));
            var created = store.Run(tx => F12ReservationAction.Create(tx, auth, Command(row)));
            var account = created.Account!;
            store.Run(tx => F12ReservationAction.Confirm(tx, auth, Command(created), account.Id, account.Version));
        }
        Assert.Equal(20, store.Accounts.Select(item => item.Id).Distinct().Count());
        foreach (var row in store.Reservations.ToArray())
        {
            var auth = row.Authorization;
            var id = row.Account!.Id;
            var command = Command(row);
            foreach (var invalid in new[] { auth with { IsStressRound = false }, auth with { Round = Guid.NewGuid() },
                auth with { RehearsalCode = row.Scope.Code == "g050" ? "g051" : "g050" }, Authorization })
                Assert.Throws<InvalidOperationException>(() => store.Run(tx =>
                    F12ReservationAction.BeginCleanup(tx, invalid, command, id)));
            var cleaning = store.Run(tx => F12ReservationAction.BeginCleanup(tx, auth, command, id));
            var retired = store.Run(tx => F12ReservationAction.FinishCleanup(tx, auth,
                command with { Generation = cleaning.Generation }, id));
            Assert.Equal(F12State.Retired, retired.State);
        }
        Assert.Empty(store.Accounts);
        Assert.Equal(20, store.Reservations.Count);
        Assert.All(store.Reservations, row => Assert.Equal(F12State.Retired, row.State));
    }

    /// <summary>相鄰的彩排代碼和線 A 測試代碼均無法藉壓力用途取得保留，錯誤用途不得寫入任何列。</summary>
    [Theory]
    [InlineData("g049")]
    [InlineData("g070")]
    [InlineData("g101")]
    [InlineData("g０５１")]
    public void StressRoundRejectsForeignCodes(string code)
    {
        var store = new Authority();
        var auth = Authorization with { IsRehearsal = true, RehearsalCode = code, IsStressRound = true };
        Assert.Throws<InvalidOperationException>(() => store.Run(tx =>
            F12ReservationAction.Reserve(tx, auth, NewScope(code), Guid.NewGuid())));
        Assert.Empty(store.Reservations);
    }

    /// <summary>以合成案件與核定 C-041 版次建立原案身分。</summary>
    private static F12Scope NewScope(string code) => new(Guid.NewGuid(), "approved-v1", code);
    /// <summary>保留每個動詞自己的作業識別。</summary>
    private static F12Command Command(F12Reservation row) => new(row.Scope, row.Id, row.Generation, Guid.NewGuid());
    /// <summary>從測試權威開始一筆新的 Reserve 交易。</summary>
    private static F12Reservation Reserve(Authority store, F12Scope scope) =>
        store.Run(tx => F12ReservationAction.Reserve(tx, Authorization, scope, Guid.NewGuid()));
    /// <summary>呼叫受限父 Action 的建戶交易核心。</summary>
    private static F12Reservation Create(Authority store, F12Reservation row) =>
        store.Run(tx => F12ReservationAction.Create(tx, Authorization, Command(row)));
    /// <summary>按同一帳戶與原版本呼叫確認，可使用原操作重播。</summary>
    private static F12Confirmation Confirm(Authority store, F12Command command, F12Account account) =>
        store.Run(tx => F12ReservationAction.Confirm(tx, Authorization, command, account.Id, account.Version));

    /// <summary>每案唯一的合成權威，所有快照可回滾，沒有遠端資源。</summary>
    private sealed class Authority
    {
        private readonly object gate = new();
        private DateTime highWater;
        private int highWaterEpoch;

        /// <summary>測試注入的當前伺服器 UTC。</summary>
        internal DateTime Utc { get; set; } = new(2026, 12, 6, 5, 0, 0, DateTimeKind.Utc);
        /// <summary>伺服器時鐘重新授權時的世代。</summary>
        internal int Epoch { get; set; } = 1;
        /// <summary>旗標已變更、回執尚未加入快照時的故障點。</summary>
        internal bool FailReceipt { get; set; }
        /// <summary>提交後丟棄一次回覆。</summary>
        internal bool DropResponse { get; set; }
        /// <summary>模擬資料 owner 對其他原主鍵的讀回。</summary>
        internal bool OtherRowsMatch { get; set; } = true;
        /// <summary>實際已提交的測試旗標變動次數。</summary>
        internal int FlagCommits { get; private set; }
        /// <summary>只供方法退出後核對的已提交帳戶快照。</summary>
        internal List<F12Account> Accounts { get; private set; } = new();
        /// <summary>只供方法退出後核對的已提交保留快照。</summary>
        internal List<F12Reservation> Reservations { get; private set; } = new();

        /// <summary>以個別快照模擬交易，執行成功才更換已提交資料，遺失回覆發生在更換之後。</summary>
        internal T Run<T>(Func<IF12ReservationTransaction, T> execute)
        {
            lock (gate)
            {
                var tx = new Transaction(this, Reservations.ToList(), Accounts.ToList());
                var result = execute(tx);
                Reservations = tx.Reservations;
                Accounts = tx.Accounts;
                FlagCommits += tx.FlagWrites;
                if (DropResponse)
                {
                    DropResponse = false;
                    throw new TimeoutException();
                }
                return result;
            }
        }

        /// <summary>借用本案快照的事務替身，以唯一約束、CAS 與故障注入驗證核心行為。</summary>
        private sealed class Transaction(Authority owner, List<F12Reservation> reservations, List<F12Account> accounts)
            : IF12ReservationTransaction
        {
            /// <summary>替身具備該測試的原子提交能力。</summary>
            public bool Ready => true;
            /// <summary>事務待提交的保留列。</summary>
            internal List<F12Reservation> Reservations => reservations;
            /// <summary>事務待提交的帳戶列。</summary>
            internal List<F12Account> Accounts => accounts;
            /// <summary>本次待提交的測試旗標變更。</summary>
            internal int FlagWrites { get; private set; }

            /// <summary>核對已知合成審核版次。</summary>
            public bool IsApprovedOriginal(F12Scope scope) => scope.ApplicationVersion == "approved-v1";
            /// <summary>只按原 Reserve 操作鍵定位。</summary>
            public F12Reservation? FindReserveOperation(Guid op) => reservations.SingleOrDefault(row => row.ReserveOperation == op);
            /// <summary>只按正式保留主鍵定位。</summary>
            public F12Reservation? FindReservation(Guid id) => reservations.SingleOrDefault(row => row.Id == id);
            /// <summary>拒絕同世代時鐘回退，高水位不因應用資料交易回滾而降低。</summary>
            public F12Time ReadClock()
            {
                if (owner.highWaterEpoch == owner.Epoch && owner.Utc < owner.highWater)
                    throw new InvalidOperationException();
                owner.highWater = owner.Utc;
                owner.highWaterEpoch = owner.Epoch;
                return new F12Time(owner.Utc, owner.Epoch);
            }
            /// <summary>模擬由資料庫唯一索引仲裁失敗，現存帳戶封存原案與代碼。</summary>
            public void Insert(F12Reservation row)
            {
                if (reservations.Any(r => r.Scope.ApplicationId == row.Scope.ApplicationId ||
                    r.Scope.Code == row.Scope.Code || r.ReserveOperation == row.ReserveOperation) ||
                    accounts.Any(a => a.ApplicationId == row.Scope.ApplicationId || a.Code == row.Scope.Code))
                    throw new InvalidOperationException();
                reservations.Add(row);
            }
            /// <summary>以原快照做 CAS 遞增保留世代。</summary>
            public F12Reservation Claim(F12Reservation row)
            {
                if (FindReservation(row.Id) != row)
                    throw new InvalidOperationException();
                var claimed = row with { Generation = checked(row.Generation + 1) };
                Save(claimed);
                return claimed;
            }
            /// <summary>只替換精確主鍵，或於確認回執落入快照前注入失敗。</summary>
            public void Save(F12Reservation row)
            {
                if (owner.FailReceipt && row.Confirmation != null)
                    throw new InvalidOperationException();
                reservations[reservations.FindIndex(r => r.Id == row.Id)] = row;
            }
            /// <summary>以已登錄的預定主鍵建立同案帳戶。</summary>
            public F12Account CreateOwnedAccount(F12Reservation parent, Guid accountId)
            {
                if (FindReservation(parent.Id) != parent || parent.Account?.Id != accountId ||
                    accounts.Any(a => a.Id == accountId || a.Code == parent.Scope.Code || a.ApplicationId == parent.Scope.ApplicationId))
                    throw new InvalidOperationException();
                var account = parent.Account! with { Version = "1" };
                accounts.Add(account);
                return account;
            }
            /// <summary>只讀指定帳戶主鍵。</summary>
            public F12Account? FindAccount(Guid id) => accounts.SingleOrDefault(a => a.Id == id);
            /// <summary>模擬帳戶 RowVersion CAS，更新只存在於未提交快照。</summary>
            public F12Account SetTestFlag(F12Reservation parent, F12Account account)
            {
                if (FindReservation(parent.Id) != parent || FindAccount(account.Id) != account)
                    throw new InvalidOperationException();
                var updated = account with { TestTenant = true, Version = "2" };
                accounts[accounts.IndexOf(account)] = updated;
                FlagWrites++;
                return updated;
            }
            /// <summary>只刪除當次持有且完全吻合的帳戶列。</summary>
            public void RemoveOwnedAccount(F12Reservation parent, F12Account account)
            {
                if (FindReservation(parent.Id) != parent || parent.Account?.Id != account.Id || !accounts.Remove(account))
                    throw new InvalidOperationException();
            }
            /// <summary>以模型權威核對原案、代碼、原主鍵及其他清冊基線。</summary>
            public bool CleanupMatchesBaseline(F12Reservation row) => owner.OtherRowsMatch &&
                !accounts.Any(a => a.Id == row.Account?.Id || a.ApplicationId == row.Scope.ApplicationId || a.Code == row.Scope.Code);
        }
    }
}
