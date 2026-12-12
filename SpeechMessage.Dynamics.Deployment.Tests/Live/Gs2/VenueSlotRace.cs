/*
檔案整體說明

目的與定位：G3-0 場地結構驗收以兩條獨立 SDK 連線競爭同一已發布 Active 時段鍵，驗證借用及時段鎖
由各自交易一起提交或回滾。共用讀回基底先驗固定測試組織與鎖，本檔再驗鍵欄、必要關聯及第二、第三條租約。
主要流程：先保存本輪合成主鍵與時段鍵，再建立單一教會及場地；兩個工作在起跑屏障會合，各只送一次。
只接受一方完整 Create 回應及另一方在重疊時段索引的重複鍵拒絕。以原主鍵讀回勝方兩格及敗方零列。
使用邊界與維護：寫入僅限 goodshepherd20 當次未使用的保留教會及其場地，無外部平台或正式資料依賴。
每一 writer 的租約及傳輸由本案持有，兩個工作完成後才 Dispose；本案的原租約獨占讀回與補償。
失敗與驗證：同步請求有傳輸期限，取消停止尚未送出的工作；已送出的工作排空後才精確清理。
資料存在則先驗原主鍵、標記與範圍，再以獨立交易由子到父刪除，最後讀回全部主鍵。未知回應、意外成功、
不符的查閱或清理失敗均不可算通過，候選清冊保留供後續精確查核。離線測試只注入回應，不接環境。
*/
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>把 SDK 回應分類成可證明的完整提交、指定重疊格拒絕或未知，以相同規則供實機及離線注入使用。</summary>
internal static class VenueSlotRace
{
    /// <summary>每方各送一次 Create 交易。只接受每個預定索引的返回主鍵皆精確相符的完整成功回應。</summary>
    internal static Result Send(Func<OrganizationRequest, OrganizationResponse> execute, Entity[] rows, int overlappingRequest)
    {
        try
        {
            var response = execute(PhaseReadbackFixtures.Create(rows, returnResponses: true));
            if (response is not ExecuteTransactionResponse reply ||
                !reply.Results.TryGetValue("Responses", out var items) ||
                items is not OrganizationResponseCollection responses || responses.Count != rows.Length)
                return Result.Unknown;
            for (var index = 0; index < rows.Length; index++)
            {
                if (responses[index] is not CreateResponse created ||
                    !created.Results.TryGetValue("id", out var id) || id is not Guid actual || actual != rows[index].Id)
                    return Result.Unknown;
            }

            return Result.Committed;
        }
        catch (Exception error) when (overlappingRequest >= 0 && G2ReadbackTests.IsDuplicateFault(error, overlappingRequest))
        {
            return Result.OverlapRejected;
        }
    }

    /// <summary>以兩個獨立的有界同步工作派送。取消先拒絕尚未送出的請求，先排空兩方才可釋放屏障與租約。</summary>
    internal static async Task<Result[]> RunPairAsync(PhaseReadbackFixtures.VenueRace fixture,
        Func<OrganizationRequest, OrganizationResponse> first, Func<OrganizationRequest, OrganizationResponse> second,
        TimeSpan startTimeout, CancellationToken cancellationToken)
    {
        using var start = new Barrier(2);
        var left = Start(first, fixture.Left, 2);
        var right = Start(second, fixture.Right, 1);
        return await Task.WhenAll(left, right).ConfigureAwait(false);

        Task<Result> Start(Func<OrganizationRequest, OrganizationResponse> execute, Entity[] candidates, int overlap) =>
            Task.Factory.StartNew(() =>
            {
                Gs2ReadbackTestBase.Require(start.SignalAndWait(startTimeout, cancellationToken),
                    "both venue contenders reached start barrier");
                cancellationToken.ThrowIfCancellationRequested();
                return Send(execute, candidates, overlap);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>只有完整成功與指定鍵拒絕各一方才有勝者。逾時或遺失回覆不會依存在資料猜測為成功。</summary>
    internal static int Winner(Result left, Result right) => (left, right) switch
    {
        (Result.Committed, Result.OverlapRejected) => 0,
        (Result.OverlapRejected, Result.Committed) => 1,
        _ => throw new InvalidDataException("Expected one committed booking and one conflict at the overlapping slot.")
    };

    /// <summary>單邊交易可由此案例接受的已證明結果。無法解析的回應維持未知。</summary>
    internal enum Result
    {
        Unknown,
        Committed,
        OverlapRejected
    }
}

internal sealed partial class Gs2ReadbackTestBase
{
    private const string VenueTable = "new_venue";
    private const string BookingTable = "new_venuebooking";
    private const string SlotTable = "new_venueslotlock";
    private const string VenueSlotKey = "new_ak_venueslotlock";
    private static readonly string[] VenueSlotKeyColumns = ["new_slotkey", "new_venueid"];

    /// <summary>核對已發布的鍵及關聯後，在本輪保留的未使用教會完成兩筆競爭、回滾讀回與精確清理。</summary>
    internal string ExecuteVenueSlotRace()
    {
        Require(service is OnPremiseClient, "venue readback uses on-premises SDK");
        ((OnPremiseClient)service).Timeout = VerificationTimeout;
        var slot = ReadMetadata(SlotTable);
        var booking = ReadMetadata(BookingTable);
        var key = slot.Keys.Single(item => item.LogicalName == VenueSlotKey);
        Require(key.MetadataId.GetValueOrDefault() != Guid.Empty && key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
            key.KeyAttributes.Order(StringComparer.Ordinal).SequenceEqual(VenueSlotKeyColumns),
            "active venue slot alternate key");
        RequireRestrictedLookup(slot, "new_venueid", VenueTable);
        RequireRestrictedLookup(slot, "new_bookingid", BookingTable);
        RequireRestrictedLookup(booking, "new_venueid", VenueTable);
        RequireRestrictedLookup(booking, "new_tenantid", "account");
        RequireRestrictedLookup(ReadMetadata(VenueTable), "new_tenantid", "account");

        var fixture = PhaseReadbackFixtures.OverlappingBookings(FindUnusedTenantCodes(1)[0]);
        Entity[] candidates = [.. fixture.Foundation, .. fixture.Left, .. fixture.Right];
        RequireAbsent(candidates, cancellationToken);
        var operation = Guid.NewGuid().ToString("N");
        var directory = Path.Combine(artifactRoot, operation);
        SchemaDeploymentCli.EnsureNoLinks(directory);
        _ = SchemaFiles.WriteNew(directory, "venue-race-candidates.json", new
        {
            Organization = OrganizationName,
            Key = new { key.LogicalName, key.MetadataId, key.KeyAttributes },
            Candidates = candidates.Select(row => new
            {
                row.LogicalName,
                row.Id,
                Marker = row.GetAttributeValue<string>(CandidateMarkerAttribute(row.LogicalName)),
                TenantCode = row.GetAttributeValue<string>("new_tenantcode"),
                TenantId = row.GetAttributeValue<EntityReference>("new_tenantid")?.Id,
                VenueId = row.GetAttributeValue<EntityReference>("new_venueid")?.Id,
                BookingId = row.GetAttributeValue<EntityReference>("new_bookingid")?.Id,
                Slot = row.GetAttributeValue<string>("new_slotkey")
            })
        });

        var left = VenueSlotRace.Result.Unknown;
        var right = VenueSlotRace.Result.Unknown;
        Guid? winner = null;
        Exception? failure = null;
        try
        {
            // 先取得兩條新租約才建立資料，避免第二條連線失敗留下原本不需建立的教會。
            using var configuration = (IDisposable)DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
            var connector = new UserSecretsOrganizationConnector((IConfiguration)configuration);
            using var first = OpenVenueWriter(connector);
            using var second = OpenVenueWriter(connector);
            Require(VenueSlotRace.Send(service.Execute, fixture.Foundation, -1) == VenueSlotRace.Result.Committed,
                "venue race foundation response");
            // 每條 TLS／SDK 連線只有一個操作。任一方逾時時仍等另一方排空，才可釋放租約或查殘留。
            var outcomes = VenueSlotRace.RunPairAsync(fixture, first.Service.Execute, second.Service.Execute,
                VerificationTimeout, cancellationToken).GetAwaiter().GetResult();
            left = outcomes[0];
            right = outcomes[1];

            var winnerRows = VenueSlotRace.Winner(left, right) == 0 ? fixture.Left : fixture.Right;
            var present = ReadPresentCandidates(candidates, cancellationToken);
            Require(present.Select(row => row.Id).ToHashSet().SetEquals(fixture.Foundation.Concat(winnerRows).Select(row => row.Id)),
                "both winning locks present and losing transaction rolled back");
            winner = winnerRows[0].Id;
        }
        catch (Exception error)
        {
            failure = error;
        }

        Exception? cleanupFailure = null;
        using var verification = new CancellationTokenSource(VerificationTimeout);
        try
        {
            var present = ReadPresentCandidates(candidates, verification.Token);
            if (present.Count > 0)
            {
                var cleanup = new ExecuteTransactionRequest { Requests = [], ReturnResponses = false };
                foreach (var row in present.Reverse())
                    cleanup.Requests.Add(new DeleteRequest { Target = row });
                verification.Token.ThrowIfCancellationRequested();
                Require(service.Execute(cleanup) is ExecuteTransactionResponse, "venue race cleanup response");
            }
            RequireAbsent(candidates, verification.Token);
        }
        catch (Exception error)
        {
            cleanupFailure = error;
        }

        _ = SchemaFiles.WriteNew(directory, "venue-race-result.json", new
        {
            Left = left.ToString(),
            Right = right.ToString(),
            WinningBooking = winner,
            Failure = failure is null ? null : SafeFailureSummary(failure),
            CleanupFailure = cleanupFailure is null ? null : SafeFailureSummary(cleanupFailure),
            // 未知回應時，精確查無只證明本次觀察，不能證明較晚的服務端動作不會到達。
            OriginalIdsAbsentAtObservation = cleanupFailure is null
        });
        Require(failure is null && cleanupFailure is null, $"venue race failed or cleanup unverified; evidence {operation}");
        cancellationToken.ThrowIfCancellationRequested();
        return operation;
    }

    /// <summary>每個父查閱需為已發布、目標相符且限制刪除。未知回覆時不能靠 cascade 清除未讀回的子資料。</summary>
    private static void RequireRestrictedLookup(EntityMetadata table, string attribute, string target)
    {
        var relationship = table.ManyToOneRelationships.Single(item => item.ReferencingEntity == table.LogicalName &&
            item.ReferencingAttribute == attribute);
        Require(relationship.ReferencedEntity == target && relationship.CascadeConfiguration?.Delete == CascadeType.Restrict,
            "venue race published lookup and restricted delete");
    }

    /// <summary>以單一租約查核服務端目錄及複本指紋。沒有非同步工作持有尚未查核的 SDK。</summary>
    private OrganizationLease OpenVenueWriter(UserSecretsOrganizationConnector connector)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var lease = connector.Connect(OrganizationName);
        try
        {
            Require(lease.Service is OnPremiseClient, "venue contender uses on-premises SDK");
            ((OnPremiseClient)lease.Service).Timeout = VerificationTimeout;
            var target = OrganizationCatalog.LoadDefault().GetTest(OrganizationName);
            ProductionGuard.VerifyServer(lease.Service, target, cancellationToken);
            VerifyFixedCopyIdentity(lease.Service, cancellationToken);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

}
