# 檔案整體說明
# 目的與定位：線 C 的離線驗證器比對已預先固定範圍的清冊與另一份具名純值讀回。
# 主要功能與流程：先驗案例、候選、操作者與正式範圍，再依主鍵比對前、提交、重查及清理投影。
# 邀請只接受一名勝者；註冊核准要求原 F9、草稿、Contact、稽核與續作同一提交指紋。
# 失敗處理與驗證：錯事件、範圍漂移、缺少精確主鍵、未讀回、部分提交或任何殘留一律拒絕。
# 使用邊界與維護：命令借用 M2 既有的有界檔案讀取與 JSON 重鍵檢查，讀後即關閉。
# 程序只在驗證期間持有兩份 64 KiB 以內的投影，無連線、快取、背景作業或寫入權限。
# 清冊的來源指紋及 owner 授權由獨立實機流程驗證；本工具只輸出離線投影結果及輸入雜湊。
# 測試使用合成錯案、重播、不同提交及清理漂移，不將通過結果當成環境交易證明。

import argparse
import json
from pathlib import Path
import re
import sys

from compare_m2_baseline import read_receipt


INVITE = "Invite_ConcurrentRedeem_OneWins_D365"
DRAFT = "Draft_D365_CreateReadbackCleanup"
DECISION = "Registration_OriginalDecision_Readback"
CASES = {
    # 每個項目固定讀回狀態、必要關聯及回收方式。宮格意圖是投影名稱，不指定 D365 實體。
    INVITE: {
        "invite": ("used", ("contact",), ("delete",)),
        "contact": ("bound", (), ("delete", "restore")),
        "assignment": ("active-admin", ("contact",), ("delete", "restore")),
        "audit": ("unique", ("invite", "contact"), ("retain",)),
    },
    DRAFT: {
        "draft": ("pending", ("approval",), ("delete",)),
        "approval": ("pending", ("draft",), ("delete",)),
    },
    DECISION: {
        "draft": ("completed", ("approval", "contact"), ("delete",)),
        "approval": ("approved", ("draft",), ("delete",)),
        "contact": ("bound", (), ("delete", "restore")),
        "audit": ("unique", ("draft", "approval", "contact"), ("retain",)),
        "menuIntent": ("persisted", ("approval", "contact"), ("delete",)),
    },
}
GUID = re.compile(r"[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}")
SHA256 = re.compile(r"[0-9a-f]{64}")
REVISION = re.compile(r"[0-9a-f]{40}")
VERSION = re.compile(r"[1-9][0-9]{0,18}")
ENVELOPE = {"format", "case", "scope"}
SNAPSHOT = {"id", "rowVersion", "stateSha256"}


def require(condition):
    """以固定訊息拒絕無效投影，避免輸出原始識別或清冊資料。"""
    if not condition:
        raise ValueError("具名離線回執不符清冊。")


def shape(value, fields):
    """欄集須精確相符，未知欄不會被忽略或發布。"""
    require(type(value) is dict and value.keys() == fields)


def matches(value, pattern):
    """只接受非零、固定格式的參照值，避免臨時鍵冒充正式主鍵或指紋。"""
    return type(value) is str and pattern.fullmatch(value) and any(c not in "0-" for c in value)


def snapshot(value, expected_id):
    """完整檢查精確主鍵、RowVersion 與不含個資的狀態指紋。"""
    shape(value, SNAPSHOT)
    require(value["id"] == expected_id and matches(value["rowVersion"], VERSION)
            and matches(value["stateSha256"], SHA256))


def verify(manifest, receipt):
    """對照同回合的完整讀回，回傳只含案例與精確主鍵數量的離線結果。"""
    require(type(manifest) is dict and type(manifest.get("case")) is str and manifest["case"] in CASES)
    case = manifest["case"]
    matrix = CASES[case]
    selection_fields = {"selectionVersion"} if case == DECISION else set()
    invite_fields = {"roleId"} if case == INVITE else set()
    shape(manifest, ENVELOPE | {"ownerId", "operations", "rows"} | selection_fields | invite_fields)
    shape(receipt, ENVELOPE | {"readOwnerId", "sourceSha256", "ownerBaselineBeforeSha256",
                              "ownerBaselineAfterSha256", "attempts", "replay", "before", "committed",
                              "after", "unexpectedOperationRows"} | selection_fields)
    require(manifest["format"] == "gs2-readback-offline-v1"
            and all(manifest[field] == receipt[field] for field in ENVELOPE | selection_fields))
    if case == DECISION:
        require(matches(manifest["selectionVersion"], VERSION))

    scope = manifest["scope"]
    scope_ids = {"organizationId", "tenantId", "channelId", "runId"}
    shape(scope, scope_ids | {"organization", "tenantCode", "channel", "candidateSha"})
    require(scope["organization"] == "goodshepherd20" and scope["tenantCode"] == "g201"
            and scope["channel"] == "T01" and matches(scope["candidateSha"], REVISION)
            and all(matches(scope[field], GUID) for field in scope_ids)
            and len({scope[field] for field in scope_ids}) == len(scope_ids))
    require(matches(manifest["ownerId"], GUID) and receipt["readOwnerId"] == manifest["ownerId"]
            and matches(receipt["sourceSha256"], SHA256)
            and matches(receipt["ownerBaselineBeforeSha256"], SHA256)
            and receipt["ownerBaselineBeforeSha256"] == receipt["ownerBaselineAfterSha256"])

    winner = winning_operation(case, manifest["operations"], receipt["attempts"], receipt["unexpectedOperationRows"])

    rows = manifest["rows"]
    for phase in (rows, receipt["before"], receipt["committed"], receipt["replay"], receipt["after"]):
        shape(phase, matrix.keys())
    row_ids = {}
    for name in matrix:
        row = rows[name]
        shape(row, {"id", "cleanup", "ownershipSha256"})
        require(matches(row["id"], GUID) and row["cleanup"] in matrix[name][2]
                and matches(row["ownershipSha256"], SHA256))
        row_ids[name] = row["id"]
    require(len(set(row_ids.values())) == len(matrix)
            and set(row_ids.values()).isdisjoint(scope[field] for field in scope_ids)
            and receipt["replay"] == row_ids)

    if case == INVITE:
        require(winner["contactId"] == row_ids["contact"] and matches(manifest["roleId"], GUID))

    commits = set()
    for name, (status, links, _) in matrix.items():
        committed = receipt["committed"][name]
        role_fields = invite_fields if name == "assignment" else set()
        shape(committed, SNAPSHOT | {"state", "tenantId", "channelId", "eventSha256", "commitSha256", "links",
                                     "ownershipSha256"} | role_fields)
        if role_fields:
            require(committed["roleId"] == manifest["roleId"])
        row_id = row_ids[name]
        snapshot({key: committed[key] for key in SNAPSHOT}, row_id)
        require(committed["state"] == status and committed["tenantId"] == scope["tenantId"]
                and committed["channelId"] == scope["channelId"] and committed["eventSha256"] == winner["eventSha256"]
                and matches(committed["commitSha256"], SHA256)
                and committed["ownershipSha256"] == rows[name]["ownershipSha256"]
                and committed["links"] == {link: row_ids[link] for link in links})
        commits.add(committed["commitSha256"])
        verify_cleanup(case, name, rows[name]["cleanup"], row_id, receipt["before"][name],
                       committed, receipt["after"][name])
    # 草稿建立與 F9 錨定是具名功能，僅證成逐鍵及同操作讀回。兩個決定案例另需同一權威提交。
    require(case == DRAFT or len(commits) == 1)
    return {"case": case, "checkedKeys": len(matrix), "result": "offlineProjectionVerified"}


def winning_operation(case, operations, attempts, operation_rows):
    """核對每次原作業與事件的固定配對，且只允許一個已確認的提交。"""
    expected = {"first", "second"} if case == INVITE else {"original"}
    for record in (operations, attempts, operation_rows):
        shape(record, expected)

    operation_ids, event_digests, contacts, winners = set(), set(), set(), []
    fields = {"id", "eventSha256", "contactId"} if case == INVITE else {"id", "eventSha256"}
    for name in expected:
        operation, attempt = operations[name], attempts[name]
        shape(operation, fields)
        shape(attempt, fields | {"result"})
        require(matches(operation["id"], GUID) and matches(operation["eventSha256"], SHA256)
                and all(attempt[field] == operation[field] for field in fields)
                and attempt["result"] in ("committed", "rejected")
                and type(operation_rows[name]) is int and operation_rows[name] == 0)
        operation_ids.add(operation["id"])
        event_digests.add(operation["eventSha256"])
        if case == INVITE:
            require(matches(operation["contactId"], GUID))
            contacts.add(operation["contactId"])
        if attempt["result"] == "committed":
            winners.append(operation)
    require(len(operation_ids) == len(event_digests) == len(expected) and len(winners) == 1
            and (case != INVITE or len(contacts) == len(expected)))
    return winners[0]


def verify_cleanup(case, name, policy, row_id, before, committed, after):
    """逐鍵核對先前狀態與處置後結果，只允許預定的新列、復原及稽核留存。"""
    existing_case_row = (case == INVITE and name == "invite") or (case == DECISION and name in ("approval", "draft"))
    if existing_case_row or policy == "restore":
        snapshot(before, row_id)
        require(int(before["rowVersion"]) < int(committed["rowVersion"]))
    else:
        require(before is None)

    if policy == "delete":
        require(after is None)
    else:
        snapshot(after, row_id)
        if policy == "retain":
            require(all(after[key] == committed[key] for key in SNAPSHOT))
        else:
            require(after["stateSha256"] == before["stateSha256"]
                    and int(after["rowVersion"]) > int(committed["rowVersion"]))


def main():
    """以穩定結束碼交付輸入指紋，失敗時 stdout 保持空白。"""
    parser = argparse.ArgumentParser(description="比對好牧人 2.0 具名離線回執與精確清冊")
    parser.add_argument("manifest", type=Path)
    parser.add_argument("receipt", type=Path)
    args = parser.parse_args()
    try:
        manifest, manifest_hash = read_receipt(args.manifest)
        receipt, receipt_hash = read_receipt(args.receipt)
        result = verify(manifest, receipt)
    except (OSError, ValueError, RecursionError):
        print("具名離線回執驗證失敗。", file=sys.stderr)
        return 2
    print(json.dumps(dict(result, manifestSha256=manifest_hash, receiptSha256=receipt_hash), sort_keys=True))
    return 0


if __name__ == "__main__":
    sys.exit(main())
