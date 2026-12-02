---
paths:
  - TheCanalaveLibrary.Core/Images/**
  - TheCanalaveLibrary.Server/Images/**
  - AppHost/**
  - TheCanalaveLibrary.Server/Stories/**
  - TheCanalaveLibrary.Core/Stories/**
  - TheCanalaveLibrary.SharedUI/Stories/**
  - TheCanalaveLibrary.Client/Stories/**
  - TheCanalaveLibrary.Server/Profiles/**
  - TheCanalaveLibrary.Core/Profiles/**
  - TheCanalaveLibrary.Client/Profiles/**
  - TheCanalaveLibrary.Server/Moderation/**
  - TheCanalaveLibrary.Server/Identity/**
---

# Image storage

Who deletes a stored blob, why cover upload persists its own reference, why dev stores blobs in Garage, which format an upload may never be, and how an upload's size is capped and its refusals shown.

## Blob cleanup ownership

- **Blob cleanup is owned in two places, deliberately: an inline delete at every terminal deletion path, and a daily sweeper as the backstop for fault-class residue. `Orphans accepted` is rejected in full — for any class.** The paired sub-ruling resolves the other way from current code: **cover upload persists its own reference** (the avatar shape), and `CoverArtRelativeUrl` leaves the story-update write path entirely. (chosen 2026-08-07)
- *Why both owners, and why neither substitutes for the other.* The two leak classes have different shapes. Terminal deletion needs **promptness**, because that is the entire content of the requirement: erasure means the avatar photograph is gone when the account is gone, and the illegal-content hard delete means the image is gone when the row is gone. `A sweep will collect it within 24 hours` is a materially weaker answer to both, so the sweeper must never be the *mechanism* of erasure. Fault-class residue is the opposite: a blob write that succeeds while its column write fails leaves nothing to hook — there is no delete event, and there cannot be a transaction, because the blob store sits outside the database. Inline deletes cannot reach that class at any level of diligence. Two jobs, two owners. (chosen 2026-08-07)
- *Why this does not contradict D13's `clean up in the delete path, not with a sweeper.`* D13 rejected a worker for orphan `conversations` rows on two facts that do not hold here: account deletion is the **only** producer of a zero-participant conversation, and the cleanup is a set-based `DELETE` inside the same transaction as the cause, so it is exhaustive by construction. Blobs have a **second producer** with no delete event (a faulted or abandoned write), and no blob delete can join the transaction that makes it correct. The D13 principle is intact — *clean up at the source wherever the source is knowable and transactional* — and the sweeper exists only for the residue that principle provably cannot reach. (chosen 2026-08-07)
- *Sub-ruling: cover upload persists its own reference.* Three reasons, in ascending order of weight. (i) The invariant `a stored blob is referenced by exactly one row` is a write-side data invariant, and the two-step hands half of it to a Razor page — so every future caller (import, moderation tool, admin backfill, a second editor surface) must reimplement the second half or leak. (iii) **The decisive reason is the inverse hazard, which is worse than any orphan.** Carrying the cover in the general-purpose update DTO conflates three intents (*set*, *clear*, *don't touch*), and over the wire ([StoryEndpoints.cs:178](TheCanalaveLibrary.Server/Stories/StoryEndpoints.cs#L178)) the third is indistinguishable from the second. (chosen 2026-08-07)
- **Accepted consequence:** cover upload is an immediate commit, so form-cancel no longer reverts a cover — if that is wanted it is an explicit revert action to build, not an emergent property to preserve. (chosen 2026-08-07)
- *Mechanism — inline sites, and why they run post-commit.* A blob delete cannot be rolled back, so it must never precede the commit it depends on; if the commit fails, no blob was touched, and if the blob delete fails, the sweeper collects it. That ordering is what makes the two owners compose instead of overlap. (chosen 2026-08-07)
- **Read the reference set unfiltered** — the anti-join must run against the write context or `IgnoreQueryFilters`. A global query filter (takedown, story status, confidentiality) hides referenced rows and makes live covers look orphaned. This is the one failure mode that destroys real user data, and it is the regression test that matters most. (chosen 2026-08-07)
- **Grace window** — never delete a blob whose store-reported last-modified is under 24h, so the sweep cannot race an in-flight upload whose column write has not landed. (chosen 2026-08-07)
- **Log-only first cycle plus a per-cycle delete cap** — bounds the blast radius of a wrong predicate before it is trusted. (chosen 2026-08-07)
- Direction is fixed: anti-join **the store against the database**, never the reverse. A row pointing at a missing blob is a different and non-destructive defect — log it, never act on it. (chosen 2026-08-07)

## Dev S3 endpoint is Garage, not the spec's MinIO

- spec §1/§3.17/decision #8 named MinIO for dev, but MinIO OSS was archived 2026-02 and its Aspire toolkit package is deprecated — Garage v2.3.0 (`dxflrs/garage`, actively maintained) took the role. (chosen 2026-07-05)

## Upload validation = magic-byte sniff + ImageSharp decode/re-encode

- SVG stays off the allow-list permanently. (chosen 2026-07-06)
- **Buffer with hard cap** — copy the (often non-seekable) browser stream into memory, aborting past `ImageUploadRules.MaxBytes` (10 MB). This is the *only* size check; it works for seekable and non-seekable streams alike. (Closed a gap: `LocalImageStorageService` previously skipped the cap when `Stream.CanSeek` was false — which browser streams usually are.) (incident 2026-07-06: the local storage path skipped the upload size cap for non-seekable browser streams)
- **Every refusal is user-facing.** A refusal the uploader caused (claimed type, byte cap, unrecognized bytes, undecodable pixels, the dimension guard) throws `ImageUploadValidationException` (Core `Images/`, a `CanalaveValidationException`) with user-written text; any decoder exception rides along as its inner exception. The circuit's `ExceptionPresenter` then shows that text, and the endpoint answers 400 with it as `Detail`, which the WASM client rethrows as its feature's validation exception. Never throw a BCL `ArgumentException` for upload input: the circuit showed the generic error and logged at Error, and WASM showed `(Parameter 'buffer')`. Tests: Unit `ImageUploadProcessorTests` (the circuit half) and Integration `ImageUploadEndpointsTests` (the HTTP half). (incident 2026-10-12: an upload refusal thrown as an `ArgumentException` showed the generic error on the circuit and `(Parameter 'buffer')` on WASM)
