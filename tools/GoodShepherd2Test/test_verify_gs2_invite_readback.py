# 檔案整體說明
# 目的與定位：保護線 C 兩個具名讀回案例及 CR-B-005 同案決定的離線清冊契約。
# 主要功能與流程：以獨立的合成主鍵、事件指紋、雙向關聯及逐鍵前後讀回測試驗證器。
# 逐項注入不同提交、錯教會或頻道、第二勝者、回覆未知、被取代的明選、少讀一鍵及清理殘留。
# 使用邊界與維護：夾具只在單一測試保留，命令測試在獨立暫存目錄寫入兩份輸入並於結束清理。
# 不建立產品 Host、環境租約或資料列。通過只證明驗證器接受完整合成投影並拒絕指定故障。

from copy import deepcopy
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
from uuid import UUID

import verify_gs2_invite_readback as readback


def guid(number):
    """以與驗證器無關的固定測試序號產生不同主鍵。"""
    return str(UUID(int=number))


def fixture(kind):
    """建立合成清冊與獨立基線、提交、重查和清理投影，以明確狀態描述每個案例。"""
    if kind == "invite":
        case = "Invite_ConcurrentRedeem_OneWins_D365"
        states = dict(invite="used", contact="bound", assignment="active-admin", audit="unique")
        links = dict(invite=["contact"], contact=[], assignment=["contact"], audit=["invite", "contact"])
        event_by_attempt = {"first": "a" * 64, "second": "b" * 64}
        attempts = dict(first="committed", second="rejected")
    elif kind == "draft":
        case = "Draft_D365_CreateReadbackCleanup"
        states = dict(draft="pending", approval="pending")
        links = dict(draft=["approval"], approval=["draft"])
        event_by_attempt = {"original": "a" * 64}
        attempts = dict(original="committed")
    else:
        case = "Registration_OriginalDecision_Readback"
        states = dict(draft="completed", approval="approved", contact="bound", audit="unique",
                      menuIntent="persisted")
        links = dict(draft=["approval", "contact"], approval=["draft"], contact=[],
                     audit=["draft", "approval", "contact"], menuIntent=["approval", "contact"])
        event_by_attempt = {"original": "a" * 64}
        attempts = dict(original="committed")
    scope = dict(organization="goodshepherd20", organizationId=guid(1), tenantCode="g201", tenantId=guid(2),
                 channel="T01", channelId=guid(3), runId=guid(4), candidateSha="a" * 40)
    identity = dict(format="gs2-readback-offline-v1", case=case, scope=scope)
    rows = {name: dict(id=guid(index + 10), cleanup="retain" if name == "audit" else "delete",
                       ownershipSha256="3" * 64)
            for index, name in enumerate(states)}
    operations = {name: dict(id=guid(index + 30), eventSha256=digest)
                  for index, (name, digest) in enumerate(event_by_attempt.items())}
    manifest = dict(identity, ownerId=guid(5), operations=operations, rows=rows)
    if kind != "draft":
        rows["contact"]["cleanup"] = "restore"
    if kind == "invite":
        operations["first"]["contactId"] = rows["contact"]["id"]
        operations["second"]["contactId"] = guid(39)
        manifest["roleId"] = guid(40)
    if kind == "decision":
        manifest["selectionVersion"] = "35"

    before = dict.fromkeys(rows)
    if kind != "draft":
        before["invite" if kind == "invite" else "draft"] = dict(rowVersion="10", stateSha256="b" * 64)
    if kind == "decision":
        before["approval"] = dict(rowVersion="11", stateSha256="c" * 64)
    if kind != "draft":
        before["contact"] = dict(rowVersion="12", stateSha256="d" * 64)
    after = dict.fromkeys(rows)
    committed = {}
    for index, (name, state) in enumerate(states.items()):
        committed[name] = dict(id=rows[name]["id"], rowVersion=str(20 + index),
                               stateSha256="e" * 64, state=state,
                               tenantId=scope["tenantId"], channelId=scope["channelId"],
                               eventSha256="a" * 64, commitSha256="f" * 64,
                               links={related: rows[related]["id"] for related in links[name]}, ownershipSha256="3" * 64)
        if before[name] is not None:
            before[name]["id"] = rows[name]["id"]
        if rows[name]["cleanup"] == "restore":
            after[name] = dict(before[name], rowVersion="50")
        elif rows[name]["cleanup"] == "retain":
            after[name] = {key: committed[name][key] for key in ("id", "rowVersion", "stateSha256")}

    if kind == "invite":
        committed["assignment"]["roleId"] = guid(40)
    replay = {name: value["id"] for name, value in committed.items()}
    observed = dict(deepcopy(identity), readOwnerId=guid(5), sourceSha256="1" * 64,
                    ownerBaselineBeforeSha256="2" * 64, ownerBaselineAfterSha256="2" * 64,
                    attempts={name: dict(operations[name], result=result) for name, result in attempts.items()},
                    replay=replay, before=before, committed=committed, after=after,
                    unexpectedOperationRows=dict.fromkeys(event_by_attempt, 0))
    if kind == "decision":
        observed["selectionVersion"] = "35"
    return manifest, observed


class Gs2InviteReadbackTests(unittest.TestCase):
    """從公開驗證入口檢查完整讀回，以及所有關聯與清理都成功才發布摘要。"""

    def test_complete_invite_draft_and_original_decision(self):
        for kind, expected in (("invite", 4), ("draft", 2), ("decision", 5)):
            with self.subTest(kind=kind):
                result = readback.verify(*fixture(kind))
                self.assertEqual(expected, result["checkedKeys"])
                self.assertEqual("offlineProjectionVerified", result["result"])

    def test_invite_fails_if_two_win_or_the_winner_is_unconfirmed(self):
        for outcome in ("committed", "unknown", "wrong-contact", "wrong-role"):
            m, e = fixture("invite")
            if outcome == "wrong-contact":
                m["operations"]["first"]["contactId"] = guid(41)
                e["attempts"]["first"]["contactId"] = guid(41)
            elif outcome == "wrong-role":
                e["committed"]["assignment"]["roleId"] = guid(41)
            else:
                e["attempts"]["second" if outcome == "committed" else "first"]["result"] = outcome
            with self.subTest(outcome=outcome), self.assertRaises(ValueError):
                readback.verify(m, e)

    def test_rejects_partial_or_wrong_commit_even_with_all_primary_keys(self):
        for kind, slot in (("invite", "assignment"), ("decision", "menuIntent")):
            m, e = fixture(kind)
            e["committed"][slot]["commitSha256"] = "0" * 63 + "1"
            with self.subTest(kind=kind), self.assertRaises(ValueError):
                readback.verify(m, e)
            del e["committed"][slot]
            with self.assertRaises(ValueError):
                readback.verify(m, e)

    def test_rejects_other_event_tenant_channel_scope_and_reader(self):
        for field in ("eventSha256", "tenantId", "channelId", "scope", "readOwnerId"):
            m, e = fixture("invite")
            if field == "scope":
                e["scope"]["candidateSha"] = "b" * 40
            elif field == "readOwnerId":
                e[field] = guid(9)
            else:
                e["committed"]["contact"][field] = ("b" * 64 if field == "eventSha256" else guid(9))
            with self.subTest(field=field), self.assertRaises(ValueError):
                readback.verify(m, e)

    def test_draft_requires_creation_baseline_and_both_lookup_directions(self):
        for slot, linked in (("approval", "draft"), ("draft", "approval")):
            m, e = fixture("draft")
            e["committed"][slot]["links"][linked] = guid(999)
            with self.subTest(slot=slot), self.assertRaises(ValueError):
                readback.verify(m, e)
        m, e = fixture("draft")
        e["before"]["draft"] = dict(id=m["rows"]["draft"]["id"], rowVersion="1", stateSha256="3" * 64)
        with self.assertRaises(ValueError):
            readback.verify(m, e)

    def test_rejects_replaced_operation_and_unmatched_row_ownership(self):
        for change in ("operation", "owner"):
            m, e = fixture("decision")
            if change == "operation":
                e["attempts"]["original"]["id"] = guid(51)
            else:
                e["committed"]["draft"]["ownershipSha256"] = "4" * 64
            with self.subTest(change=change), self.assertRaises(ValueError):
                readback.verify(m, e)

    def test_replay_must_return_same_keys_and_selection_version(self):
        for change in ("replay", "selection"):
            m, e = fixture("decision")
            if change == "replay":
                e["replay"]["menuIntent"] = guid(51)
            else:
                e["selectionVersion"] = "36"
            with self.subTest(change=change), self.assertRaises(ValueError):
                readback.verify(m, e)

    def test_cleanup_rejects_missing_key_residue_wrong_restore_and_lost_audit(self):
        for change in ("unread", "row", "operation", "baseline", "restored", "retained"):
            m, e = fixture("invite")
            if change == "unread":
                del e["after"]["invite"]
            elif change == "row":
                e["after"]["invite"] = deepcopy(e["before"]["invite"])
            elif change == "operation":
                e["unexpectedOperationRows"]["second"] = 1
            elif change == "baseline":
                e["ownerBaselineAfterSha256"] = "3" * 64
            elif change == "restored":
                e["after"]["contact"]["stateSha256"] = "3" * 64
            else:
                e["after"]["audit"] = None
            with self.subTest(change=change), self.assertRaises(ValueError):
                readback.verify(m, e)

    def test_rejects_duplicate_primary_key_unapproved_cleanup_and_extra_fields(self):
        for change in ("duplicate", "cleanup", "field", "version"):
            m, e = fixture("invite")
            if change == "duplicate":
                m["rows"]["assignment"]["id"] = m["rows"]["contact"]["id"]
            elif change == "cleanup":
                m["rows"]["contact"]["cleanup"] = "delete"
            elif change == "field":
                e["committed"]["assignment"]["unexpected"] = True
            else:
                e["committed"]["contact"]["rowVersion"] = e["before"]["contact"]["rowVersion"]
            with self.subTest(change=change), self.assertRaises(ValueError):
                readback.verify(m, e)

    def test_cli_fingerprints_raw_inputs_and_rejects_duplicate_deep_and_oversized_json(self):
        with TemporaryDirectory() as temporary:
            m, e = fixture("draft")
            manifest, receipt = [Path(temporary) / name for name in ("manifest.json", "receipt.json")]
            for path, value in ((manifest, m), (receipt, e)):
                path.write_bytes(json.dumps(value).encode("utf-8"))
            args = [sys.executable, readback.__file__, str(manifest), str(receipt)]
            result = subprocess.run(args, capture_output=True, check=True, timeout=15)
            output = json.loads(result.stdout)
            self.assertEqual(sha256(manifest.read_bytes()).hexdigest(), output["manifestSha256"])
            self.assertEqual(sha256(receipt.read_bytes()).hexdigest(), output["receiptSha256"])
            self.assertNotIn(m["scope"]["tenantId"], result.stdout.decode())
            for malformed in (b'{"case":true,"case":false}', b'[' * 60000, b' ' * 65537):
                receipt.write_bytes(malformed)
                result = subprocess.run(args, capture_output=True, check=False, timeout=15)
                self.assertEqual(2, result.returncode)
                self.assertFalse(result.stdout)
