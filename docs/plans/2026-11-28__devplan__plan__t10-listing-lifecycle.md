# T10 — Implementation plan: listing lifecycle

| Field | Value |
|-------|-------|
| Task | T10 of the General Plan, version 8 (Stage 1) |
| Date | 2026-11-28 |
| Implements | The [T10 specification](../specs/2026-11-28__spec__spec__t10-listing-lifecycle.md), sections 3 to 14 |
| Follows | The specification, which follows the [T10 architecture step](../architecture/2026-11-28__sa__architecture__t10-listing-lifecycle.md) |
| Pieces | **T10a, T10b, T10c, T10d**, built and merged in this order |
| Release | A separate step after the last piece merges, with the owner's recorded OK (section 7) |
| Where it is kept | In the public engine repository, by General Plan rule 6. The private plan documents are cited by name, version and item or section number only. |

"Spec §n" below means section n of the T10 specification. Test numbers (T10-nn) are the spec's, section 14.

## 1. How every piece runs

0. **The owner's two answers** (architecture step, section 8.2). Both were given on 29 November 2026: yes to each recommended answer. The plan below follows them, and they change nothing that is built. Question 1 was needed before T10 closes, and question 2 before the T10 release.
1. **A fresh branch from `main`**, after the previous piece has merged. No piece starts before the one before it has passed (General Plan rule 4).
2. **Tests first.** The tests listed for the piece are written before the code, and seen to fail on `main`.
3. **One pull request per piece.** A builder writes the change. A second agent checks it against the spec sections the piece names and tries to break it. That agent took no part in writing it. Findings are fixed with a test each, and reviewed again.
4. **CI is the test run.** All of these must pass: the main test job (SQLite), the PostgreSQL job, the database-change check, the image build, the upgrade rehearsal from the last release and the new-database rehearsal (`.github/workflows/ci.yml`).
5. **The PostgreSQL job runs only the classes its filter names** (`.github/workflows/ci.yml:137-141`: the step name is at 137, the filter at 141). A race test left out of the filter is skipped without failing (`tests/Dealoware.Api.Tests/PostgresOnlyFactAttribute.cs:3-10`). So every new race class is named `ListingRace...`, and the first piece adds `FullyQualifiedName~ListingRace` to the filter once. A piece that adds another class that must run on PostgreSQL adds its name too.
6. **Migrations only add** (spec §10). One migration per piece that needs one. `BaselineSchema` is not edited. The model snapshot (EF Core's record of the expected schema) is updated with each migration.
7. **A verification record per piece**, in `docs/verification/`, in the form of the T09 records (`docs/verification/2026-11-27__qa__verification__t09b-monitoring.md`): scope, branch, what was built, tests run on SQLite and on PostgreSQL, review findings and fixes, what is not done. `<date>` in the names below is the day the record is written.
8. **No deployment.** Merging a piece does not release it. Production waits for section 7.

## 2. T10a — schema, statuses, kind, category, location, the search filter and the start check

**Goal.** A listing has a status, a kind, a category and a structured location. The move table exists. Search shows only Active listings. A negotiation can only start on an Active listing.

**Spec sections.** §3, §4, §6.4, §9.2 and §9.3 (except `contentVersion`), §10 (the T10a rows), §11.3 (the start row), §13.

**Branch.** `claude/t10a-listing-status`.

### Files touched

| File | Change |
|------|--------|
| `src/Dealoware.Domain/Artifacts/ListingStatus.cs` (new) | Active 0, Paused 1, Held 2, Reserved 3, Completed 4, and Removed, which is never stored |
| `src/Dealoware.Domain/Artifacts/ListingMoves.cs` (new) | The 12 allowed moves of spec §4.2, and one question: is this move allowed? |
| `src/Dealoware.Domain/Artifacts/ListingKind.cs`, `ListingCategories.cs`, `UsStates.cs` (new) | Single 0 and repeatable 1; the six category keys and the default; the 51 state codes |
| `src/Dealoware.Domain/Artifacts/Artifact.cs` | Status, kind, category and the three location parts. A status read that reports Removed when `DeletedAt` is set (`src/Dealoware.Domain/Artifacts/Artifact.cs:56-59`). The create sets the defaults (`src/Dealoware.Domain/Artifacts/Artifact.cs:68-96`). One internal move method that every later status change goes through. |
| `src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs` | The six columns, with database defaults for Status, Kind and Category (spec §10) |
| `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs` | Search adds "Status is Active" to its filter (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:78-79`). A claim for the start call (spec §11.3). |
| `src/Dealoware.Domain/Artifacts/IArtifactRepository.cs` | The claim's signature |
| `src/Dealoware.Infrastructure/Persistence/EngineUnitOfWork.cs` (new) | One transaction for an engine write: begin, run, save, commit, or roll back. Modelled on `src/Dealoware.Infrastructure/Admin/AdminAuditUnitOfWork.cs:28-55`, without audit rows. Registered beside the repositories (`src/Dealoware.Infrastructure/DependencyInjection.cs:77-81`). |
| `src/Dealoware.Application/Artifacts/Dtos/CreateArtifactRequest.cs` | `kind`, `category`, `location`, all optional |
| `src/Dealoware.Application/Artifacts/Dtos/ArtifactResponse.cs` | `version`, `status`, `kind`, `category`, `location` |
| `src/Dealoware.Application/Artifacts/Mapping/ArtifactMapper.cs` | Map the new fields both ways (`src/Dealoware.Application/Artifacts/Mapping/ArtifactMapper.cs:8-75`). The search answer is not changed (`:87-118`). |
| `src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs` | The checks and messages of spec §3.5 |
| `src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs` | `ETag` on create and read (`src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:83-84`, `:111-112`) |
| `src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs` | The start call, after its existing checks (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:106-139`), stores the negotiation in one transaction whose first statement claims the listing as Active. 409 with the spec's reason when the claim fails on a listing that is still there; 404 when it is gone. |
| `src/Dealoware.Infrastructure/Persistence/Migrations/<time>_ListingStatusKindCategoryLocation.cs` and the model snapshot | The migration |
| `.github/workflows/ci.yml` | Adds `FullyQualifiedName~ListingRace` and `FullyQualifiedName~ListingMigrationTests` to the PostgreSQL job's filter (`.github/workflows/ci.yml:141`) |

### Migration

`<time>_ListingStatusKindCategoryLocation`: adds `Artifacts.Status` (integer, not null, default 0), `Artifacts.Kind` (integer, not null, default 0), `Artifacts.Category` (text up to 32, not null, default `'other'`), and `Artifacts.LocationState`, `LocationCity`, `LocationZip` (nullable). No index: indexes are T11's.

### Tests to write first

| Tests | Class |
|-------|-------|
| T10-01 (without the content version, which T10b adds and checks), T10-02, T10-03, T10-06 and T10-07 (the parts without pause and removal: other statuses are set directly in the database) | `ListingStatusTests` |
| T10-05 | `ListingMovesTests` |
| T10-18 (the part without resume) | `ListingStartTests` |
| The start against a status change: a raw transaction sets Paused and holds the row; the start waits, then 409 when it commits; and the reverse order (**PG**) | `ListingRaceStartTests` |
| T10-38, T10-39, T10-41 for this migration | `ListingMigrationTests`, and the existing `ReleaseMigrationRulesTests` |
| T10-43 so far | the existing classes |

### Review

The reviewer checks, at least:

- that each default is the same in the domain, in the model and in the database, so the previous release's inserts get Active, single and `other`;
- that the claim is the first statement of the start's transaction, and that nothing else stops a start on a non-Active listing from being stored;
- that search still leaves out removed listings and now leaves out every status but Active;
- that no answer field was renamed and the search answer did not change;
- that the start's refusal does not name the listing's status (the caller is often not the owner), and that a removed listing is still 404 to the caller;
- that nothing was added to `BaselineSchema` or to the frozen baseline lists.

**Verification record.** `docs/verification/<date>__qa__verification__t10a-listing-status.md`.

**Done when.** The tests above pass on SQLite and on PostgreSQL, the upgrade rehearsal passes, and the pull request is merged.

## 3. T10b — the owner's edit, the content counter, the offer's version and race safety

**Goal.** The owner edits a listing with `If-Match`. A material change cancels the open offers. Each new offer records the content version. No race lets an accepted offer be overwritten, or an offer made against old content survive.

**Spec sections.** §5, §9 (edit, place and counter rows; `contentVersion`), §10 (the T10b rows, and the T10b rows of §10.1), §11.

**Branch.** `claude/t10b-owner-edit`.

### Files touched

| File | Change |
|------|--------|
| `src/Dealoware.Domain/Artifacts/Artifact.cs` | `ContentVersion`. A replace that compares old and new content by the rules of spec §5.5, moves `Version` and `UpdatedAt` (`src/Dealoware.Domain/Artifacts/Artifact.cs:108-115`), moves `ContentVersion` on a material change, and keeps the owner and the status. "Can be edited" is true for Active, Paused and Held. |
| `src/Dealoware.Domain/Artifacts/ListingContent.cs` (new) | The comparison of spec §5.4 and §5.5, in one place, with the list of material fields: entities, properties and time periods as multisets sorted by a fixed key, facts and free-text locations in order, values by currency, amounts rounded to 4 decimal places |
| `src/Dealoware.Domain/Negotiations/Offer.cs` | `ArtifactVersion`, set when the offer is made (`src/Dealoware.Domain/Negotiations/Offer.cs:78-129`) |
| `src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs`, `OfferEntityConfiguration.cs` | The two columns |
| `src/Dealoware.Domain/Negotiations/IOfferRepository.cs`, `src/Dealoware.Infrastructure/Persistence/OfferRepository.cs` | "Cancel the open offers of a listing": one conditional update that changes only offers still Open and not deleted, in the listing's negotiations, and moves each one's `Version` and `UpdatedAt`. It returns how many it changed. |
| `src/Dealoware.Domain/Artifacts/IArtifactRepository.cs`, `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs` | The claims for the edit and for placing an offer or countering (spec §11.3), written as the admin code writes its claims (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:384-391`). The replace of a listing's content rows deletes the old rows with an explicit delete on `SubjectEntities`, `ArtifactValues` and `TimePeriods` (spec §10.1); `EntityProperties` go by cascade. |
| `src/Dealoware.Infrastructure/Persistence/DatabaseCheck.cs` | The four content tables in `HardDeleteTables` (`:117-126`). The parent cut counts a content row only while its listing has not changed since the cutoff, with the filter the known-record query uses (`:285`). The comment at `:129-135` is corrected. The output's shape does not change (spec §10.1). |
| `tests/Dealoware.Api.Tests/DatabaseCheckPostgresTests.cs`, `DatabaseCheckCommandTests.cs` | T10-44, and the one changed expectation of spec §10.1 |
| `src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs` | The three rules of spec §5.9 |
| `src/Dealoware.Application/Artifacts/Dtos/ArtifactResponse.cs`, `Mapping/ArtifactMapper.cs` | `contentVersion` |
| `src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs` | `PUT /artifacts/{id}`. In order: sign-in, `If-Match` present (428) and well formed (400), body valid (400), the listing is the caller's (404), the version matches (409), the status allows an edit (409). Then one transaction: claim the listing, cancel the open offers if the change is material, save, commit. The edit has its own `If-Match` reader (spec §5.2): the admin reader's rules for a missing or malformed header (`src/Dealoware.Api/Admin/AdminEditToken.cs:106-121`), but the shape 1 to 10 digits, read as an unsigned whole number; a number above the largest version is 400. The admin reader is not reused, because its shape would refuse `"3"` (`src/Dealoware.Api/Admin/AdminEditToken.cs:122-123`, `:175-176`). |
| `src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs` | Placing an offer (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:174-233`) reads the listing's content version, then stores the offer in one transaction whose first statement claims the listing at that content version, and records it on the offer. A claim that matches nothing returns 0, so the code throws `DbUpdateConcurrencyException` inside the engine transaction: the transaction rolls back and the middleware answers 409 (`src/Dealoware.Api/Endpoints/EngineWriteConflictMiddleware.cs:34`, `:51-61`). |
| `src/Dealoware.Api/Endpoints/OfferEndpoints.cs` | Countering does the same (`src/Dealoware.Api/Endpoints/OfferEndpoints.cs:239-312`). Accept, decline and the reads do not change. |
| `src/Dealoware.Api/Endpoints/EngineWriteConflictMiddleware.cs` | Its comment says the engine's own actions never move `Version` (`src/Dealoware.Api/Endpoints/EngineWriteConflictMiddleware.cs:11-19`). After T10 the owner's listing writes do. The comment is corrected; the code does not change. |
| `src/Dealoware.Infrastructure/Persistence/Migrations/<time>_ListingContentVersion.cs` and the model snapshot | The migration |
| `.github/workflows/ci.yml` | Adds `FullyQualifiedName~ListingEditTests` to the PostgreSQL job's filter (`.github/workflows/ci.yml:141`). `DatabaseCheckPostgresTests` is already in it. |

### Migration

`<time>_ListingContentVersion`: adds `Artifacts.ContentVersion` (the type of `Version`, not null, default 0) and `Offers.ArtifactVersion` (the type of `Version`, nullable).

### Tests to write first

| Tests | Class |
|-------|-------|
| T10-04 and T10-13 (also on **PG**), T10-08 to T10-16 (T10-14 without its pause-and-resume clause, which T10c runs), and the content-version part of T10-01 | `ListingEditTests` (added to the PostgreSQL filter for T10-04 and T10-13) |
| T10-29, T10-30, T10-31, T10-37, and from T10-35 the owner edit against an admin edit (**PG** for the live placements) | `ListingRaceEditTests` |
| T10-38, T10-39, T10-41 for this migration | `ListingMigrationTests` |
| T10-44 (**PG**), and the scan and list tests of T10-42 and T10-43 for the four content tables | `DatabaseCheckPostgresTests`, `DatabaseCheckCommandTests` |
| A test that the material-edit cancel changes only status, version and time of last change on each offer, byte for byte, in the manner of `tests/Dealoware.Api.Tests/AdminOfferHistoryTests.cs` | part of `ListingEditTests` (T10-12) |

The race tests use the placements of `tests/Dealoware.Api.Tests/AdminEditApiTests.Races.cs`: between read and write, inside the write at a wrapped point (spec §2), and both live on PostgreSQL with one holding the row and the other seen to wait.

### Review

This is the piece where a mistake is most costly. The reviewer tries to break it, at least by:

- getting an Accepted offer to end up Cancelled, in any order of edit and accept;
- getting an Open offer with an old content version to survive a material edit, by placing or countering at every point of the edit;
- finding any write that saves an offer or a negotiation through a copy loaded before the claim;
- checking that every cancel moves the offer's `Version`, so a party action that loaded it earlier fails with 409;
- checking that the edit's comparison matches spec §5.4 and §5.5 field by field, that a field that is not material never cancels, and that the answer does not depend on the order the database returns rows in or on which database runs it;
- checking that the owner cannot be changed, and that a Held listing stays Held;
- checking that the edit answers 404 to anyone but the owner before any 409, so that no reason tells a non-owner a listing's status;
- checking that the database check still finds a bad copy, and that the restore test's input keeps its shape (spec §10.1);
- checking that the existing admin race tests still pass unchanged.

**Verification record.** `docs/verification/<date>__qa__verification__t10b-owner-edit.md`.

**Done when.** The tests above pass on SQLite and on PostgreSQL, the existing admin race tests still pass, and the pull request is merged.

## 4. T10c — pause, resume and remove

**Goal.** The owner pauses, resumes and removes a listing. Removal closes the open negotiations and cancels their open offers, in one transaction.

**Spec sections.** §6, §9 (pause, resume and remove rows), §11 (removal rows).

**Branch.** `claude/t10c-pause-resume-remove`.

### Files touched

| File | Change |
|------|--------|
| `src/Dealoware.Domain/Artifacts/Artifact.cs` | Pause and resume through the move table. Each returns false and changes nothing when the move is not allowed, and moves `Version` and `UpdatedAt` when it is. Removal uses the existing soft delete (`src/Dealoware.Domain/Artifacts/Artifact.cs:117-133`). |
| `src/Dealoware.Domain/Negotiations/INegotiationRepository.cs`, `src/Dealoware.Infrastructure/Persistence/NegotiationRepository.cs` | "End the open negotiations of a listing": conditional updates that change only negotiations still Open and not deleted. A negotiation past its end time becomes Expired, the others Closed (spec §6.3). Each moves `Version` and `UpdatedAt`. The interface has no query by listing today (`src/Dealoware.Domain/Negotiations/INegotiationRepository.cs:6-39`); the index on the negotiation's listing exists (`src/Dealoware.Infrastructure/Persistence/NegotiationEntityConfiguration.cs:50`). |
| `src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs` | `POST /artifacts/{id}/pause`, `POST /artifacts/{id}/resume`, `DELETE /artifacts/{id}`. The removal's transaction, in this order: claim the listing, end the open negotiations, cancel their open offers (T10b's method), soft-delete the listing, commit (spec §11.2, R6). |

No migration.

### Tests to write first

| Tests | Class |
|-------|-------|
| T10-17, T10-19, T10-20, T10-21, T10-22; the rest of T10-06, T10-07 and T10-18 (with pause, resume and removal through the real calls); T10-14's clause that pause and resume leave the content version as it was | `ListingPauseRemoveTests` |
| T10-32, T10-33, T10-34, T10-37 (for T10-32), and from T10-35 the owner edit against the owner pause and the owner removal against an admin delete | `ListingRaceRemoveTests` |

T10-21 makes a fault happen between the end of the negotiations and the commit, with a test hook in the database layer that throws at a chosen point, as the admin race tests do, and checks that nothing changed.

### Review

The reviewer checks, at least:

- that no Open offer and no Open negotiation can remain on a removed listing, in any order of removal and party action;
- that an accept that committed first still stands after a removal;
- that negotiations already Closed or Expired, and offers in any status but Open, are not touched;
- that the set-based end of a negotiation gives the same statuses as closing it through the domain (`src/Dealoware.Domain/Negotiations/Negotiation.cs:200-214`), plus the moved versions and times that the domain close does not set (spec §6.3);
- that pause, resume and remove answer 404 to anyone but the owner, before any 409, so that no reason tells a non-owner a listing's status;
- that pause and resume touch no offer, no negotiation and not the content version;
- that offers, counters, declines, accepts and closes still work on a paused listing.

**Verification record.** `docs/verification/<date>__qa__verification__t10c-pause-resume-remove.md`.

**Done when.** The tests above pass on SQLite and on PostgreSQL, and the pull request is merged.

## 5. T10d — the listing limit, the settings table, and the admin setting and override

**Goal.** Creating a listing is refused at the limit. The limit is an engine setting, edited in the admin console, with a per-participant override. Every change is in the audit log.

**Spec sections.** §7, §8, §9 (the create row), §10 (the T10d rows, and the T10d rows of §10.1), §11.3 (the create row).

**Branch.** `claude/t10d-listing-limit`.

E1.7 is a *Should* item. T10a to T10c do not depend on T10d, but they do not close T10 without it:

- Holding T10d back needs the owner's recorded agreement (HLS version 9, "How to read the items").
- A6 is not a *Should* item. Its listing-limit part goes with E1.7 only inside that agreement.
- While T10d is held back, T10 is not closed. Either T10d merges later, or E1.7 and the A6 listing-limit part move to a new General Plan task (General Plan rule 3) before T10 closes.
- With that agreement, the release (section 7) may go out without T10d.

### Files touched

| File | Change |
|------|--------|
| `src/Dealoware.Domain/Settings/EngineSetting.cs` (new) | The record of spec §8.1, with its edit (moves `Version` and `UpdatedAt`), and the listing-limit key, default and bounds |
| `src/Dealoware.Infrastructure/Persistence/EngineSettingEntityConfiguration.cs` (new) | The table, the unique index on `Key`, `Version` as concurrency token, and the seeded listing-limit row |
| `src/Dealoware.Infrastructure/Persistence/DealowareDbContext.cs` | The new set and its configuration (beside `src/Dealoware.Infrastructure/Persistence/DealowareDbContext.cs:94-98` and `:179`), with the "incremental after the frozen stamp" note the other new tables carry |
| `src/Dealoware.Infrastructure/Persistence/DatabaseTableGrants.cs` | `EngineSettings` in `MayChange` (`src/Dealoware.Infrastructure/Persistence/DatabaseTableGrants.cs:27-59`) |
| `src/Dealoware.Infrastructure/Persistence/DatabaseCheck.cs` | `["EngineSettings"] = null` in `CreatedColumns` (`:44-78`) and `["EngineSettings"] = ["UpdatedAt"]` in `ChangedColumns` (`:86-109`) (spec §10.1) |
| `tests/Dealoware.Api.Tests/DatabaseCheckCommandTests.cs` | `EngineSettings` in the pinned list of tables that cannot be cut by time (`tests/Dealoware.Api.Tests/DatabaseCheckCommandTests.cs:141-143`) |
| `src/Dealoware.Infrastructure/Persistence/SqliteDateTimeOffsetRewrite.cs` | `("EngineSettings", "UpdatedAt")` in `Columns`, in its sorted place (`:23-89`) |
| `src/Dealoware.Domain/Participants/Participant.cs`, `src/Dealoware.Infrastructure/Persistence/ParticipantEntityConfiguration.cs` | `ListingLimitOverride`, nullable, with its edit |
| `src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs` | The create (`src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:52-85`) runs in one transaction: claim the owner's participant row while it is active and not deleted (401 if the claim matches nothing), count (spec §7.1), compare with the override or the setting, store or refuse with 409 |
| `src/Dealoware.Domain/FieldAcl/FieldClass.cs`, `FieldPolicy.cs` | `EngineSettingValue` and `ParticipantListingLimit`, registered (`src/Dealoware.Domain/FieldAcl/FieldPolicy.cs:23-46`), with Core owner rules (`:80-127`) |
| `src/Dealoware.Api/Admin/AdminEngineSettingsEndpoints.cs` (new) | `GET` and `PATCH /admin/api/settings/engine/listing-limit`, in the admin edit pattern: `If-Match`, the claim, one audit row in the same transaction (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:967-1008`; `src/Dealoware.Infrastructure/Admin/AdminAuditUnitOfWork.cs:28-55`) |
| `src/Dealoware.Api/Admin/AdminEngineSettingsPage.cs` (new), `AdminConsoleCopy.cs`, `AdminEditCopy.cs` | Screen S-E1 at `/admin/settings/engine`, and its texts |
| `src/Dealoware.Api/Admin/AdminSignedInPage.cs` | The nav entry (`src/Dealoware.Api/Admin/AdminSignedInPage.cs:106-116`) |
| `src/Dealoware.Api/Admin/AdminEditToken.cs` | A token for a setting. The participant token is not changed (spec §8.4). |
| `src/Dealoware.Api/Admin/AdminEditEndpoints.cs` | The key `listingLimitOverride` (beside `:108-112`) and its value check. The participant's claim is not changed: every admin write moves the participant's `Version` (`:223`), which the claim already checks (`:233-241`). |
| `src/Dealoware.Api/Admin/AdminReadProjection.cs` | The override on the participant's detail only (`src/Dealoware.Api/Admin/AdminReadProjection.cs:88-118`) |
| `src/Dealoware.Api/Admin/AdminEditPage.cs` | The override field on the participant edit page (screen S-B6) |
| `src/Dealoware.Api/Admin/AdminAuditPages.cs` | The record type `EngineSetting`, linked to the settings page (`src/Dealoware.Api/Admin/AdminAuditPages.cs:193-201`) |
| `src/Dealoware.Api/Program.cs` | Maps the new admin endpoints, beside the other admin maps (`src/Dealoware.Api/Program.cs:435-443`) |
| `tests/Dealoware.Api.Tests/AdminRouteTable.cs` | One page row and two API rows; screen S-E1 in the screen list |
| `tests/Dealoware.Api.Tests/AdminOfferHistoryTests*.cs` | The two new admin writes, and their refused versions |
| `docs/product/2026-11-26__product__guide__core-admin-console.md` | A short subsection on the listing limit and the override, added inside an existing section so that no section is renumbered (other records cite the guide by section number) |
| `src/Dealoware.Infrastructure/Persistence/Migrations/<time>_EngineSettingsAndListingLimit.cs` and the model snapshot | The migration |
| `.github/workflows/ci.yml` | Adds `FullyQualifiedName~AdminEngineSettingsTests` to the PostgreSQL job's filter (`.github/workflows/ci.yml:141`) |

### Migration

`<time>_EngineSettingsAndListingLimit`: creates `EngineSettings` with its unique index on `Key` and the seeded `listing-limit` row (a fixed Guid id, value `100`, version 0); adds `Participants.ListingLimitOverride` (integer, nullable). The table is new in this release, so the unique index on it passes the release check. The seeded value is never changed in the model afterwards (spec §8.2).

### Tests to write first

| Tests | Class |
|-------|-------|
| T10-23, T10-24 | `ListingLimitTests` |
| T10-36 (**PG**) | `ListingRaceLimitTests` |
| T10-25, T10-26, T10-28 | `AdminEngineSettingsTests` (added to the PostgreSQL filter, like the other admin edit classes) |
| T10-27 | the existing `AdminRouteDenialTests` and `AdminOfferHistoryTests`, with the new rows |
| T10-38, T10-39, T10-41, T10-42 for this migration; and T10-41's last clause (the owner pauses, edits and removes a listing written with only the previous release's columns), which needs T10b and T10c | `ListingMigrationTests`, and the existing grants, PostgreSQL logins, database-check list and SQLite rewrite-list tests |

### Review

The reviewer checks, at least:

- that the two field classes are denied to every caller but the Core owner, and that the override appears in no engine answer;
- that a setting change and its audit row are stored together or not at all, and that a stale or refused change writes no audit row;
- that two creates at once cannot pass the limit;
- that the limit is checked on create only;
- that the new routes pass every denial check of their class (no session, a lapsed session, another site's Origin, a missing anti-forgery token, and the rest of the T08 list);
- that the table is in the grants list, the database check's two lists and the SQLite time-column list, and that their tests and the PostgreSQL logins test pass (spec §10.1).

**Verification record.** `docs/verification/<date>__qa__verification__t10d-listing-limit.md`.

**Done when.** The tests above pass on SQLite and on PostgreSQL, the owner's guide has its subsection, and the pull request is merged.

## 6. Closing T10

T10 is closed when every item of the General Plan's "When a task is closed" list holds:

| Item | How T10 meets it |
|------|------------------|
| 1. Merged, automated tests pass | The four pull requests are merged and CI is green on `main` |
| 2. The spec's tests pass; each HLS item has one | T10-01 to T10-44. The spec's section 14 maps each rule of E1.1, E1.2, E1.3, E1.4, E1.7 and the A6 listing-limit part to its tests, and names the two rules built later (T23, T17) |
| 3. Security review passed (GP closing list, item 3) | Each piece's adversarial review and its re-review, in its verification record. The owner's two answers (architecture step, section 8.2) are recorded. |
| 4. Existing data survives; the previous release still runs | T10-38, T10-40 and T10-41; the upgrade rehearsal from the last release |
| 5. Contract tests, where the task touches the Platform contract | Not touched by T10 |
| 6. Alerts and an operator's note, where needed | No new alert is needed. The operator's note is the owner's guide subsection (T10d). |
| 7. The General Plan's private tracker names the proof | The four pull requests and the four verification records |

T10 is not closed while T10d is held back (section 5). Releasing to production is not part of closing. It is the next step.

## 7. Release note for the owner's OK

This is a separate step after the pieces merge. Nothing is released until the owner has recorded his OK for this release.

**What is released.** `main` at the commit where T10d merged (or T10c, if the owner has agreed to hold T10d back; section 5). One release for all of T10, so production gets the whole listing lifecycle at once.

**What changes for people and bots using the engine.**

- A listing has a status, a kind, a category and an optional US location. Existing listings become Active, single item, category "other", with no structured location.
- Owners can edit, pause, resume and remove their listings.
- When an owner edits what a listing offers, the offers still open on it are cancelled.
- Paused listings are not in search, and no new negotiation can start on them.
- A participant can hold up to 100 listings (if T10d is included). The operator can change this in the admin console, for everyone or for one participant.
- Every existing request still works. Answers gain fields; none is removed or renamed.

**The database change.** Three migrations, additions only: new columns on listings, offers and participants, and one small settings table. They run in the release's migration step, before the new version starts. The upgrade rehearsal in CI has checked that the release now in production keeps working on the new schema. The database check that the restore test runs counts a listing's content rows a little differently (spec §10.1); its output keeps its shape. Below it is called release-7, the last release on the date of this plan; the note names the real one when it is sent.

**Checks after the release.**

1. The health check answers with the new version.
2. Reading an existing listing as its owner shows status Active. This needs a listing on the live system. If records marked as test records must be written for it, that waits for the project owner's separate OK, as in T59.
3. The admin console's Engine settings page shows the listing limit as 100.

**If it has to be rolled back.** Redeploy release-7. The schema stays, and release-7 runs on it. While release-7 runs: paused listings show in search again and can take new negotiations, the listing limit is not checked, and edit, pause, resume and remove are not available. No data is lost. Releasing T10 again restores the rules.

**Cost and access.** No purchase and no change to cloud access. The release follows the procedure built in T09.

**What the owner is asked.** One recorded OK for this release.
