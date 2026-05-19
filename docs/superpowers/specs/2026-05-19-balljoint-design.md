# Ball Joint Mod — Design

**Date:** 2026-05-19
**Project:** `C:\Users\Voxar\Work\space\Mods\Balljoint`
**Status:** Approved by user, ready for implementation planning

## Summary

A Space Engineers mod adding a new mechanical block: a cone-limited ball joint. The block exposes a socket (base, reusing the vanilla `LargeAdvancedStator` model) that holds a ball top part (reusing the vanilla `LargeHingeHead` model). The two are constrained by a Havok cone-twist joint (`HkRagdollConstraintData`) with terminal-configurable cone half-angle, twist limit, and friction. Passive — no motor. Large-grid only.

Built from scratch as two custom blocks driven by `MyGameLogicComponent` and a `MySessionComponentBase`. The mod does **not** subclass, replace, or hijack any vanilla mechanical block — both blocks are plain `TerminalBlock` types and all mechanical behavior (top-part spawn, attach, detach, constraint creation, persistence) is implemented in the mod's own code.

## Requirements

| # | Requirement |
|---|-------------|
| R1 | One Large-grid base block (socket) and one Large-grid top block (ball). |
| R2 | Models reference vanilla paths (`LargeAdvancedStator`, `LargeHingeHead`) — no model files in the mod. |
| R3 | Top spawns automatically on a new subgrid when base is built (server-authoritative). |
| R4 | Terminal controls on base: cone half-angle slider (0–89°), twist limit slider (0–180°), friction slider (0–50 000 N·m). |
| R5 | Terminal Attach / Detach buttons mirroring vanilla rotor UX. |
| R6 | Detached top can be re-attached when manipulated back into the socket (auto-poll + manual button). |
| R7 | Persisted across save/load: attachment state, slider values, top entity id. |
| R8 | Multiplayer-safe: server creates constraints, clients request via secure messages. |
| R9 | Passive — friction provides damping; no motor / target-angle control. |
| R10 | Sliders are also exposed as toolbar actions. |

## Non-goals (YAGNI)

- Small-grid variant. (Can be added later if desired.)
- Powered / target-direction control. (Friction only.)
- Asymmetric cone limits (different swing-1 vs swing-2).
- Soft limit zones. (Use Havok's native solver-level limits.)
- Custom models or retextures.
- Recreating SE's mechanical-group integration for structural-integrity / save grouping. Acceptable to skip; vanilla doesn't fall over without it for terminal blocks.

## Architecture

### Block definitions

Two SBC entries in `Content/Data/CubeBlocks/BallJoint.sbc`:

**`BallJointBase`** (`MyObjectBuilder_TerminalBlock`, subtype `BallJointLarge`)
- Large cube, 1×1×1 large-grid footprint.
- `<Model>` → `Models\Cubes\Large\LargeAdvancedStator.mwm` (vanilla).
- Mount points on the bottom face so it sits flush on standard surfaces.
- Component cost in the same ballpark as vanilla Advanced Rotor (steel plates, construction comp, motor, computer).
- `EntityComponents` entry attaches `BallJointBaseLogic`.

**`BallJointTop`** (`MyObjectBuilder_TerminalBlock`, subtype `BallJointHeadLarge`)
- Large cube, 1×1×1 footprint.
- `<Model>` → `Models\Cubes\Large\LargeHingeHead.mwm` (vanilla).
- `<GuiVisible>false</GuiVisible>` — not buildable from the G-menu; only ever spawned by a base.
- `EntityComponents` entry attaches `BallJointTopLogic`.

Why `TerminalBlock` (and not e.g. `MotorStator`)? Mechanical OB types carry vanilla constraint/pairing behavior we'd have to fight; `TerminalBlock` gives us terminal UI + on/off + ownership and nothing else.

### Component layout

```
BallJointBaseLogic : MyGameLogicComponent      [per base block]
  - state: cone, twist, friction, topEntityId, isAttached
  - holds: HkConstraint (server only)
  - lifecycle: Init → spawn top (first build) or queue reconnect (load)
  - per-tick: push setting changes to Havok constraint; update detailed info

BallJointTopLogic : MyGameLogicComponent       [per top block]
  - state: baseEntityId
  - registers self in a static EntityId → instance map for base→top lookup

BallJointSession : MySessionComponentBase      [singleton]
  - registers terminal controls (once)
  - hosts MP message handler
  - reconnects constraints after world load
  - hosts reattach-when-touched polling
```

### Server / client split

| Action | Where |
|---|---|
| Spawn top subgrid | Server only |
| Create / dispose `HkConstraint` | Server only |
| Persist settings to mod storage | Server only |
| Read slider value for UI display | Local (cached on logic component) |
| Slider change | Client raises message → server applies → broadcasts |
| Attach / Detach button | Client raises message → server enacts |
| Read current joint angles (custom info) | Local — read `Entity.Physics` directly |

## Havok constraint

Mirrors the pattern in decompiled `MyMotorStator.CreateConstraint` (`MyMotorStator.cs:1483`) but swaps `HkLimitedHingeConstraintData` for `HkRagdollConstraintData` (same type used for character ragdoll limbs at `MyPhysicsBody.cs:2614`).

**Frame derivation:** base's `socket` dummy gives the joint center in base body space; the base block's local `up` is the joint's twist axis at rest. Top's mount dummy gives the corresponding frame on the top body. If either body is welded, chain through `WeldInfo.Transform` (same trick as `MyPhysicsExtensions.SetInBodySpace` at `MyPhysicsExtensions.cs:131-134`).

**Construction (server, on attach):**

```csharp
var ragdoll = new HkRagdollConstraintData();
// Frames + cone-twist limits via the exposed API surface (see "API uncertainty" below)
ragdoll.MaxFrictionTorque = Friction;
ragdoll.SetSolvingMethod(HkSolvingMethod.MethodStabilized);

Constraint = new HkConstraint(baseRb, topRb, ragdoll);
Constraint.WantRuntime = true;
baseEntity.Physics.AddConstraint(Constraint);
if (!Constraint.InWorld) { /* roll back, log, leave detached */ }
baseRb.Activate();
topRb.Activate();
```

**Per-tick updates** (only when settings changed): re-assign `MaxFrictionTorque`, cone/plane/twist limits via their property setters; `Activate()` both bodies.

**Detach:** `Physics.RemoveConstraint` + `Constraint.Dispose()` + null the field.

### API uncertainty

The exact `HkRagdollConstraintData` configuration surface exposed to mod code may differ from what the decompiled internal code shows — the mod API surface is a subset of the engine's. Implementation must verify at planning time:

- Does the mod-API expose `HkRagdollConstraintData` (the `Havok.*` types under `VRage.Library` / `HavokWrapper` namespaces) to mod assemblies, or only to whitelisted internal callers?
- If exposed: what's the exact constructor / property surface for cone-min, cone-max, plane-min, plane-max, twist-min, twist-max?
- If not exposed: fall back to Approach B from brainstorming — `HkBallAndSocketConstraintData` + custom angular-impulse limiter.

This needs to be the first thing the implementation plan checks, because it gates whether the rest of the design works as written.

**Verified 2026-05-19:** `HkRagdollConstraintData` is NOT usable from mod assemblies for custom constraint creation. Task 18 fallback REQUIRED. Detailed findings:

1. `HavokWrapper.dll` (where `HkRagdollConstraintData` lives) is **not included** in the MDK2 standard reference set (`Mal.Mdk2.References`). It must be added manually.
2. The MDK2 mod analyzer (`MDK01`) explicitly **prohibits all `Havok.*` types** — the embedded `modwhitelist.dat` contains zero Havok namespace entries. This can be suppressed with `#pragma warning disable MDK01`, and the type is accessible when `HavokWrapper.dll` is added as a direct reference.
3. However, `HkRagdollConstraintData` has **no public constructor and no native `HkRagdollConstraintData_Create` export** in `Havok.dll`. Its only constructor is `internal HkRagdollConstraintData(IntPtr data)`. Instances are only created internally when loading ragdoll HKX files via `HkPhysicsSystem_LoadRagdollFromBuffer` — there is no path for a mod to create one from scratch for a custom constraint.
4. The actual property/method surface (confirmed from `HavokWrapper.dll` decompile via ilspycmd): cone limits use `SetAsymmetricConeAngle(float coneMin, float coneMax)` (method, not properties); plane limits use `PlaneMinAngularLimit` / `PlaneMaxAngularLimit` properties; twist limits use `TwistMinAngularLimit` / `TwistMaxAngularLimit` properties; `MaxFrictionTorque` property; `SetInBodySpaceInternal(Vector3 pivotA, pivotB, planeAxisA, planeAxisB, twistAxisA, twistAxisB)` for frame setup; `SetSolvingMethod(HkSolvingMethod)` inherited from `HkConstraintData`. Note: the spec's assumed `ConeMin`/`ConeMax` property names do not exist.
5. **Fallback path confirmed viable:** `HkBallAndSocketConstraintData` has a public no-arg constructor (`HkBallAndSocketConstraintData_Create` exists in native Havok.dll), is instantiable from a mod, and `HkConstraint` accepts any `HkConstraintData` subclass. Angular limit enforcement must be implemented in software (per-tick impulse clamping). Proceed to Task 18.

## Lifecycle flows

### Spawn-on-build

1. `BallJointBaseLogic.Init` runs after entity spawn.
2. If saved storage has non-zero `TopEntityId`, skip — session reconnect will handle it.
3. Otherwise (fresh build), compute top world transform from base's `socket` dummy + base `up`.
4. Build minimal `MyObjectBuilder_CubeGrid` containing one `BallJointTop` block oriented to match.
5. `MyAPIGateway.Entities.CreateFromObjectBuilderParallel(gridOB, false, completion: top => { ... })`.
6. In completion: persist top's `EntityId` in base storage; set top's `BaseEntityId`; save both; call `Attach`.
7. **Server only.** Clients receive the new grid via vanilla grid replication.

### Attach

1. Server-only entry. Validate: top exists, both physics bodies present, not already constrained.
2. Build the Havok constraint (see above).
3. Set `IsAttached = true`, persist, broadcast a state-change message so client UIs update.

### Detach

1. Client raises `Detach` message → server.
2. Server: dispose constraint, set `TopEntityId = 0` in storage, persist, broadcast.
3. Top retains its `BaseEntityId` storage so reattach-when-touched can find its home.

### Reattach-when-touched

- A per-second tick (`BallJointSession`, not `BallJointBaseLogic`, to amortize) scans bases with `IsAttached == false`.
- For each unattached base: sphere overlap around socket position, radius ≈ 0.5 m. Use `MyAPIGateway.Entities.GetEntitiesInAABB` filtered to `BallJointTop`.
- Candidate must have current orientation within cone limits relative to the base.
- Prefer the top whose `BaseEntityId` matches this base; fall back to any free top.
- Manual `Attach` terminal button runs the same logic immediately.

## Terminal controls

Registered once in `BallJointSession.LoadData`, gated to `BallJointBase` only via `IMyTerminalControl.Visible`:

| Control | Type | Range / behavior |
|---|---|---|
| Cone half-angle | Slider | 0–89°, default 45°. `EnableAction()`. |
| Twist limit | Slider | 0–180°, default 45°. `EnableAction()`. |
| Friction | Slider | 0–50 000 N·m (SBC-tunable max), default 1 000. `EnableAction()`. |
| Attach | Button | Enabled when `!IsAttached`. `EnableAction()`. |
| Detach | Button | Enabled when `IsAttached`. `EnableAction()`. |

Slider `Setter`: raises server-bound message `(blockId, settingId, value)`. Server applies, broadcasts back; `Getter` reads from local cached state which the broadcast keeps in sync.

`AppendingCustomInfo` on the base shows live swing-1, swing-2, and twist angles (degrees) read from `Entity.Physics`.

## Persistence

`MyModStorageComponent` on each block, one Guid per block type.

**Base storage key:** stable `Guid` constant declared in `BallJointBaseLogic` → `"cone;twist;friction;topId"` (plain semicolon-delimited; no need for binary serialization at this volume).

**Top storage key:** stable `Guid` constant declared in `BallJointTopLogic` → `"baseId"`.

Both Guids are randomly generated once during implementation and never changed — they are the schema's identity in the save file.

Written on every state change. On world load, `BallJointSession` does a one-shot pass over all `BallJointBaseLogic` instances with non-zero saved `topId`, looks up the top entity, and calls `Attach`.

## Failure handling

| Scenario | Handling |
|---|---|
| `Constraint.InWorld == false` after add | Roll back: remove, dispose, null the field. Log via `MyLog`. Leave block in detached state. |
| Top entity missing between attach request and apply | Abort attach silently; persist detached. |
| Base or top welded into another grid | Use chained `WeldInfo.Transform` for body-space frames. |
| `Init` runs before physics body is ready | Defer via `NeedsUpdate = BeforeNextFrame`; retry up to 60 frames (~1 s) then log and give up. |
| Unauthorized client requests state change | Server validates `block.HasPlayerAccess(senderIdentityId)` before applying. |
| Base ground while attached | Constraint disposes with the base; top becomes free-floating subgrid. |
| Two ball joints constrained head-to-head | No-op — Havok rejects if both bodies are the same; same guard `MyMotorStator.cs:1266` uses. |

## Testing plan

No unit tests — no testable surface that isn't tangled in SE runtime types. All coverage is manual in-game, optionally driven by the SE MCP tools available in this workspace.

1. **Smoke.** Build base in creative; top spawns oriented correctly; visible in MP via second instance.
2. **Cone.** At 30°: gravity / piston pushes top to boundary, stops cleanly, no penetration. Re-verify at 0° (locked off-axis) and 89° (near-hemisphere).
3. **Twist.** At 0° (locked twist): offset-thruster cannot rotate the top around the joint axis. Re-verify at 45° and 180°.
4. **Friction.** 0 friction → free swing under gravity. Max friction → gravity alone immobile.
5. **Persistence.** Save/reload attached at non-zero swing: orientation, settings, attached state restore. Save/reload detached: stays detached, ids cleared appropriately.
6. **Detach / reattach.** Detach → drag top away → release → Reattach reconstrains. Out-of-range Attach press is a no-op with a notification.
7. **Edge cases.** Grind base while attached; weld top into another grid; save/load mid-detach; multiple ball joints on the same grid.
8. **Performance.** 30 ball joints on one grid simulating — frame-time matches the Havok constraint cost only, no additional regression from our per-tick logic.

## Project layout

Following the sibling Mirror mod's MDK2 conventions:

```
Balljoint/
  Balljoint.csproj                # Mal.Mdk2 (.NET Framework 4.8)
  thumb.png
  Content/
    Data/
      CubeBlocks/
        BallJoint.sbc             # block definitions
      EntityContainers.sbc        # attach BallJointBaseLogic / BallJointTopLogic
  BallJointSession.cs
  BallJointBaseLogic.cs
  BallJointTopLogic.cs
  Messaging.cs                    # MP message types + handler
  docs/superpowers/specs/         # this file lives here
```

## Open questions for implementation plan

1. **Mod-API exposure of `HkRagdollConstraintData`** — first thing to verify (see "API uncertainty" above). Outcome determines whether we proceed with the planned approach or fall back to `HkBallAndSocketConstraintData` + custom limiter.
2. **Exact dummy names** on `LargeAdvancedStator` / `LargeHingeHead` — the build will need to read these from the vanilla .mwm files to position the joint frame correctly. Worth a quick model-inspect during the first implementation step.
3. **Subgrid spawn determinism** — confirm that `CreateFromObjectBuilderParallel`'s completion callback runs on the server's main thread before the next simulation tick. If not, attach has to be deferred a frame.
