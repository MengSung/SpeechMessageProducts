/*
檔案整體說明
目的與定位：CX-026 首次套用在發布前被拒後，以正式讀回租約取得已發布／未發布的 metadata，供同輪離線差分。
主要流程：只接受 goodshepherd20 及固定 G1-7 鎖，透過 RetrieveEntity 分別擷取 Contact、邀請和 Channel 三個端點。
只保存有界純值與對應 SHA-256。兩份投影可能有差異，需另對寫前並比較原有元件。
使用邊界與維護：測試證據不含業務列、連線或憑證。不呼叫寫入或發布；SDK、鎖、設定及檔案由既有單輪 owner 釋放。
回執只在兩個投影皆已落檔並重新讀回時產生。實機差分由同輪原基準及獨立查核完成。
*/
using System;
using System.IO;
using System.Security.Cryptography;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>發布前拒絕後的具名唯讀證據，避免由已發布快照猜測是否有未發布新增。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Category", "Live3P")]
[Trait("Kind", "D365Readback")]
[Trait("WP", "G1-7")]
public sealed class Cx026PendingPublicationTests
{
    /// <summary>只執行 CX-026 核定表的兩種 SDK 檢索，不會執行其他 G1-7 測試。</summary>
    [Fact]
    public void CapturePublishedAndWorkingMetadata() =>
        Gs2ReadbackTestBase.Run("goodshepherd20", owner => Console.WriteLine(owner.CaptureBindingInviteRecovery()), "G1-7");
}

internal sealed partial class Gs2ReadbackTestBase
{
    /// <summary>保存兩份完整的唯讀 wire 投影及回執；使用單案目錄，證據檔無法覆寫。</summary>
    internal string CaptureBindingInviteRecovery()
    {
        var views = UiMetadataPublicationGuard.CaptureBindingInviteRecovery(service, cancellationToken);
        var dir = Path.Combine(artifactRoot, "cx026-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var published = SchemaFiles.WriteNew(dir, "published.json", views.Published.Values);
        var working = SchemaFiles.WriteNew(dir, "working.json", views.Working.Values);
        return SchemaFiles.WriteNew(dir, "receipt.json", new
        {
            Organization = OrganizationName,
            PublishedSha256 = Hash(published),
            WorkingSha256 = Hash(working),
            ObservedUtc = DateTimeOffset.UtcNow,
        });
    }

    /// <summary>證據不得持有 SDK 租約以外的新資源。串流在雜湊完成或拋錯時關閉。</summary>
    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
