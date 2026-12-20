# Portable2D SFX lifetime-policy qualification (#789)

Status: **qualified** for one bounded production extraction. This report and
`validation/fixtures/portable2d-sfx-lifetime-policy-v1` freeze the pre-migration
contract. No analyzer or audio-runtime behavior is changed here.

Authority and baseline: issue #789, parent #767, and `origin/master`
`9912e34cd41a59442868bcf8cf20150e24e08b0c` (2026-09-07), after the remaining
Input queries and SpriteAsset were externalized.

## Decision

Portable2D can own one immutable **single replaceable scoped-obligation**
policy for `sfx.active`. The policy says:

1. an authored `Sfx.Play` opens an obligation in its innermost requirement
   scope and replaces the previously open obligation on the channel;
2. an authored `Sfx.Stop` closes the currently open obligation and is valid
   while inactive;
3. replacing an effect never creates an obligation to restore the incoming
   effect;
4. a scope is contained only when every obligation opened in that scope or a
   descendant is closed or replaced on every reachable endpoint; and
5. elapsed playback, `Audio.Update`, target natural completion and a
   fire-and-forget convention are never compile-time closing witnesses.

This is more than a configurable channel string. It is a finite transition and
endpoint rule. It does not expose the syntax tree, graph builder or target.

## Current trace and ownership

| Stage | Existing behavior | Correct owner after extraction |
| --- | --- | --- |
| Package facts | `retrosharp-library.json` declares `RetroSharp.Portable2D.SfxPlay` as `persistentStart` with parameter-name binding `sound -> sfx_asset`, and `RetroSharp.Portable2D.SfxStop` as a binding-free `persistentStop`, both on `sfx.active`. | Portable2D owns operation meaning and the replaceable-obligation policy. |
| Contract validation | `SdkRequirementEffectContractValidator` proves one source extern, package provenance, binding names and same-package resource compatibility before analysis. | Generic compiler proof mechanics; unchanged. |
| Canonical binding | `SdkRequirementBindingResolver` propagates `sound` through direct/named/cast-transparent contextual helpers. `SdkResourceBinder` supplies the canonical handle identity. | Generic compiler proof mechanics; unchanged. |
| Structured execution | `GraphBuilder` traverses blocks, scopes, expressions, calls, branches, loops and switches; it stops unreachable paths, consumes lexical break/continue targets, propagates returns and records non-termination. Opaque/recursive relevant calls become conservative violations/rooting. | Generic compiler proof mechanics; never passed to the SDK. |
| SFX transition | `VisitExtern` recognizes the literal `sfx.active`; `SetPersistentState` calls `UpdateSfxObligations`. `SfxObligationToken` records scope, package, intrinsic, origin, call path, disposition and terminal witness. | The immutable rule and action classification move to Portable2D. Compiler-owned state application retains these structurally derived facts. |
| Endpoint proof | `DiagnoseSfxState` selects obligations by scope ancestry, records closed/replaced/open evidence, and emits the canonical open-obligation diagnostic at each actual endpoint. | Portable2D owns the rule “no open scoped obligation”; the compiler independently selects endpoints, recomputes evidence and formats diagnostics. |
| Freeze and erasure | `CreateTrusted` validates the graph, then `ScopeEraser` removes every `ScopeSyntax`; any diagnostic aborts before `RuntimeProgram`, setup, collectors or ROM output. | Generic compiler mechanics; unchanged. |
| Physical audio | GB/NES lower `Sfx.Play`/`Sfx.Stop`, own APU registers, asset bytes, banks, RAM, music restoration/silence, natural completion and safety. | Target-owned; never available to the policy. |

The SFX-specific ownership removable from `SdkRequirementLifetimeAnalyzer` is
the `SfxActiveContractId` branch, `sfxObligationTokens`,
`SfxObligationToken`, `UpdateSfxObligations`, `AddSfxObligationToken`,
`HasSfxObligationsForScope` and `DiagnoseSfxState`. Their generic replacement
must not contain `sfx`, `Sfx.Play`, `Sfx.Stop`, `sfx_asset` or Portable2D IDs.

The traversal, contextual binding, joins, scope ancestry, endpoint discovery,
origin/call-path allocation, canonical ordering/reporting, diagnostic wording,
conservative fallback, trusted snapshot validation and erasure stay in the
compiler. Targets continue to consume the same frozen snapshot and cannot call
its factory.

## Executed pre-migration baseline

The versioned fixture uses public Portable2D source and explicit package/plugin
composition on both targets.

| Witness | Frozen observation |
| --- | --- |
| `contained.rcs` | GB and NES compile successfully and serialize the same neutral report (SHA-256 `3A5AD7567AAEC0FCFE41200D5397F4773DA696A0B24F3A1F9C7FDA10988688AE`). It has seven SFX transitions: four active and three inactive. All SFX endpoints are contained and preserve both `ObligationReplaced` and `ObligationClosed` evidence. |
| `unclosed.rcs` | GB and NES reject before returning a ROM and serialize the same diagnostic report (SHA-256 `1E4B110AA55263732A5024E41BE7B06AB4F31D0A0FE2C6E79202D6CB9DCFE1D5`). One contextual-return endpoint and one non-terminating endpoint remain open after 64 `Audio.Update` iterations. |
| Direct versus scoped authored stop | `Complete_source_sfx_stop_has_identical_direct_and_scoped_cost_on_both_targets` keeps each target's ROM identical. NES additionally keeps segments, placement, APU writes and safety observations identical. Scope contributes no runtime instruction, RAM, dispatch, wait, tick or cleanup. |
| Physical target bounds | Game Boy retains 40 T-cycles inactive / at most 320 T-cycles active. NES retains 7 CPU cycles inactive / at most 85 active. Both use the target's natural terminal route; target audio tests retain inactive-stop, natural-only completion, replacement non-resumption, music restoration, APU state and reset checks. |

The analyzer suite additionally freezes fallthrough, return, break, continue,
nested scopes, opaque calls, recursion, unstable/non-terminating paths and
deterministic diagnostics. Its music and `world.pending`/`world.active` tests
remain non-regression witnesses; this qualification neither reclassifies nor
migrates them.

## Proposed parser-free contract

The following names are illustrative but the information boundary is normative.
Add one immutable list to `SdkPluginDescriptor` and one dedicated descriptor.
The type itself names the complete finite model; there is no rule/action
language for callers to assemble:

```csharp
public sealed record SdkPluginSingleReplaceableObligationPolicyDescriptor(
    string PolicyId,
    string Channel,
    string OpenOrReplaceIntrinsicId,
    string OpenBindingParameter,
    IReadOnlyList<string> CloseIntrinsicIds);
```

Portable2D V1 registers one policy with `PolicyId` and `Channel`
`RetroSharp.Portable2D.SfxActive` / `sfx.active`, opener
`RetroSharp.Portable2D.SfxPlay`, binding
parameter `sound`, and closers `["sfx_stop"]`. The validated effect metadata
remains the sole owner of `sound -> sfx_asset`; the policy does not duplicate
that resource ID. The descriptor and closer list are copied defensively and
adapted once to an internal
CompilerModel record. No delegate is required, so no compiler state can escape.

The existing effect metadata remains the validated call/binding input during
this cut. The frontend joins it to the policy by full package provenance,
channel and intrinsic ID. A later SFX operation migration may replace the
intrinsic IDs atomically, but does not own or redesign this policy. Likewise a
later SfxAsset migration may replace the resource ID atomically without moving
canonical binding or traversal.

For each compiler-observed call, the generic engine creates the event from the
validated binding plus compiler-generated region, origin and call path. It
applies the descriptor's fixed transition model to compiler-owned immutable
obligation facts. At each
compiler-discovered endpoint it derives dispositions and evaluates the selected
model. The descriptor never receives or returns a syntax node, region object,
mutable state set, graph, target service or “contained” boolean.

## Structural anti-forgery

Registration and trusted-snapshot validation must independently reject:

- blank/duplicate policy, channel, opener or closer identities;
- a policy entry from a different package, an unknown or duplicate extern, or
  an intrinsic whose channel disagrees with validated effect metadata;
- an opener that is not `PersistentStart` with exactly one validated
  same-package binding matching `OpenBindingParameter`, or a closer that is not
  a binding-free `PersistentStop`;
- an intrinsic assigned to conflicting policy roles, a duplicate closer, or a
  mutable input list;
- an obligation origin that has no matching opening transition in the same or
  descendant scope;
- closed/replaced evidence without a compatible compiler-observed terminal
  transition and package provenance; and
- an endpoint, exit, ancestry, version, diagnostic or `IsContained` result that
  does not recompute from the compiler-owned graph.

Malformed policy data fails before analysis. Missing policy data cannot certify
containment: persistent metadata falls back to the existing conservative
generic behavior. Only `CreateTrusted` may preserve certified evidence; public
snapshot construction continues to validate/degrade untrusted claims. Target
safety is unaffected because a policy cannot emit instructions or change
physical playback.

## Frozen-product V1/V2 proof

Use the existing compiler-only consumer harness with copied compiler/CLI files,
clear imports/environment, `--no-default-libraries`, explicit `--lib-path` and
`--sdk-plugin-path`, and compiler-only hashes recorded before either run.

- V1 external Portable2D registers the opener and closer above. Unchanged `contained.rcs`
  compiles on GB/NES and matches the frozen report hashes and structural facts.
- V2 changes only the external descriptor to an empty `CloseIntrinsicIds` list.
  The descriptor is still structurally valid, but the unchanged source
  now deterministically fails because its authored stop is not a closing
  witness. The compiler artifacts and source package are byte-identical.
- Negative controls forge an `IsContained` endpoint, terminal provenance and
  an action/binding mismatch through the public model factory; all must fail or
  degrade before a target can consume them.

V2 is an ownership probe, not a supported Portable2D semantic change.

## Production brief

Implement exactly this policy extraction with expand -> migrate -> contract ->
guard:

1. add the immutable descriptor and validation in Plugin.Abstractions and the
   internal adapter; add Portable2D V1 without changing current behavior;
2. add a generic single-replaceable obligation engine beside the current SFX
   path, compare complete snapshots/diagnostics for the versioned matrix, then
   make the descriptor authoritative;
3. delete all SFX-specific analyzer ownership listed above and remove only the
   exhausted compatibility path; preserve phase order, exception type/message,
   LF report ordering and scope erasure;
4. prove the frozen V1/V2 replacement and anti-forgery controls, plus the full
   existing analyzer, GB/NES audio, direct/scoped cost, runtime ABI and
   architecture gates.

There is no research blocker. The production issue must be linked to #767 and
must not absorb Sfx/Music resource interpretation, SFX runtime operation
lowering, music/world policies, Actor, target audio, a universal policy IR or a
general compiler callback.
