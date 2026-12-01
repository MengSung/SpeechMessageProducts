/*
檔案整體說明
目的與定位：在 Windows 的本機 M1 驗收中，隔離將持有邀請 QR 或人工回覆的回合目錄。
主要功能與流程：從當前 Windows 身分解析唯一擁有者，建立已封閉繼承且只有該身分與 SYSTEM 的新目錄。建立後另讀 ACL，比對擁有者、完整權限及子項繼承，拒絕既有、不明與連結路徑。
使用邊界與維護：呼叫端事先固定核定根並持同輪互斥。安全設定只作用於此次建立的目錄，不改共享父系或既有檔案。Windows 身分與 ACL 僅活到方法返回，無連線、個資輸出或背景工作。測試以本機暫存根驗證異範圍及子檔繼承。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>只建立本機封閉回合目錄，不信任外部傳入的擁有者或權限。</summary>
internal static class M1PhonePrivateDirectory
{
    /// <summary>使用原子建立 ACL 的 API，不能先建立可被其他身分寫入的回合再補權限。</summary>
    internal static void Create(string path)
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(path) ||
            M1MachineGate.EvidenceDirectoryExists(path)) throw Rejected();
        var parent = Path.GetDirectoryName(path) ?? throw Rejected();
        SchemaDeploymentCli.EnsureNoLinks(parent);
        Directory.CreateDirectory(parent);
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw Rejected();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var descriptor = new DirectorySecurity();
        descriptor.SetOwner(owner);
        descriptor.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        descriptor.AddAccessRule(CreateRule(owner));
        if (owner != system) descriptor.AddAccessRule(CreateRule(system));
        _ = descriptor.CreateDirectory(path);
        RequireCurrentOwner(path);
    }

    /// <summary>重新讀實際存取規則；擁有者、保護設定及全部規則必須與原安全契約相符。</summary>
    internal static void RequireCurrentOwner(string path)
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(path) ||
            !M1MachineGate.EvidenceDirectoryExists(path)) throw Rejected();
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw Rejected();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var expected = new HashSet<SecurityIdentifier> { owner, system };
        var descriptor = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        if (!descriptor.AreAccessRulesProtected || !owner.Equals(descriptor.GetOwner(typeof(SecurityIdentifier)))) throw Rejected();
        foreach (var item in descriptor.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (item is not FileSystemAccessRule rule || rule.IdentityReference is not SecurityIdentifier sid ||
                !expected.Remove(sid) || rule.IsInherited || rule.AccessControlType != AccessControlType.Allow ||
                rule.FileSystemRights != FileSystemRights.FullControl ||
                rule.InheritanceFlags != (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit) ||
                rule.PropagationFlags != PropagationFlags.None) throw Rejected();
        }
        if (expected.Count != 0) throw Rejected();
    }

    /// <summary>規則只授與已固定的當前 owner 或 SYSTEM，且子檔及目錄自動沿用同一保護。</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static FileSystemAccessRule CreateRule(SecurityIdentifier sid) =>
        new(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow);

    /// <summary>固定分類，不揭露本機路徑、帳號或 ACL 值。</summary>
    private static InvalidDataException Rejected() => new("M1 phone private directory is not safely scoped.");
}
