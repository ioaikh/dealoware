# A7 Step 15 — Audit log viewer screen (core admin dashboard)

**Track:** A7 Core admin dashboard build, Core admin at `admin.core.dealoware.com`. Dev Plan Step 15 (audit viewer twin of Step 8).
**Tracker:** this file is the A7 Story of record until GitHub Issues are re-enabled on the repo.
**Type:** UI. Audit log viewer screen for CoreOwner read of the append-only audit table. This Story carries the UI/UX gate (UX1-X09, UXR-D16).

## Owner
- **Accountable:** Chief Developer
- **Implementer:** Senior Developer
- CPM assigned this split for Steps 14 and 15 on 2026-10-05.

## Acceptance criteria (traced from Spec v2.2 through Dev Plan §4 Step 15 and Step 8 and §5)
- AC7 / Spec §10 Access — CoreOwner may read the audit log in admin. No parallel ACL. FieldPolicy applies to any sensitive fields inside snapshots.
- AC7 / Spec §10 Integrity — the audit log cannot be edited or deleted from the Core admin UI or admin API. The viewer renders no edit or delete control.
- AC7 / Spec §10 — rows show time, actor, action, entity type and id, and outcome; a row opens before/after with FieldPolicy-allowed fields only (UX1-X02; UXR-D12 viewer list, UXR-D13 entry detail).
- Relates to Dev Plan Step 8 (audit backend) as its UI twin. The append-only writer, keyed HMAC IP, and same-transaction pairing stay in Step 8.
- Admin page and admin UI asset routes use the `/admin/` prefix (A11 item 8; Chief Security A11 review v0.2 `/workspace/security-out/2026-10-05-a11-admin-core-predeploy-review-v0.md`, sha256 `76e3170b5a1bdb3d8deccdd3173246d2e294b05577cf597900ea40b83530920c`; prior tips `7bc7a3aa…` and `2b596971…` superseded; Architecture route-prefix note r5 `architecture/2026-10-05__ca__architecture__core-admin-route-prefix-note.md`, sha256 `c5e9d232ec67b563de7083dc587fafad4da27d9e59d9760ea496be9c9e3768b7`; prior r4 `b7dc5eca…`, r3 `b079a814…`, r2 `a4fa4351…` and r1 `f03a8c68…` VOID). Architecture QA formal PASS `verification/2026-10-05__sa__verification__core-admin-route-prefix-note.md`, sha256 `a09ea9cce1676581a69d33595a6104bd574fd9c8ed5b6890742adb0c42b607a4`; Security QA CLEAR `verification/2026-10-05__security__verification__core-admin-route-prefix-note-c5e9d232-qa-confirm.md`, sha256 `0cdc9eca92a57aa3919167c91641aa406a4cdd9d263688ad5dce8f30f38bbd30`. Spec path-prefix note v1.2.1 `specs/2026-10-05__spec__spec__core-admin-path-prefix-note.md`, sha256 `60116f1d34aef9a8c2fbe907715e1c197970532d0212e084af0e3bbb86da6709` (prior tips `92b416bc…`, `b7f8515d…`, `1c5c4989…`, `cb477044…` VOID); Security QA PASS `verification/2026-10-05__security__verification__core-admin-path-prefix-note-60116f1d-qa-confirm.md`, sha256 `f706e4bcec5109689f3587d2218a801a8bdc60de156437309b254206a498ee2d`; Spec QA PASS `verification/2026-10-05__spec__verification__core-admin-path-prefix-note.md`, sha256 `3345b184744135dde82ede949c3ede9ef4ed119f3693e02d44fa1e1de1f3d880`. Canonical examples: `/admin/sign-in`, `/admin/sign-in/code`, `/admin/sign-in/recovery`, `/admin/bootstrap`, `/admin/link-expired`, `/admin/setup/authenticator`, `/admin/setup/recovery-codes`, `/admin/reset`, `/admin/reset/sent`, `/admin/reset/confirm`, `/admin/settings/security`, `/admin/`, `/admin/participants`, `/admin/artifacts`, `/admin/negotiations`, `/admin/offers`, `/admin/{type}/{id}`, `/admin/audit`, `/admin/audit/{id}`, POST `/admin/sign-out`. `/health` stays outside `/admin/`. Core API top-level paths on `api.core` are unchanged.
- Admin JSON APIs stay under `/admin/api/…`. Only the signed-out exemption set in the route-prefix note r5 §2 may bypass the session gate; no other `/admin/api/**` path is exempt.

## UX1 findings this Story must satisfy (cite only; do not invent copy)
- Source: `dealoware-kb/ux/2026-10-05__ux__findings__ux1-admin-requirements.md` (approved in UX1 approval; see Sources).
- Relevant findings: UX1-X02 (audit log viewer unspecified and previously unowned — this Story owns the viewer), UX1-X01 (whole-admin screen inventory; audit is one of the missing rows), UX1-X03 (nav includes Audit log).
- Build against Spec §10 Access and Integrity locks that already exist. Viewer columns, filters, and paging wait for Spec (UX1-X02).

## Test-design cases this Story must satisfy (test design §3.5 Step 8 plus TD-ADM-101 step 2)
- `TD-ADM-100`, `TD-ADM-101`, `TD-ADM-102`, `TD-ADM-053`, `TD-ADM-064`, `TD-ADM-150`
- Note: TD-ADM-101 step 2 requires the audit viewer screen (UX1-X02). TD-ADM-100 / 102 stay on the Step 8 writer.

## Gates (in order)
**Before code starts (UI/UX first launch rule): met.** Chief UI/UX approved UX1: [`docs/ux/2026-10-05__ux__approval__ux1-admin-requirements.md`](https://github.com/ioaikh/dealoware/blob/main/docs/ux/2026-10-05__ux__approval__ux1-admin-requirements.md) on main at commit `6c832941360bc61dc013c45d1475c6cfde4dcf8f`, sha256 `15092fc1423f02dc9da19c96e325796eac26a75372108f712c948e9f9cffcfe3`. UI/UX QA PASS on main: [`docs/verification/2026-10-05__ux-qa__verification__ux1-admin-requirements.md`](https://github.com/ioaikh/dealoware/blob/main/docs/verification/2026-10-05__ux-qa__verification__ux1-admin-requirements.md) at commit `6c832941360bc61dc013c45d1475c6cfde4dcf8f`, sha256 `6a37563d8c688b20325a8f2336c4c576bd8ecd59259c4b9c4b157f577b7452bd` (that PASS was written against approval `6247be65…` and releases Steps 8, 11, 14 and 15).

**At PR review:**
1. **Dev Code QA PASS file** under `docs/verification/` (Code QA names it; prior Story pattern `YYYY-MM-DD__sd__verification__<story>.md`). Test design §5: P0 API/integration cases for the mapped TD-ADM IDs are green.
2. **Security PASS file** under `docs/verification/` (prior SD-step pattern `YYYY-MM-DD__security__verification__<story>-sd-qa-confirm.md`).
3. **Chief UI/UX approval plus a UI/UX QA PASS file** on the built UI, under `docs/verification/`.
4. **Bot Manager merges.**

Deploy waits for the owner's OK via Bot Manager.

## Active holds
- Merge waits for the Dev Code QA PASS file.
- Merge waits for the Security PASS file.
- Bot Manager does the merge, and only after the PASS files above exist.
- Deploy waits for the owner's OK via Bot Manager.
- Merge waits for the Chief Docs PR(s) that land KB-only cites on main: no Docs PR yet for `verification/2026-10-05__security__verification__core-admin-route-prefix-note-c5e9d232-qa-confirm.md` (`0cdc9eca…`); `ux/2026-10-05__ux__addendum__ux1-admin-ui-requirements.md` (`1a6295ac…`); `verification/2026-10-05__spec__verification__core-admin-path-prefix-note.md` (`3345b184…`); `ux/2026-10-05__ux__findings__ux1-admin-requirements.md` (`4b612834…`); `specs/2026-10-05__spec__spec__core-admin-path-prefix-note.md` (`60116f1d…`); `/workspace/security-out/2026-10-05-a11-admin-core-predeploy-review-v0.md` (`76e3170b…`); `qa/2026-10-05__qa__test-design__core-admin-dashboard.md (prior tip on main at 41677bb3)` (`8df39255…`); `verification/2026-10-05__sa__verification__core-admin-route-prefix-note.md` (`a09ea9cc…`); `architecture/2026-10-05__ca__architecture__core-admin-route-prefix-note.md` (`c5e9d232…`); `verification/2026-10-05__security__verification__core-admin-path-prefix-note-60116f1d-qa-confirm.md` (`f706e4bc…`); `ux/2026-10-05__ux__redlines__ux1-routing.md` (`fde55fba…`).
- Spec still has to lock the viewer columns, filters, and paging (UX1-X02, UXR-D12).
- Whether 'search on every table' applies to the audit viewer waits for Spec (UX1-X02, UXR-D12).
- Step 15 keeps its own Story gate (UXR-D12, D13, D16) at PR review.

## Out of scope (Dev Plan Step 12 and §7)
- Any edit or delete control on the audit log.
- Charts or warehouse views of audit data.

## Rules
- Core admin host only: `admin.core.dealoware.com`. Platform hosts are not Core.
- No password values anywhere: code, fixtures, README, chat, or commit history. Use env placeholders only.
- No AWS account details, account IDs, ARNs, region, SES identity, Turnstile keys, or HMAC key values in code, docs, or PRs.
- Headless UI cases are required in CI on every PR that touches admin UI files (UX1-X08, UXR-D15). Decision `qa/2026-10-05__qa__decision__ux1-x08-headless-ui-ci.md`, sha256 `0b8d93211d925a2728d31e3107ee554cf24e7aa3002533332acf55f148316c0e` (on main at `6c832941`).

## Sources
- Dev Plan: [`docs/plans/2026-10-05__devplan__plan__core-admin-dashboard.md`](https://github.com/ioaikh/dealoware/blob/main/docs/plans/2026-10-05__devplan__plan__core-admin-dashboard.md) on main at commit `6c832941360bc61dc013c45d1475c6cfde4dcf8f`, sha256 `b3788114b4ab890a8117158807773d3e5f8fe84bec4ee0f2f0f0d5df03014a58`; §4 Step 15 and Step 8, §5, §6, §7, §10.
- Dev Plan QA PASS on tip `b3788114…`: [`docs/verification/2026-10-05__devplan__verification__core-admin-dashboard-ux-cite-fix.md`](https://github.com/ioaikh/dealoware/blob/main/docs/verification/2026-10-05__devplan__verification__core-admin-dashboard-ux-cite-fix.md), sha256 `f152aed44bdd59dbebd0f3b955ddfd961aad7b03c283b0e9c71ffaaed94654dc` (on main at `6c832941360bc61dc013c45d1475c6cfde4dcf8f`). Steps 7 and 9 amendment QA PASS also on main: [`docs/verification/2026-10-05__devplan__verification__core-admin-dashboard-steps-7-9-amend.md`](https://github.com/ioaikh/dealoware/blob/main/docs/verification/2026-10-05__devplan__verification__core-admin-dashboard-steps-7-9-amend.md), sha256 `a601577dbe51a6d012ac05f7907f473b7a204e6b32e79cd81bc30e2493ab3a2a`.
- Security QA on tip `b3788114…`: [`docs/verification/2026-10-05__security__verification__core-admin-dashboard-devplan-b3788114-qa-confirm.md`](https://github.com/ioaikh/dealoware/blob/main/docs/verification/2026-10-05__security__verification__core-admin-dashboard-devplan-b3788114-qa-confirm.md), sha256 `640b84adba884d9ae4de9299e0e7da97d5bd2749da3ff82385f44eb1cd8a0b55` (on main at `6c832941360bc61dc013c45d1475c6cfde4dcf8f`). Prior tip `41928cbe…` Security re-check also on main: [`docs/verification/2026-10-05__security__verification__core-admin-dashboard-devplan-41928cbe-qa-confirm.md`](https://github.com/ioaikh/dealoware/blob/main/docs/verification/2026-10-05__security__verification__core-admin-dashboard-devplan-41928cbe-qa-confirm.md), sha256 `4d1970ba4caf2efa29e4d40415ffde30dcbe2bdb622c656ea008a43eb87b9090`.
- Spec v2.2: [`docs/specs/2026-10-05__spec__spec__core-admin-dashboard.md`](https://github.com/ioaikh/dealoware/blob/main/docs/specs/2026-10-05__spec__spec__core-admin-dashboard.md), sha256 `25f2647767efe91b3638a90309e92451e0ae60bc861fce8177d5ed9bc4cf2e51`.
- Test design on main (A6 pin): [`docs/qa/2026-10-05__qa__test-design__core-admin-dashboard.md`](https://github.com/ioaikh/dealoware/blob/main/docs/qa/2026-10-05__qa__test-design__core-admin-dashboard.md) at commit `41677bb3a01188e4cc18054e3fc7765bda992278`, sha256 `8df392554ed887322bd7dc3f6633933bca26209c3bcfbb29321bf055f89814c9`.
- Test design r5 (current): [`docs/qa/2026-10-05__qa__test-design__core-admin-dashboard.md`](https://github.com/ioaikh/dealoware/blob/main/docs/qa/2026-10-05__qa__test-design__core-admin-dashboard.md) on main at commit `6c832941360bc61dc013c45d1475c6cfde4dcf8f`, sha256 `7bb1dd3b24a630dfca10c3b96969aa1f7d4815108d83fbc497475e1a1864a26f`. Test design QA PASS: [`docs/qa/2026-10-05__qa__productqa-verify__test-design-core-admin-r5-condition3.md`](https://github.com/ioaikh/dealoware/blob/main/docs/qa/2026-10-05__qa__productqa-verify__test-design-core-admin-r5-condition3.md) on main at commit `6c832941360bc61dc013c45d1475c6cfde4dcf8f`, sha256 `7a2e06a4bb05f270ad4a9d97764f6d260cc2ebe17b6819c5538b129e64a44a30`.
- Prior Test design QA PASS on the main pin: [`docs/qa/2026-10-05__qa__productqa-verify__test-design-core-admin-ux1-a16-final-cites.md`](https://github.com/ioaikh/dealoware/blob/main/docs/qa/2026-10-05__qa__productqa-verify__test-design-core-admin-ux1-a16-final-cites.md), sha256 `1d086eb000ab596125d07716465f57e4124dd6c80fea06c9a4659ef5ceb42548`.
- Security Dev Plan-step checklist pts 1–14: [`docs/verification/2026-10-05__security__verification__core-admin-dashboard-devplan-checklist.md`](https://github.com/ioaikh/dealoware/blob/main/docs/verification/2026-10-05__security__verification__core-admin-dashboard-devplan-checklist.md).
- UX1 findings: `dealoware-kb/ux/2026-10-05__ux__findings__ux1-admin-requirements.md`, approved at sha256 `8efb1d30` per the UX1 approval; the current file `4b612834bb5b0d79f37fb0e3ba7419734707b62aafe359b29d11ccf6486fd791` carries the condition 2 follow-up (UI/UX QA PASS).
- UX1 UI requirements addendum (approved): `dealoware-kb/ux/2026-10-05__ux__addendum__ux1-admin-ui-requirements.md`, sha256 `599d6a182fe1f894352a91afe1774f9f6334599bb5c10eb10e07d0ac0509b799` (the version the UX1 approval names); current tip sha256 `1a6295ac8a4ca9a7fe5df2e5570f0c42137115672830a17a91ad77473c4f0f8f` (prior `37421720…` / `fee43d44…`). Routing: `dealoware-kb/ux/2026-10-05__ux__redlines__ux1-routing.md`, sha256 `fde55fbae19ee3a0f97d27734f902ba3694cb2d6e4f7cd42a2742e0ec0854b4d`.
- UX1 approval (Chief UI/UX): [`docs/ux/2026-10-05__ux__approval__ux1-admin-requirements.md`](https://github.com/ioaikh/dealoware/blob/main/docs/ux/2026-10-05__ux__approval__ux1-admin-requirements.md) on main at commit `6c832941360bc61dc013c45d1475c6cfde4dcf8f`, sha256 `15092fc1423f02dc9da19c96e325796eac26a75372108f712c948e9f9cffcfe3`.
- UI/UX QA PASS (UX1): [`docs/verification/2026-10-05__ux-qa__verification__ux1-admin-requirements.md`](https://github.com/ioaikh/dealoware/blob/main/docs/verification/2026-10-05__ux-qa__verification__ux1-admin-requirements.md) on main at commit `6c832941360bc61dc013c45d1475c6cfde4dcf8f`, sha256 `6a37563d8c688b20325a8f2336c4c576bd8ecd59259c4b9c4b157f577b7452bd` (written against approval `6247be65…`; releases Steps 8, 11, 14 and 15).
- `/admin/` route prefix (A11 item 8): Chief Security A11 review v0.2 `/workspace/security-out/2026-10-05-a11-admin-core-predeploy-review-v0.md`, sha256 `76e3170b5a1bdb3d8deccdd3173246d2e294b05577cf597900ea40b83530920c` (prior `2b596971…` superseded); Architecture note r5 sha256 `c5e9d232…` (prior r4 `b7dc5eca…` and r3 `b079a814…` VOID); Arch QA formal PASS `a09ea9cc…`; Security QA CLEAR `0cdc9eca…`. Spec path-prefix note v1.2.1 sha256 `60116f1d…`; Spec QA PASS `3345b184…`; Security QA PASS `f706e4bc…` (prior `92b416bc…` VOID).
- UX1 approval condition 3 is met: UI/UX QA cross-check `docs/verification/2026-10-05__ux-qa__verification__test-design-r5-ui-coverage.md` on main at commit `6c832941360bc61dc013c45d1475c6cfde4dcf8f`, sha256 `9fdc4cd72ce1482354b2b28ecce047c9e8ad6b68b18cd0200c41fbd319445e9d`; Chief UI/UX record `docs/ux/2026-10-05__ux__approval__ux1-condition3-met-and-checklist-accepted.md` on main at the same commit, sha256 `04a88358a8b853ff9e1dd382c08262d2ef6b1799b6bb554df977f2dc4f9aa282`.
