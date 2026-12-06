/*
檔案整體說明
目的與定位：G1-6 角色異動票證限定為伺服器核發的短期原事件，供回覆遺失後沿用。
主要功能與流程：限定首次授予、重新啟用與撤銷三種操作。伺服器配置事件 GUID，以部署組織、
當前教會、操作者 Contact 與專用用途保護精確的操作、目標及權威角色世代。每次提交仍由 Host 重驗 F8。
使用邊界與維護：僅借用 Host 金鑰環，票證最多存活十五分鐘。簽章、格式、期限或主體不符時
拒絕且不輸出原值。沒有資料租約、背景工作或憑證快取；每次只處理固定長度的作業純值。
離線測試核對同票重送、異主體、異組織與竄改。重新啟動續辦須沿用部署的資料保護金鑰環。
*/
using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>已驗證形狀的角色目標。首次授予與啟用須有角色，撤銷須有正式指派。</summary>
internal sealed record RoleChangeRequest(string? Action, Guid? ContactId, Guid? RoleId, Guid? AssignmentId)
{
    /// <summary>在核發前將操作和目標限制於三種已知形狀，絕不採用本文提供的作業識別。</summary>
    internal RoleChangeOperation? CreateOperation() => Action switch
    {
        "grant" or "reactivate" when ContactId is Guid contact && contact != Guid.Empty &&
            RoleId is Guid role && role != Guid.Empty && AssignmentId is null =>
            new RoleChangeOperation(Guid.NewGuid(), Action == "grant" ? (byte)1 : (byte)2, contact, role),
        "revoke" when AssignmentId is Guid assignment && assignment != Guid.Empty && ContactId is null && RoleId is null =>
            new RoleChangeOperation(Guid.NewGuid(), 3, assignment, Guid.Empty),
        _ => null
    };
}

/// <summary>由伺服器建立並經驗證的單次意圖。撤銷使用 Target 作為指派 ID，其他操作使用會友及角色 ID。</summary>
internal readonly record struct RoleChangeOperation(Guid EventId, byte Kind, Guid Target, Guid Role, int ExpectedRevision = -1)
{
    /// <summary>精確驗證正式主鍵及互斥的操作形狀。票證解密後也須重用本判斷。</summary>
    internal bool IsValid() => EventId != Guid.Empty && Target != Guid.Empty &&
        (Kind is 1 or 2 && Role != Guid.Empty || Kind == 3 && Role == Guid.Empty);

    /// <summary>只允許首次授予使用 Create，重新啟用及撤權皆須 F8 Update。</summary>
    internal AccessOperation RequiredPermission => Kind == 1 ? AccessOperation.Create : AccessOperation.Update;
}

/// <summary>只借用部署金鑰環與固定組織，不保留任何呼叫者資料。</summary>
internal sealed class RoleChangeTickets(IDataProtectionProvider provider, Guid organizationId)
{
    private const int PayloadSize = 53;

    /// <summary>將已授權的原操作及目標寫入長度固定的票證。事件 GUID 由伺服器配置。</summary>
    internal string Issue(LiffActor actor, RoleChangeOperation operation)
    {
        if (!operation.IsValid() || operation.ExpectedRevision < 0)
            throw new ArgumentException("角色操作格式無效。", nameof(operation));
        var bytes = new byte[PayloadSize];
        bytes[0] = operation.Kind;
        operation.EventId.TryWriteBytes(bytes.AsSpan(1, 16));
        operation.Target.TryWriteBytes(bytes.AsSpan(17, 16));
        operation.Role.TryWriteBytes(bytes.AsSpan(33, 16));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(49, 4), operation.ExpectedRevision);
        return WebEncoders.Base64UrlEncode(ForActor(actor).Protect(bytes, TimeSpan.FromMinutes(15)));
    }

    /// <summary>回傳原事件純值，拒絕過長、竄改、過期及異範圍票證，不重新核發。</summary>
    internal RoleChangeOperation? Read(LiffActor actor, string? ticket)
    {
        if (ticket is not { Length: > 0 and <= 512 })
            return null;
        try
        {
            var bytes = ForActor(actor).Unprotect(WebEncoders.Base64UrlDecode(ticket), out _);
            if (bytes.Length != PayloadSize)
                return null;
            var operation = new RoleChangeOperation(new Guid(bytes.AsSpan(1, 16)), bytes[0],
                new Guid(bytes.AsSpan(17, 16)), new Guid(bytes.AsSpan(33, 16)),
                BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(49, 4)));
            return operation.IsValid() && operation.ExpectedRevision >= 0 ? operation : null;
        }
        catch (CryptographicException) { return null; }
        catch (FormatException) { return null; }
    }

    /// <summary>使用固定用途及本次 LIFF 權威主體建立隔離用途，不能跨組織、教會或操作者使用。</summary>
    private ITimeLimitedDataProtector ForActor(LiffActor actor) => provider.CreateProtector("GoodShepherd2.RoleChange.v1",
        organizationId.ToString("N"), actor.TenantId.ToString("N"), actor.ContactId.ToString("N")).ToTimeLimitedDataProtector();
}
