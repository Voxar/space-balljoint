# Ball Joint Mod Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a Space Engineers mod adding a cone-twist-limited ball joint block (socket + ball), with terminal-configurable cone half-angle, twist limit, and friction.

**Architecture:** Two custom blocks (`MyObjectBuilder_TerminalBlock` subtypes `BallJointLarge` + `BallJointHeadLarge`) plus a `MySessionComponentBase` and two `MyGameLogicComponent`s. The session registers terminal controls via `CustomControlGetter` and hosts the multiplayer message handler. Server creates `HkConstraint` + `HkBallAndSocketConstraintData` (3-DOF point joint, no built-in limits) between the two rigid bodies; cone and twist are enforced **in software** via per-tick angular impulses from a `MyGameLogicComponent`. Clients request changes via `RegisterSecureMessageHandler`. Persistence via `MyModStorageComponent`.

**Constraint choice:** Task 2 (API spike) determined that `HkRagdollConstraintData` is mod-accessible as a type but has no public constructor — it can only be instantiated by the engine from ragdoll HKX files. `HkBallAndSocketConstraintData` is the only constraint type a mod can construct that allows free 3-DOF rotation, so cone/twist limits must be enforced in software. This makes Task 18 (software limiter) mandatory, not optional. See `docs/superpowers/specs/2026-05-19-balljoint-design.md` → "API uncertainty" for the full finding.

**Havok access:** `HavokWrapper.dll` is NOT in the MDK2 standard reference set and the MDK2 analyzer rule `MDK01` prohibits the `Havok` namespace. Task 9 adds the reference and suppression. This is acceptable for a personal mod; it means the mod is not "safe-mode certified" but it works correctly.

**Tech Stack:** C# 6, .NET Framework 4.8, Mal.Mdk2 (`ModAnalyzers` 2.1.15, `ModPackager` 2.2.2, `References` 2.2.8), Space Engineers ModAPI, Havok constraints.

**Spec:** `docs/superpowers/specs/2026-05-19-balljoint-design.md` — read it before starting.

**Project root:** `C:\Users\Voxar\Work\space\Mods\Balljoint`. All paths in this plan are relative to that unless noted.

**Working directory:** Bash on Windows. Use forward slashes in commands; PowerShell tool is also fine if preferred.

**Reference codebases:**
- Sibling MDK2 mod with the same conventions: `C:\Users\Voxar\Work\space\Mods\Mirror\MirrorCameraMod\` — use as a template for csproj, mdk.ini, EntityComponents.sbc, terminal-control registration, secure-message handling.
- Decompiled SE sources for SBC patterns and Havok usage: `C:\Users\Voxar\Work\space\code-mcp\Decompiled\` — especially:
  - `Content\Data\CubeBlocks\CubeBlocks_Mechanical.sbc` (around line 846, the LargeHinge definition) for the SBC structure.
  - `Sandbox.Game\Sandbox\Game\Entities\Cube\MyMotorStator.cs` `CreateConstraint` (line 1483) for the constraint creation pattern.
  - `Sandbox.Game\Sandbox\Engine\Physics\MyPhysicsBody.cs` line 2614 for how Ragdoll constraints are used in vanilla.
  - `Sandbox.Game\Sandbox\Engine\Physics\MyPhysicsExtensions.cs` line 138 for the `SetInBodySpace` welded-transform pattern.

**SE MCP tools:** Available in this workspace via `mcp__plugin_se-mcp_se-mcp__*`. Use them to launch the game, inject the plugin, place blocks, and inspect state during smoke tests. See `se-mcp:se-quick-reference` skill for the minimal flow.

---

## File Map

```
Balljoint/
  Balljoint.csproj                              # MDK2 project file
  mdk.ini                                       # MDK2 config: type=mod
  thumb.png                                     # 256x256 workshop thumbnail (placeholder)
  .gitignore                                    # bin/, obj/, MDK/
  Content/
    Data/
      CubeBlocks/
        BallJoint.sbc                           # base + top block definitions
      EntityComponents.sbc                      # ModStorageComponent guid registration
      EntityContainers.sbc                      # GameLogic component attachment
  BallJointSession.cs                           # MySessionComponentBase: controls + MP handler + reattach poll
  BallJointBaseLogic.cs                         # base block logic: state, spawn, constraint lifecycle
  BallJointTopLogic.cs                          # top block logic: registry + base-id storage
  BallJointConstraint.cs                        # HkBallAndSocketConstraintData wrapper + software limiter
  BallJointMessages.cs                          # MP wire types + send/receive helpers
  BallJointStorage.cs                           # storage Guids + parse/format helpers
  docs/
    superpowers/
      specs/2026-05-19-balljoint-design.md      # design (already exists)
      plans/2026-05-19-balljoint.md             # this file
```

**Why this layout:** Six C# files keeps each one focused (< 300 LOC). The session owns global state (controls, MP, polling); each block has its own logic component; constraint/messages/storage are small focused helpers. No subfolders for C# — flat structure matches Mirror's conventions and the mod's scale.

---

## Task 1: Project scaffolding

**Files:**
- Create: `Balljoint.csproj`
- Create: `mdk.ini`
- Create: `.gitignore`
- Create: `thumb.png` (256×256 placeholder)

- [ ] **Step 1.1: Initialize git repo**

Run:
```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && git init && git branch -m main
```
Expected: `Initialized empty Git repository in ...`

- [ ] **Step 1.2: Create `.gitignore`**

Path: `.gitignore`
```
bin/
obj/
MDK/
*.user
*.suo
.vs/
```

- [ ] **Step 1.3: Create `mdk.ini`**

Path: `mdk.ini`
```ini
; This file is project specific and should be checked in to source control.

[mdk]
interactive=DoNothing
; This is a mod project.
type=mod

; Toggle trace (on|off)
trace=off

ignores=obj/**/*,MDK/**/*,**/*.debug.cs
donotclean=metadata.mod,modinfo.sbmi
```

- [ ] **Step 1.4: Create `Balljoint.csproj`**

Path: `Balljoint.csproj`
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netframework48</TargetFramework>
    <RootNamespace>Balljoint</RootNamespace>
    <LangVersion>6</LangVersion>
    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
    <Configurations>Release;Debug</Configurations>
    <Platforms>x64</Platforms>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Mal.Mdk2.ModAnalyzers" Version="2.1.15">
      <PrivateAssets>all</PrivateAssets>
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
    </PackageReference>
    <PackageReference Include="Mal.Mdk2.ModPackager" Version="2.2.2">
      <PrivateAssets>all</PrivateAssets>
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
    </PackageReference>
    <PackageReference Include="Mal.Mdk2.References" Version="2.2.8">
      <PrivateAssets>all</PrivateAssets>
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
    </PackageReference>
  </ItemGroup>
  <ItemGroup>
    <AdditionalFiles Include="Content\*\**\*">
      <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>
    </AdditionalFiles>
    <AdditionalFiles Include="thumb.png" Condition="Exists('thumb.png')">
      <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>
    </AdditionalFiles>
    <AdditionalFiles Remove="Content\*\**\*.cs" />
    <None Remove="thumb.png" />
  </ItemGroup>
</Project>
```

- [ ] **Step 1.5: Create `thumb.png` placeholder**

A 256×256 PNG with anything in it; can be replaced before workshop publish. If you have ImageMagick:
```bash
magick -size 256x256 xc:'#3060A0' "C:/Users/Voxar/Work/space/Mods/Balljoint/thumb.png"
```
Otherwise copy any existing 256×256 PNG (or use `C:/Users/Voxar/Work/space/Mods/Mirror/thumb.png`) — the file just needs to exist. Verify:
```bash
test -s "C:/Users/Voxar/Work/space/Mods/Balljoint/thumb.png" && echo OK
```
Expected: `OK`

- [ ] **Step 1.6: Build the empty project**

Run:
```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Expected: Build succeeds with no compile errors. (May warn about empty assembly — that's fine.)

- [ ] **Step 1.7: Commit**

```bash
git add .gitignore mdk.ini Balljoint.csproj thumb.png && git commit -m "scaffold MDK2 mod project"
```

---

## Task 2: API spike — verify `HkRagdollConstraintData` is mod-accessible

**Why:** The spec's #1 open question. If `HkRagdollConstraintData` is not exposed to mod assemblies, the whole approach changes (fall back to `HkBallAndSocketConstraintData` + custom limiter, see Task 18).

**Files:**
- Create: `Spike.cs` (temporary — deleted at end of task)

- [ ] **Step 2.1: Write the spike file**

Path: `Spike.cs`
```csharp
using System;
using Havok;
using Sandbox.ModAPI;
using VRage.Game.Components;

namespace Balljoint
{
    // TEMPORARY — delete after spike verification. Goal: confirm that the
    // mod-API surface exposes HkRagdollConstraintData and its cone/twist
    // limit setters from a mod assembly. If this file fails to compile,
    // see Task 18 for the fallback path.
    [MySessionComponentDescriptor(MyUpdateOrder.NoUpdate)]
    public class BallJointSpike : MySessionComponentBase
    {
        public override void LoadData()
        {
            // We don't actually call this — we just need it to compile.
            var data = new HkRagdollConstraintData();
            data.SetSolvingMethod(HkSolvingMethod.MethodStabilized);
            data.MaxFrictionTorque = 1f;

            // Probe the limit-setter surface. The exact API may differ; we'll
            // discover the right names by attempting each plausible variant.
            // The decompiled internal types show ConeMin/ConeMax/PlaneMin/PlaneMax/
            // TwistMin/TwistMax as properties or setter methods. If none of
            // the names below compile, swap them for whatever IntelliSense
            // surfaces in your IDE and update the comment with the verified set.
            data.ConeMin = -0.5f;
            data.ConeMax =  0.5f;
            data.PlaneMin = -0.5f;
            data.PlaneMax =  0.5f;
            data.TwistMin = -0.5f;
            data.TwistMax =  0.5f;
            MyAPIGateway.Utilities.ShowMessage("Spike", "HkRagdollConstraintData accessible");
        }
    }
}
```

- [ ] **Step 2.2: Attempt to build**

Run:
```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug 2>&1 | tee /tmp/spike-build.log
```

- [ ] **Step 2.3: Triage build result**

**If build succeeds with the property names as written above:** record the verified API surface in a comment at the top of `BallJointConstraint.cs` (created in Task 9). Skip Task 18.

**If build fails on the limit property names:** read the compiler errors. They will point at which names don't exist. Try the following alternative shapes in order, rebuilding after each:

Variant A — separate Setter methods:
```csharp
data.SetConeAngle(-0.5f, 0.5f);
data.SetPlaneAngle(-0.5f, 0.5f);
data.SetTwistAngle(-0.5f, 0.5f);
```

Variant B — combined Setter:
```csharp
data.SetAngularLimits(coneMin: -0.5f, coneMax: 0.5f,
                      planeMin: -0.5f, planeMax: 0.5f,
                      twistMin: -0.5f, twistMax: 0.5f);
```

Variant C — fields on the data struct accessed via `ref`:
```csharp
var lim = data.LimitInfo;
lim.ConeMin = -0.5f; lim.ConeMax = 0.5f;
lim.PlaneMin = -0.5f; lim.PlaneMax = 0.5f;
lim.TwistMin = -0.5f; lim.TwistMax = 0.5f;
data.LimitInfo = lim;
```

If none of A/B/C compiles, decompile `HkRagdollConstraintData` from `C:/Users/Voxar/Work/space/code-mcp/Decompiled/` using:
```bash
grep -rn "class HkRagdollConstraintData\|HkRagdollConstraintData" "C:/Users/Voxar/Work/space/code-mcp/Decompiled" --include="*.cs" --include="*.il"
```
Use the discovered surface. **If `HkRagdollConstraintData` is not in the mod-accessible reference set at all** (i.e. `Havok` namespace isn't visible to your mod assembly), the spike has failed: proceed to Task 18 (fallback constraint).

- [ ] **Step 2.4: Game-side sanity check (only if build succeeded)**

Run the SE MCP launch + inject flow:
```
mcp__plugin_se-mcp_se-mcp__game_launch
mcp__plugin_se-mcp_se-mcp__plugin_inject
mcp__plugin_se-mcp_se-mcp__game_status
```
Load any world. Confirm the "Spike" message appears once. If the game errors out at session init with a `TypeLoadException` or similar on `HkRagdollConstraintData`, the type compiles against the mod-API reference assemblies but isn't actually available at runtime — that's the same failure mode as a compile error. Proceed to Task 18.

- [ ] **Step 2.5: Document and clean up**

Write findings to `docs/superpowers/specs/2026-05-19-balljoint-design.md` under "API uncertainty" as a closing paragraph (one of: "Verified — Ragdoll exposed with property setters" / "Verified — Ragdoll exposed via SetConeAngle/SetPlaneAngle/SetTwistAngle method group" / "Verified — Ragdoll NOT exposed; fallback path taken").

Delete `Spike.cs`:
```bash
rm "C:/Users/Voxar/Work/space/Mods/Balljoint/Spike.cs"
```

- [ ] **Step 2.6: Commit**

```bash
git add Spike.cs docs/superpowers/specs/2026-05-19-balljoint-design.md && git rm Spike.cs 2>/dev/null; git add -u && git commit -m "spike: verify HkRagdollConstraintData mod-API surface"
```

---

## Task 3: SBC block definitions

**Files:**
- Create: `Content/Data/CubeBlocks/BallJoint.sbc`
- Create: `Content/Data/EntityComponents.sbc`
- Create: `Content/Data/EntityContainers.sbc`

- [ ] **Step 3.1: Write `BallJoint.sbc`**

Path: `Content/Data/CubeBlocks/BallJoint.sbc`

Cost numbers below are mirrored from vanilla `LargeAdvancedRotor` (defined around line 487 of `C:/Users/Voxar/Work/space/code-mcp/Decompiled/Content/Data/CubeBlocks/CubeBlocks_Mechanical.sbc`) and `LargeHingeHead`. If you want to tune, do it now while it's easy.

```xml
<?xml version="1.0" encoding="utf-8"?>
<Definitions xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
             xmlns:xsd="http://www.w3.org/2001/XMLSchema">
  <CubeBlocks>

    <!-- Base / socket -->
    <Definition xsi:type="MyObjectBuilder_TerminalBlockDefinition">
      <Id>
        <TypeId>TerminalBlock</TypeId>
        <SubtypeId>BallJointLarge</SubtypeId>
      </Id>
      <DisplayName>Ball Joint</DisplayName>
      <Icon>Textures\GUI\Icons\Cubes\Hinge.dds</Icon>
      <Description>Cone-limited ball joint socket. Holds the ball top part. Configure cone half-angle, twist limit, and friction in the terminal.</Description>
      <CubeSize>Large</CubeSize>
      <BlockTopology>TriangleMesh</BlockTopology>
      <Size x="1" y="1" z="1"/>
      <ModelOffset x="0" y="0" z="0"/>
      <Model>Models\Cubes\Large\LargeAdvancedStator.mwm</Model>
      <Components>
        <Component Subtype="SteelPlate" Count="15"/>
        <Component Subtype="Construction" Count="10"/>
        <Component Subtype="LargeTube" Count="4"/>
        <Component Subtype="Motor" Count="4"/>
        <Component Subtype="Computer" Count="2"/>
        <Component Subtype="SteelPlate" Count="5"/>
      </Components>
      <CriticalComponent Subtype="Motor" Index="0"/>
      <MountPoints>
        <MountPoint Side="Bottom" StartX="0.0" StartY="0.0" EndX="1.0" EndY="1.0"/>
      </MountPoints>
      <BuildProgressModels>
        <Model BuildPercentUpperBound="0.33" File="Models\Cubes\Large\LargeAdvancedStatorConstruction_1.mwm"/>
        <Model BuildPercentUpperBound="0.66" File="Models\Cubes\Large\LargeAdvancedStatorConstruction_2.mwm"/>
        <Model BuildPercentUpperBound="1.00" File="Models\Cubes\Large\LargeAdvancedStatorConstruction_3.mwm"/>
      </BuildProgressModels>
      <BlockPairName>BallJoint</BlockPairName>
      <EdgeType>Light</EdgeType>
      <BuildTimeSeconds>16</BuildTimeSeconds>
      <DamageEffectName>Damage_Electrical_Damaged</DamageEffectName>
      <DamagedSound>ParticleElectrical</DamagedSound>
      <PrimarySound>BlockRotorLarge</PrimarySound>
      <ActionSound>BlockRotor</ActionSound>
      <DestroyEffect>BlockDestroyedExplosion_Large</DestroyEffect>
      <DestroySound>WepSmallWarheadExpl</DestroySound>
      <PCU>100</PCU>
      <IsAirTight>false</IsAirTight>
    </Definition>

    <!-- Top / ball -->
    <Definition xsi:type="MyObjectBuilder_TerminalBlockDefinition">
      <Id>
        <TypeId>TerminalBlock</TypeId>
        <SubtypeId>BallJointHeadLarge</SubtypeId>
      </Id>
      <DisplayName>Ball Joint Head</DisplayName>
      <Public>false</Public>
      <GuiVisible>false</GuiVisible>
      <Icon>Textures\GUI\Icons\Cubes\HingeHead.dds</Icon>
      <Description>Top part of a ball joint. Spawned automatically by the socket; do not place directly.</Description>
      <CubeSize>Large</CubeSize>
      <BlockTopology>TriangleMesh</BlockTopology>
      <Size x="1" y="1" z="1"/>
      <Model>Models\Cubes\Large\LargeHingeHead.mwm</Model>
      <Components>
        <Component Subtype="SteelPlate" Count="10"/>
        <Component Subtype="Construction" Count="6"/>
        <Component Subtype="LargeTube" Count="2"/>
        <Component Subtype="Motor" Count="2"/>
        <Component Subtype="SteelPlate" Count="4"/>
      </Components>
      <CriticalComponent Subtype="Motor" Index="0"/>
      <MountPoints>
        <MountPoint Side="Bottom" StartX="0.0" StartY="0.0" EndX="1.0" EndY="1.0"/>
      </MountPoints>
      <BlockPairName>BallJointHead</BlockPairName>
      <EdgeType>Light</EdgeType>
      <BuildTimeSeconds>10</BuildTimeSeconds>
      <PCU>0</PCU>
      <IsAirTight>false</IsAirTight>
    </Definition>

  </CubeBlocks>
</Definitions>
```

- [ ] **Step 3.2: Write `EntityComponents.sbc`**

Path: `Content/Data/EntityComponents.sbc`

Two `ModStorageComponent` registrations — one Guid per block type. **Generate two fresh Guids now** (e.g., from `uuidgen` or `[guid]::NewGuid()` in PowerShell). Replace `XXXXXXXX-…` below with your generated Guids. **These Guids never change** — they are the schema identity in save files.

```xml
<?xml version="1.0" encoding="utf-8"?>
<Definitions xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
             xmlns:xsd="http://www.w3.org/2001/XMLSchema">
  <EntityComponents>
    <EntityComponent xsi:type="MyObjectBuilder_ModStorageComponentDefinition">
      <Id>
        <TypeId>ModStorageComponent</TypeId>
        <SubtypeId>BallJointBase</SubtypeId>
      </Id>
      <RegisteredStorageGuids>
        <guid>REPLACE-WITH-FRESH-GUID-FOR-BASE</guid>
      </RegisteredStorageGuids>
    </EntityComponent>
    <EntityComponent xsi:type="MyObjectBuilder_ModStorageComponentDefinition">
      <Id>
        <TypeId>ModStorageComponent</TypeId>
        <SubtypeId>BallJointTop</SubtypeId>
      </Id>
      <RegisteredStorageGuids>
        <guid>REPLACE-WITH-FRESH-GUID-FOR-TOP</guid>
      </RegisteredStorageGuids>
    </EntityComponent>
  </EntityComponents>
</Definitions>
```

Generate Guids:
```powershell
[guid]::NewGuid(); [guid]::NewGuid()
```
Save both Guids in a scratch note — you'll repeat them in `BallJointStorage.cs` (Task 4).

- [ ] **Step 3.3: Write `EntityContainers.sbc`**

Path: `Content/Data/EntityContainers.sbc`

Attaches `MyGameLogicComponent` to each block type. The `Component` `Type` value must exactly match the class name we'll use in C# (Task 5 and Task 7).

```xml
<?xml version="1.0" encoding="utf-8"?>
<Definitions xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
             xmlns:xsd="http://www.w3.org/2001/XMLSchema">
  <EntityContainers>
    <EntityContainer>
      <Id>
        <TypeId>EntityContainer</TypeId>
        <SubtypeId>BallJointLarge</SubtypeId>
      </Id>
      <DefaultComponents>
        <Component Type="BallJointBaseLogic"/>
      </DefaultComponents>
    </EntityContainer>
    <EntityContainer>
      <Id>
        <TypeId>EntityContainer</TypeId>
        <SubtypeId>BallJointHeadLarge</SubtypeId>
      </Id>
      <DefaultComponents>
        <Component Type="BallJointTopLogic"/>
      </DefaultComponents>
    </EntityContainer>
  </EntityContainers>
</Definitions>
```

- [ ] **Step 3.4: Build and check**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Expected: build succeeds. SBC files don't affect the build, but the analyzer will at least confirm no project regression.

- [ ] **Step 3.5: In-game smoke check (G-menu visibility)**

```
mcp__plugin_se-mcp_se-mcp__game_launch
mcp__plugin_se-mcp_se-mcp__plugin_inject
```
Load a creative world. Open the G-menu, search "Ball Joint". Expected: `Ball Joint` block visible; `Ball Joint Head` is NOT visible (it's `GuiVisible=false`). Don't try to build it yet — without the component the model will just place as an inert block, which is fine to confirm the model path resolves.

- [ ] **Step 3.6: Commit**

```bash
git add Content/ && git commit -m "feat: SBC definitions for ball joint base + top"
```

---

## Task 4: Storage helper

**Files:**
- Create: `BallJointStorage.cs`

- [ ] **Step 4.1: Write `BallJointStorage.cs`**

Path: `BallJointStorage.cs`. **Replace both Guid strings with the same Guids you put in `EntityComponents.sbc` (Task 3.2).** Mismatch = state silently fails to persist.

```csharp
using System;
using System.Globalization;
using VRage.Game.ModAPI;

namespace Balljoint
{
    // Helpers for reading/writing per-block settings via MyModStorageComponent.
    // Storage guids must match Content/Data/EntityComponents.sbc — if they
    // diverge, save data never persists (the engine silently strips
    // unregistered guids on save).
    internal static class BallJointStorage
    {
        // Replace with the Guid you put in EntityComponents.sbc -> BallJointBase.
        public static readonly Guid BaseGuid = new Guid("REPLACE-WITH-FRESH-GUID-FOR-BASE");
        // Replace with the Guid you put in EntityComponents.sbc -> BallJointTop.
        public static readonly Guid TopGuid  = new Guid("REPLACE-WITH-FRESH-GUID-FOR-TOP");

        public struct BaseState
        {
            public float ConeRad;       // half-angle, radians
            public float TwistRad;      // ±limit, radians
            public float Friction;      // N·m
            public long  TopEntityId;   // 0 if detached

            public static BaseState Default => new BaseState
            {
                ConeRad     = (float)(45.0 * Math.PI / 180.0),
                TwistRad    = (float)(45.0 * Math.PI / 180.0),
                Friction    = 1000f,
                TopEntityId = 0L
            };
        }

        public static BaseState LoadBase(IMyEntity entity)
        {
            var s = BaseState.Default;
            var store = entity.Storage;
            if (store == null) return s;
            string raw;
            if (!store.TryGetValue(BaseGuid, out raw) || string.IsNullOrEmpty(raw)) return s;
            // Format: "cone;twist;friction;topId"
            var parts = raw.Split(';');
            if (parts.Length >= 1) float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out s.ConeRad);
            if (parts.Length >= 2) float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out s.TwistRad);
            if (parts.Length >= 3) float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out s.Friction);
            if (parts.Length >= 4) long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out s.TopEntityId);
            return s;
        }

        public static void SaveBase(IMyEntity entity, BaseState s)
        {
            if (entity.Storage == null) entity.Storage = new MyModStorageComponent();
            entity.Storage[BaseGuid] = string.Format(CultureInfo.InvariantCulture,
                "{0};{1};{2};{3}", s.ConeRad, s.TwistRad, s.Friction, s.TopEntityId);
        }

        public static long LoadTopBaseId(IMyEntity entity)
        {
            var store = entity.Storage;
            string raw;
            if (store == null || !store.TryGetValue(TopGuid, out raw) || string.IsNullOrEmpty(raw)) return 0L;
            long v;
            long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
            return v;
        }

        public static void SaveTopBaseId(IMyEntity entity, long baseId)
        {
            if (entity.Storage == null) entity.Storage = new MyModStorageComponent();
            entity.Storage[TopGuid] = baseId.ToString(CultureInfo.InvariantCulture);
        }
    }
}
```

- [ ] **Step 4.2: Build**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Expected: success. If you see "MyModStorageComponent could not be found", the `using VRage.Game.ModAPI;` is wrong — check Mirror's session for the right namespace (`VRage.Game.ModAPI` should be correct; `MyModStorageComponent` is also reachable via `VRage.Game.Components.MyModStorageComponent`).

- [ ] **Step 4.3: Commit**

```bash
git add BallJointStorage.cs && git commit -m "feat: BallJointStorage helpers"
```

---

## Task 5: Top component

**Files:**
- Create: `BallJointTopLogic.cs`

- [ ] **Step 5.1: Write `BallJointTopLogic.cs`**

Path: `BallJointTopLogic.cs`

```csharp
using System.Collections.Generic;
using Sandbox.Common.ObjectBuilders;
using Sandbox.ModAPI;
using VRage.Game.Components;
using VRage.ModAPI;
using VRage.ObjectBuilders;

namespace Balljoint
{
    // Component attached to every BallJointHeadLarge block. Owns its
    // BaseEntityId in mod storage and registers itself in a static
    // lookup so the base component can find it after a save/load.
    [MyEntityComponentDescriptor(typeof(MyObjectBuilder_TerminalBlock), false, "BallJointHeadLarge")]
    public class BallJointTopLogic : MyGameLogicComponent
    {
        private static readonly Dictionary<long, BallJointTopLogic> s_byEntityId = new Dictionary<long, BallJointTopLogic>();

        public long BaseEntityId;

        public static BallJointTopLogic Find(long topEntityId)
        {
            BallJointTopLogic t;
            return s_byEntityId.TryGetValue(topEntityId, out t) ? t : null;
        }

        public override void Init(MyObjectBuilder_EntityBase objectBuilder)
        {
            base.Init(objectBuilder);
            NeedsUpdate = MyEntityUpdateEnum.BEFORE_NEXT_FRAME;
        }

        public override void UpdateOnceBeforeFrame()
        {
            BaseEntityId = BallJointStorage.LoadTopBaseId(Entity);
            s_byEntityId[Entity.EntityId] = this;
        }

        public override void Close()
        {
            s_byEntityId.Remove(Entity.EntityId);
            base.Close();
        }

        public void SetBaseId(long baseId)
        {
            BaseEntityId = baseId;
            if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
                BallJointStorage.SaveTopBaseId(Entity, baseId);
        }
    }
}
```

- [ ] **Step 5.2: Build**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Expected: success. If the `MyEntityComponentDescriptor` overload differs, check the Mirror mod or any other recent SE mod — the standard signature is `(typeof(MyObjectBuilder_XXX), bool useEntityUpdate, params string[] subtypeIds)`.

- [ ] **Step 5.3: Commit**

```bash
git add BallJointTopLogic.cs && git commit -m "feat: BallJointTopLogic component with EntityId registry"
```

---

## Task 6: Session scaffold + terminal control registration

**Files:**
- Create: `BallJointSession.cs`

- [ ] **Step 6.1: Write `BallJointSession.cs` (initial — controls visible only, no setters yet)**

Path: `BallJointSession.cs`

```csharp
using System.Collections.Generic;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Interfaces.Terminal;
using VRage.Game.Components;
using VRage.Utils;

namespace Balljoint
{
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class BallJointSession : MySessionComponentBase
    {
        public const string ControlIdPrefix = "Balljoint.";
        private const string SubtypeBase = "BallJointLarge";

        private static bool s_controlsRegistered;
        private static readonly List<IMyTerminalControl> s_controls = new List<IMyTerminalControl>();

        public static BallJointSession Instance { get; private set; }

        public override void LoadData()
        {
            Instance = this;
            RegisterControlsOnce();
        }

        protected override void UnloadData()
        {
            Instance = null;
        }

        public override void UpdateAfterSimulation()
        {
            // Reattach-when-touched poll lives here in Task 14.
        }

        private static void RegisterControlsOnce()
        {
            if (s_controlsRegistered) return;
            s_controlsRegistered = true;

            // Visibility predicate — applied to every control. Returns true
            // only for our base block, so vanilla terminal blocks are
            // unaffected.
            System.Func<IMyTerminalBlock, bool> visibleOnOurBase = b =>
                b != null && b.BlockDefinition.SubtypeName == SubtypeBase;

            var coneSlider = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlSlider, IMyTerminalBlock>(ControlIdPrefix + "Cone");
            coneSlider.Title = MyStringId.GetOrCompute("Cone half-angle");
            coneSlider.Tooltip = MyStringId.GetOrCompute("Maximum swing angle from rest, in degrees. 0 = fully locked off-axis, 89 = nearly hemispherical.");
            coneSlider.SetLimits(0f, 89f);
            coneSlider.Visible = visibleOnOurBase;
            coneSlider.Getter = b => 45f;   // wired to real state in Task 12
            coneSlider.Setter = (b, v) => { /* wired in Task 12 */ };
            coneSlider.Writer = (b, sb) => sb.AppendFormat("{0:F0}°", 45);
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(coneSlider);
            s_controls.Add(coneSlider);

            var twistSlider = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlSlider, IMyTerminalBlock>(ControlIdPrefix + "Twist");
            twistSlider.Title = MyStringId.GetOrCompute("Twist limit");
            twistSlider.Tooltip = MyStringId.GetOrCompute("Maximum rotation around the joint's own axis (degrees). 0 = locked twist.");
            twistSlider.SetLimits(0f, 180f);
            twistSlider.Visible = visibleOnOurBase;
            twistSlider.Getter = b => 45f;
            twistSlider.Setter = (b, v) => { };
            twistSlider.Writer = (b, sb) => sb.AppendFormat("{0:F0}°", 45);
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(twistSlider);
            s_controls.Add(twistSlider);

            var frictionSlider = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlSlider, IMyTerminalBlock>(ControlIdPrefix + "Friction");
            frictionSlider.Title = MyStringId.GetOrCompute("Friction");
            frictionSlider.Tooltip = MyStringId.GetOrCompute("Resistive torque applied to motion (N·m). Higher = stiffer joint.");
            frictionSlider.SetLimits(0f, 50000f);
            frictionSlider.Visible = visibleOnOurBase;
            frictionSlider.Getter = b => 1000f;
            frictionSlider.Setter = (b, v) => { };
            frictionSlider.Writer = (b, sb) => sb.AppendFormat("{0:F0} N·m", 1000);
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(frictionSlider);
            s_controls.Add(frictionSlider);

            var attachBtn = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlButton, IMyTerminalBlock>(ControlIdPrefix + "Attach");
            attachBtn.Title = MyStringId.GetOrCompute("Attach");
            attachBtn.Tooltip = MyStringId.GetOrCompute("Attach a free ball top part if one is within range and within cone limits.");
            attachBtn.Visible = visibleOnOurBase;
            attachBtn.Enabled = b => true;     // refined in Task 13
            attachBtn.Action = b => { };       // wired in Task 13
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(attachBtn);
            s_controls.Add(attachBtn);

            var detachBtn = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlButton, IMyTerminalBlock>(ControlIdPrefix + "Detach");
            detachBtn.Title = MyStringId.GetOrCompute("Detach");
            detachBtn.Tooltip = MyStringId.GetOrCompute("Release the attached ball. It becomes a free-floating subgrid.");
            detachBtn.Visible = visibleOnOurBase;
            detachBtn.Enabled = b => true;     // refined in Task 13
            detachBtn.Action = b => { };       // wired in Task 13
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(detachBtn);
            s_controls.Add(detachBtn);
        }
    }
}
```

- [ ] **Step 6.2: Build**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Expected: success. If you see analyzer warnings about `params` lambdas or null-conditionals, ignore them — LangVersion 6 means we can't use `?.` on lambda params, but the code above avoids that.

- [ ] **Step 6.3: In-game check**

```
mcp__plugin_se-mcp_se-mcp__game_launch
mcp__plugin_se-mcp_se-mcp__plugin_inject
```
Load a creative world. The block still has no logic on its base side (Task 7 wires that), but if you place a `Ball Joint` block its terminal should show the 5 controls. Sliders won't actually do anything yet — that's expected.

- [ ] **Step 6.4: Commit**

```bash
git add BallJointSession.cs && git commit -m "feat: session + visible-only terminal controls"
```

---

## Task 7: Base component skeleton

**Files:**
- Create: `BallJointBaseLogic.cs`

- [ ] **Step 7.1: Write `BallJointBaseLogic.cs` (skeleton — no spawn/constraint yet)**

Path: `BallJointBaseLogic.cs`

```csharp
using System.Collections.Generic;
using Sandbox.Common.ObjectBuilders;
using Sandbox.ModAPI;
using VRage.Game.Components;
using VRage.ModAPI;
using VRage.ObjectBuilders;

namespace Balljoint
{
    [MyEntityComponentDescriptor(typeof(MyObjectBuilder_TerminalBlock), false, "BallJointLarge")]
    public class BallJointBaseLogic : MyGameLogicComponent
    {
        private static readonly Dictionary<long, BallJointBaseLogic> s_byEntityId = new Dictionary<long, BallJointBaseLogic>();

        // Live state — cached in memory and persisted to storage on change.
        public BallJointStorage.BaseState State;
        public bool IsAttached { get; private set; }
        public BallJointTopLogic Top { get; private set; }

        public static BallJointBaseLogic Find(long baseEntityId)
        {
            BallJointBaseLogic b;
            return s_byEntityId.TryGetValue(baseEntityId, out b) ? b : null;
        }

        public static IEnumerable<BallJointBaseLogic> All => s_byEntityId.Values;

        public override void Init(MyObjectBuilder_EntityBase objectBuilder)
        {
            base.Init(objectBuilder);
            NeedsUpdate = MyEntityUpdateEnum.BEFORE_NEXT_FRAME;
        }

        public override void UpdateOnceBeforeFrame()
        {
            State = BallJointStorage.LoadBase(Entity);
            s_byEntityId[Entity.EntityId] = this;

            // Task 8 puts the spawn-on-build / reconnect-on-load decision here.
        }

        public override void Close()
        {
            // Task 10 disposes the constraint here on server.
            s_byEntityId.Remove(Entity.EntityId);
            base.Close();
        }

        public void Persist()
        {
            if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
                BallJointStorage.SaveBase(Entity, State);
        }

        // Setters used by Task 12 (terminal sliders) and Task 11 (MP messages).
        public void SetCone(float coneRad)
        {
            State.ConeRad = coneRad;
            Persist();
            // Task 9/10 will push to live constraint here.
        }

        public void SetTwist(float twistRad)
        {
            State.TwistRad = twistRad;
            Persist();
        }

        public void SetFriction(float friction)
        {
            State.Friction = friction;
            Persist();
        }
    }
}
```

- [ ] **Step 7.2: Build**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Expected: success.

- [ ] **Step 7.3: Commit**

```bash
git add BallJointBaseLogic.cs && git commit -m "feat: BallJointBaseLogic skeleton"
```

---

## Task 8: Spawn-on-build (top subgrid creation)

**Files:**
- Modify: `BallJointBaseLogic.cs`

- [ ] **Step 8.1: Add spawn logic to `UpdateOnceBeforeFrame`**

Modify `BallJointBaseLogic.cs`. Replace the existing `UpdateOnceBeforeFrame` body with this:

```csharp
public override void UpdateOnceBeforeFrame()
{
    State = BallJointStorage.LoadBase(Entity);
    s_byEntityId[Entity.EntityId] = this;

    // Server is sole authority for spawn + attachment.
    if (MyAPIGateway.Multiplayer != null && !MyAPIGateway.Multiplayer.IsServer) return;

    if (State.TopEntityId != 0L)
    {
        // Reconnect path — session.UpdateAfterSimulation does the lookup
        // (Task 16). Don't try to attach here; the top entity may not have
        // finished spawning yet.
        return;
    }

    // Fresh build — spawn a top subgrid above us.
    SpawnTopGrid();
}
```

- [ ] **Step 8.2: Add the `SpawnTopGrid` method**

Append to `BallJointBaseLogic.cs` (above the closing `}` of the class):

```csharp
private void SpawnTopGrid()
{
    // Position: 0.5m above the socket center along the block's local Up.
    var blockEntity = Entity as Sandbox.ModAPI.IMyCubeBlock;
    if (blockEntity == null) return;
    var baseWorld = blockEntity.WorldMatrix;
    var spawnPos = baseWorld.Translation + baseWorld.Up * 0.5;
    var spawnMatrix = VRageMath.MatrixD.CreateWorld(spawnPos, baseWorld.Forward, baseWorld.Up);

    var topBlockOB = new VRage.Game.MyObjectBuilder_CubeBlock
    {
        SubtypeName = "BallJointHeadLarge",
        EntityId = 0L,
        Min = new SerializableVector3I(0, 0, 0),
        BlockOrientation = new SerializableBlockOrientation(VRage.Game.Base6Directions.Direction.Forward, VRage.Game.Base6Directions.Direction.Up),
        ColorMaskHSV = new SerializableVector3(0f, -1f, 0f),
        Owner = blockEntity.OwnerId,
        ShareMode = MyOwnershipShareModeEnum.None
    };

    var gridOB = new VRage.Game.MyObjectBuilder_CubeGrid
    {
        GridSizeEnum = VRage.Game.MyCubeSize.Large,
        IsStatic = false,
        PositionAndOrientation = new VRage.MyPositionAndOrientation(spawnMatrix),
        EntityId = 0L,
        DisplayName = "Ball Joint Head",
        DampenersEnabled = false,
        Editable = true,
        CreatePhysics = true,
        DestructibleBlocks = true,
        IsRespawnGrid = false
    };
    gridOB.CubeBlocks.Add(topBlockOB);

    MyAPIGateway.Entities.CreateFromObjectBuilderParallel(gridOB, false, OnTopSpawned);
}

private void OnTopSpawned(IMyEntity gridEntity)
{
    if (gridEntity == null || gridEntity.MarkedForClose) return;
    var grid = gridEntity as Sandbox.ModAPI.IMyCubeGrid;
    if (grid == null) return;
    MyAPIGateway.Entities.AddEntity(grid, true);

    // Find our block on the new grid.
    var blocks = new List<VRage.Game.ModAPI.IMySlimBlock>();
    grid.GetBlocks(blocks, b => b.FatBlock != null && b.BlockDefinition.Id.SubtypeName == "BallJointHeadLarge");
    if (blocks.Count == 0) return;
    var topBlock = blocks[0].FatBlock as Sandbox.ModAPI.IMyCubeBlock;
    if (topBlock == null) return;

    // Wait one frame for the top's logic component to register itself in
    // the static dictionary, then attach. Setting NeedsUpdate causes
    // UpdateBeforeSimulation to fire once next tick.
    State.TopEntityId = topBlock.EntityId;
    Persist();
    NeedsUpdate |= MyEntityUpdateEnum.EACH_FRAME;
}

public override void UpdateBeforeSimulation()
{
    if (MyAPIGateway.Multiplayer != null && !MyAPIGateway.Multiplayer.IsServer) return;
    if (IsAttached) { NeedsUpdate &= ~MyEntityUpdateEnum.EACH_FRAME; return; }
    if (State.TopEntityId == 0L) { NeedsUpdate &= ~MyEntityUpdateEnum.EACH_FRAME; return; }

    var top = BallJointTopLogic.Find(State.TopEntityId);
    if (top == null) return;     // top not registered yet — try again next frame

    top.SetBaseId(Entity.EntityId);
    Attach(top);
}

internal void Attach(BallJointTopLogic top)
{
    Top = top;
    IsAttached = true;
    // Task 9 + 10 plug the Havok constraint creation in here.
}

internal void Detach()
{
    // Task 10 disposes the constraint here.
    Top = null;
    IsAttached = false;
    State.TopEntityId = 0L;
    Persist();
}
```

- [ ] **Step 8.3: Add `using` statements at the top of `BallJointBaseLogic.cs`**

Make sure these are present:
```csharp
using Sandbox.Common.ObjectBuilders;
using Sandbox.ModAPI;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.ObjectBuilders;
using VRageMath;
```

- [ ] **Step 8.4: Build**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Expected: success. If any of the types (`SerializableVector3I`, `MyObjectBuilder_CubeGrid`, etc.) aren't found, add the namespace `VRage.Game.ObjectBuilders.Definitions` or `VRageMath` accordingly — Mirror mod doesn't use these so look in `C:/Users/Voxar/Work/space/code-mcp/Decompiled/VRage.Game/` for the correct namespace.

- [ ] **Step 8.5: In-game smoke check**

Launch + inject. Build a `Ball Joint` block in creative. Expected: a `Ball Joint Head` block spawns 0.5m above as a separate floating grid (no constraint yet — it'll just sit there or drift). Verify with:
```
mcp__plugin_se-mcp_se-mcp__grid_list
```
You should see two grids: the build base and a new "Ball Joint Head" grid. If only one appears, check the log via `mcp__plugin_se-mcp_se-mcp__events_read` for spawn errors.

- [ ] **Step 8.6: Commit**

```bash
git add BallJointBaseLogic.cs && git commit -m "feat: spawn top subgrid on build"
```

---

## Task 9: Constraint wrapper (HkBallAndSocketConstraintData)

**Files:**
- Modify: `Balljoint.csproj` (add HavokWrapper.dll reference + MDK01 suppression)
- Create: `BallJointConstraint.cs`

**Why this is BallAndSocket, not Ragdoll:** Task 2 (API spike) found that `HkRagdollConstraintData` has no public constructor in the mod-accessible surface — instances can only be created internally by the engine from ragdoll HKX files. `HkBallAndSocketConstraintData` is the only mod-instantiable constraint type that allows free 3-DOF rotation. This task creates the Havok-side joint (a pure point constraint, no limits). The software cone/twist limit enforcement lives in **Task 18**, which is now mandatory.

- [ ] **Step 9.1: Add HavokWrapper.dll reference to the csproj**

The MDK2 References package doesn't include `HavokWrapper.dll`. Add it manually. The DLL lives in the SE install's `Bin64/` directory; the spike subagent already verified it exists on this machine.

Find the install path:
```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint"
ls "C:/Program Files (x86)/Steam/steamapps/common/SpaceEngineers/Bin64/HavokWrapper.dll" 2>&1
```
If that path is wrong, search common alternates:
```bash
ls "C:/Program Files/Steam/steamapps/common/SpaceEngineers/Bin64/HavokWrapper.dll" 2>&1
ls "D:/SteamLibrary/steamapps/common/SpaceEngineers/Bin64/HavokWrapper.dll" 2>&1
```
Or grep for it in Mal.Mdk2.References to see if the package exposes a `$(SpaceEngineersBin64)` property:
```bash
grep -rn "SpaceEngineersBin64\|Bin64" ~/.nuget/packages/mal.mdk2.references/ 2>/dev/null | head
```

Add to `Balljoint.csproj` before the closing `</Project>` (use `$(SpaceEngineersBin64)` if MDK2 exposes it; otherwise hardcode the verified path):

```xml
  <ItemGroup>
    <!-- HavokWrapper.dll is NOT in Mal.Mdk2.References. Add it explicitly so
         we can construct HkBallAndSocketConstraintData / HkConstraint /
         HkRigidBody from mod code. Required by BallJointConstraint.cs and
         BallJointSoftwareLimiter logic. -->
    <Reference Include="HavokWrapper">
      <HintPath>$(SpaceEngineersBin64)\HavokWrapper.dll</HintPath>
      <Private>false</Private>
    </Reference>
  </ItemGroup>
```

If `$(SpaceEngineersBin64)` is not set by MDK2.References (test by building once with it — if MSBuild logs warn that the reference can't be resolved, fall back to hardcoded path), replace the HintPath with the verified absolute path, e.g. `C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64\HavokWrapper.dll`.

- [ ] **Step 9.2: Write `BallJointConstraint.cs`**

Path: `BallJointConstraint.cs`

```csharp
// MDK01 is the analyzer rule that bans the Havok namespace from mod code.
// We deliberately use HkBallAndSocketConstraintData (it's the only
// mod-instantiable constraint that gives us 3-DOF rotation), so we
// suppress MDK01 for this file. See Task 2 spike findings in the spec.
#pragma warning disable MDK01

using Havok;
using Sandbox.Engine.Physics;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRageMath;

namespace Balljoint
{
    // Creates and disposes the Havok ball-and-socket constraint between a
    // base block's grid and a top block's grid. Server only — never called
    // from a client. This is a pure 3-DOF point joint; cone and twist
    // limits are enforced in software in BallJointBaseLogic (Task 18),
    // NOT here.
    internal sealed class BallJointConstraint
    {
        public HkConstraint Hk;

        // baseBlock's grid is body A; topBlock's grid is body B.
        // The friction parameter is ignored at the Havok layer — friction
        // is applied as an angular damping impulse in Task 18.
        public bool Create(IMyCubeBlock baseBlock, IMyCubeBlock topBlock)
        {
            var bodyA = baseBlock.CubeGrid.Physics as MyPhysicsBody;
            var bodyB = topBlock.CubeGrid.Physics as MyPhysicsBody;
            if (bodyA == null || bodyB == null) return false;
            var rbA = bodyA.RigidBody;
            var rbB = bodyB.RigidBody;
            if (rbA == null || rbB == null) return false;
            if (rbA == rbB) return false; // same body — Havok rejects

            // Pivot: the socket center. In base's local space it's 0.5m above
            // the block origin along local Up; in top's local space it's 0.5m
            // below the block origin along local Up (because the top sits
            // above the base when first spawned).
            var baseLocal = baseBlock.LocalMatrix;
            var topLocal  = topBlock.LocalMatrix;
            var pivotBaseLocal = baseLocal.Translation + baseLocal.Up * (baseBlock.CubeGrid.GridSize * 0.5f);
            var pivotTopLocal  = topLocal.Translation  + topLocal.Up  * (topBlock.CubeGrid.GridSize * -0.5f);

            var data = new HkBallAndSocketConstraintData();
            data.SetSolvingMethod(HkSolvingMethod.MethodStabilized);
            // MyPhysicsExtensions.SetInBodySpace (decompiled at
            // MyPhysicsExtensions.cs:138) handles welded-body transform
            // chaining. If that extension isn't reachable from a mod, fall
            // back to SetInBodySpaceInternal(ref pivotA, ref pivotB).
            var pivA = (Vector3)pivotBaseLocal;
            var pivB = (Vector3)pivotTopLocal;
            data.SetInBodySpaceInternal(ref pivA, ref pivB);

            Hk = new HkConstraint(rbA, rbB, data);
            Hk.WantRuntime = true;
            baseBlock.CubeGrid.Physics.AddConstraint(Hk);
            if (!Hk.InWorld)
            {
                baseBlock.CubeGrid.Physics.RemoveConstraint(Hk);
                Hk.Dispose();
                Hk = null;
                return false;
            }
            Hk.Enabled = true;
            rbA.Activate();
            rbB.Activate();
            return true;
        }

        public void Dispose(IMyCubeBlock baseBlock)
        {
            if (Hk == null) return;
            if (baseBlock?.CubeGrid?.Physics != null)
                baseBlock.CubeGrid.Physics.RemoveConstraint(Hk);
            Hk.Dispose();
            Hk = null;
        }
    }
}

#pragma warning restore MDK01
```

- [ ] **Step 9.3: Build**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Expected: success. If the build complains about not finding `HavokWrapper`, the `<HintPath>` in step 9.1 is wrong — fix and retry. If `MyPhysicsBody` is unreachable, the `Sandbox.Engine.Physics` namespace may be sealed; alternative is to use `((dynamic)baseBlock.CubeGrid.Physics).RigidBody` or look at how `Sandbox.ModAPI.IMyEntity.Physics.RigidBody` is exposed — search the decompiled sources.

If `SetInBodySpaceInternal` is internal-only, the proper public path is the extension method at `Sandbox.Engine.Physics.MyPhysicsExtensions.SetInBodySpace` (decompiled). That extension may or may not be reachable from a mod assembly; if not, the `Internal` method should be callable via reflection or `unsafe` access — but try the direct call first.

- [ ] **Step 9.4: Commit**

```bash
git add Balljoint.csproj BallJointConstraint.cs && git commit -m "feat: HkBallAndSocketConstraintData wrapper + HavokWrapper.dll reference"
```

---

## Task 10: Wire constraint into Attach/Detach

**Files:**
- Modify: `BallJointBaseLogic.cs`

- [ ] **Step 10.1: Add the constraint field**

In `BallJointBaseLogic.cs`, add near the top of the class with the other fields:
```csharp
private BallJointConstraint _constraint;
```

- [ ] **Step 10.2: Replace `Attach` and `Detach` with constraint-aware versions**

```csharp
internal void Attach(BallJointTopLogic top)
{
    if (IsAttached) return;
    var baseBlock = Entity as Sandbox.ModAPI.IMyCubeBlock;
    var topBlock = top.Entity as Sandbox.ModAPI.IMyCubeBlock;
    if (baseBlock == null || topBlock == null) return;
    if (baseBlock.CubeGrid?.Physics == null || topBlock.CubeGrid?.Physics == null) return;
    if (baseBlock.CubeGrid == topBlock.CubeGrid) return; // would over-constrain same body

    var c = new BallJointConstraint();
    if (!c.Create(baseBlock, topBlock))
    {
        VRage.Utils.MyLog.Default.WriteLine("[Balljoint] Attach failed: Havok rejected constraint for entity " + Entity.EntityId);
        return;
    }
    _constraint = c;
    Top = top;
    IsAttached = true;
    State.TopEntityId = top.Entity.EntityId;
    Persist();
    top.SetBaseId(Entity.EntityId);
}

internal void Detach()
{
    if (!IsAttached) { return; }
    _constraint?.Dispose(Entity as Sandbox.ModAPI.IMyCubeBlock);
    _constraint = null;
    Top = null;
    IsAttached = false;
    State.TopEntityId = 0L;
    Persist();
}
```

- [ ] **Step 10.3: Slider setters write state and persist**

Cone, twist, and friction don't push to the Havok constraint (it's a pure ball-and-socket — no limits). The software limiter in Task 18 reads `State.ConeRad/TwistRad/Friction` every tick, so the setters just write state and persist. The skeleton setters from Task 7 already do this — they only need a small cleanup pass:

```csharp
public void SetCone(float coneRad)
{
    State.ConeRad = coneRad;
    Persist();
}

public void SetTwist(float twistRad)
{
    State.TwistRad = twistRad;
    Persist();
}

public void SetFriction(float friction)
{
    State.Friction = friction;
    Persist();
}
```

- [ ] **Step 10.4: Dispose constraint on block close**

Replace `Close`:
```csharp
public override void Close()
{
    _constraint?.Dispose(Entity as Sandbox.ModAPI.IMyCubeBlock);
    _constraint = null;
    s_byEntityId.Remove(Entity.EntityId);
    base.Close();
}
```

- [ ] **Step 10.5: Build**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Expected: success.

- [ ] **Step 10.6: In-game smoke check**

Launch + inject. Build a `Ball Joint` block in creative. The top should spawn as before, but now also be constrained: it should hang from the base and behave like a ball in a free socket under gravity — **at this stage cone/twist limits are NOT enforced** (the software limiter lands in Task 18). Confirm the top rotates freely around the joint center and doesn't fly off. Detach is not yet wired to a button — verify only auto-attach works at this stage.

- [ ] **Step 10.7: Commit**

```bash
git add BallJointBaseLogic.cs && git commit -m "feat: create/dispose HkBallAndSocketConstraintData on attach/detach"
```

---

## Task 11: Multiplayer message layer

**Files:**
- Create: `BallJointMessages.cs`
- Modify: `BallJointSession.cs` (register/unregister handler)

- [ ] **Step 11.1: Write `BallJointMessages.cs`**

Path: `BallJointMessages.cs`

```csharp
using System;
using ProtoBuf;
using Sandbox.ModAPI;

namespace Balljoint
{
    [ProtoContract]
    public sealed class BallJointMsg
    {
        public const ushort Channel = 0x4231; // arbitrary stable id ("B1")

        public enum Op : byte
        {
            SetCone = 1,
            SetTwist = 2,
            SetFriction = 3,
            Attach = 4,
            Detach = 5
        }

        [ProtoMember(1)] public Op Operation;
        [ProtoMember(2)] public long BaseEntityId;
        [ProtoMember(3)] public float Value;
        [ProtoMember(4)] public ulong SenderSteamId;
    }

    internal static class BallJointNetwork
    {
        private static bool s_registered;

        public static void Register()
        {
            if (s_registered) return;
            s_registered = true;
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(BallJointMsg.Channel, OnReceive);
        }

        public static void Unregister()
        {
            if (!s_registered) return;
            s_registered = false;
            MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(BallJointMsg.Channel, OnReceive);
        }

        public static void SendToServer(BallJointMsg.Op op, long baseId, float value)
        {
            var msg = new BallJointMsg
            {
                Operation = op,
                BaseEntityId = baseId,
                Value = value,
                SenderSteamId = MyAPIGateway.Multiplayer.MyId
            };
            var bytes = MyAPIGateway.Utilities.SerializeToBinary(msg);
            MyAPIGateway.Multiplayer.SendMessageToServer(BallJointMsg.Channel, bytes);
        }

        private static void OnReceive(ushort handlerId, byte[] data, ulong senderSteamId, bool fromServer)
        {
            BallJointMsg msg;
            try { msg = MyAPIGateway.Utilities.SerializeFromBinary<BallJointMsg>(data); }
            catch (Exception ex)
            {
                VRage.Utils.MyLog.Default.WriteLine("[Balljoint] Bad message: " + ex);
                return;
            }
            if (!MyAPIGateway.Multiplayer.IsServer) return; // clients ignore

            // Authorize: sender must have terminal access to the block.
            var block = MyAPIGateway.Entities.GetEntityById(msg.BaseEntityId) as Sandbox.ModAPI.IMyTerminalBlock;
            if (block == null) return;
            var senderIdentity = MyAPIGateway.Players.TryGetIdentityId(senderSteamId);
            if (senderIdentity != 0 && !block.HasPlayerAccess(senderIdentity)) return;

            var logic = BallJointBaseLogic.Find(msg.BaseEntityId);
            if (logic == null) return;

            switch (msg.Operation)
            {
                case BallJointMsg.Op.SetCone:     logic.SetCone((float)Math.Min(89.0 * Math.PI / 180.0, Math.Max(0.0, msg.Value))); break;
                case BallJointMsg.Op.SetTwist:    logic.SetTwist((float)Math.Min(Math.PI, Math.Max(0.0, msg.Value))); break;
                case BallJointMsg.Op.SetFriction: logic.SetFriction(Math.Min(50000f, Math.Max(0f, msg.Value))); break;
                case BallJointMsg.Op.Attach:      logic.AttemptManualAttach(); break;
                case BallJointMsg.Op.Detach:      logic.Detach(); break;
            }
        }
    }
}
```

- [ ] **Step 11.2: Register/unregister in session**

In `BallJointSession.cs`, change `LoadData` and `UnloadData`:
```csharp
public override void LoadData()
{
    Instance = this;
    RegisterControlsOnce();
    if (MyAPIGateway.Multiplayer != null) BallJointNetwork.Register();
}

protected override void UnloadData()
{
    Instance = null;
    BallJointNetwork.Unregister();
}
```

- [ ] **Step 11.3: Stub `AttemptManualAttach` on the base logic**

In `BallJointBaseLogic.cs`, add:
```csharp
public void AttemptManualAttach()
{
    // Reattach-when-touched logic lives in Task 14; this hook fires the
    // same scan immediately. For now: no-op if no top entity id remembered.
    if (IsAttached) return;
    if (State.TopEntityId == 0L) return;
    var top = BallJointTopLogic.Find(State.TopEntityId);
    if (top != null) Attach(top);
}
```

- [ ] **Step 11.4: Build**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Expected: success. If `ProtoBuf` isn't available, the MDK2 References package should bring it in via `VRage`. If not, use `MyAPIGateway.Utilities.SerializeToBinary<T>` with `[Serializable]` POCOs instead of ProtoBuf — switch the attribute on `BallJointMsg` from `[ProtoContract]/[ProtoMember]` to `[Serializable]` + plain fields.

- [ ] **Step 11.5: Commit**

```bash
git add BallJointMessages.cs BallJointSession.cs BallJointBaseLogic.cs && git commit -m "feat: secure MP message layer"
```

---

## Task 12: Wire slider Setters to messages

**Files:**
- Modify: `BallJointSession.cs`

- [ ] **Step 12.1: Replace the slider Getters/Setters/Writers in `RegisterControlsOnce`**

Replace the placeholder `coneSlider`/`twistSlider`/`frictionSlider` blocks with the real-state versions:

```csharp
// --- Cone slider ---
coneSlider.Getter = b =>
{
    var lg = BallJointBaseLogic.Find(b.EntityId);
    if (lg == null) return 45f;
    return (float)(lg.State.ConeRad * 180.0 / System.Math.PI);
};
coneSlider.Setter = (b, deg) =>
{
    var rad = (float)(deg * System.Math.PI / 180.0);
    if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
    {
        BallJointBaseLogic.Find(b.EntityId)?.SetCone(rad);
    }
    else
    {
        BallJointNetwork.SendToServer(BallJointMsg.Op.SetCone, b.EntityId, rad);
    }
};
coneSlider.Writer = (b, sb) =>
{
    var lg = BallJointBaseLogic.Find(b.EntityId);
    sb.AppendFormat("{0:F0}°", lg == null ? 45.0 : lg.State.ConeRad * 180.0 / System.Math.PI);
};
coneSlider.EnableActions();

// --- Twist slider ---
twistSlider.Getter = b =>
{
    var lg = BallJointBaseLogic.Find(b.EntityId);
    if (lg == null) return 45f;
    return (float)(lg.State.TwistRad * 180.0 / System.Math.PI);
};
twistSlider.Setter = (b, deg) =>
{
    var rad = (float)(deg * System.Math.PI / 180.0);
    if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
        BallJointBaseLogic.Find(b.EntityId)?.SetTwist(rad);
    else
        BallJointNetwork.SendToServer(BallJointMsg.Op.SetTwist, b.EntityId, rad);
};
twistSlider.Writer = (b, sb) =>
{
    var lg = BallJointBaseLogic.Find(b.EntityId);
    sb.AppendFormat("{0:F0}°", lg == null ? 45.0 : lg.State.TwistRad * 180.0 / System.Math.PI);
};
twistSlider.EnableActions();

// --- Friction slider ---
frictionSlider.Getter = b =>
{
    var lg = BallJointBaseLogic.Find(b.EntityId);
    return lg == null ? 1000f : lg.State.Friction;
};
frictionSlider.Setter = (b, v) =>
{
    if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
        BallJointBaseLogic.Find(b.EntityId)?.SetFriction(v);
    else
        BallJointNetwork.SendToServer(BallJointMsg.Op.SetFriction, b.EntityId, v);
};
frictionSlider.Writer = (b, sb) =>
{
    var lg = BallJointBaseLogic.Find(b.EntityId);
    sb.AppendFormat("{0:F0} N·m", lg == null ? 1000f : lg.State.Friction);
};
frictionSlider.EnableActions();
```

- [ ] **Step 12.2: Build**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Expected: success.

- [ ] **Step 12.3: In-game smoke check**

Launch + inject + build a ball joint. Drag each slider; verify the cone limit visibly changes (push the head against the cone boundary and watch the new limit take effect) and friction visibly resists motion at high settings.

- [ ] **Step 12.4: Commit**

```bash
git add BallJointSession.cs && git commit -m "feat: wire slider setters to server"
```

---

## Task 13: Attach / Detach buttons

**Files:**
- Modify: `BallJointSession.cs`

- [ ] **Step 13.1: Replace the placeholder button bodies**

In `RegisterControlsOnce`, replace the `attachBtn` and `detachBtn` blocks:

```csharp
// --- Attach button ---
attachBtn.Enabled = b =>
{
    var lg = BallJointBaseLogic.Find(b.EntityId);
    return lg != null && !lg.IsAttached;
};
attachBtn.Action = b =>
{
    if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
        BallJointBaseLogic.Find(b.EntityId)?.AttemptManualAttach();
    else
        BallJointNetwork.SendToServer(BallJointMsg.Op.Attach, b.EntityId, 0f);
};
attachBtn.EnableAction();

// --- Detach button ---
detachBtn.Enabled = b =>
{
    var lg = BallJointBaseLogic.Find(b.EntityId);
    return lg != null && lg.IsAttached;
};
detachBtn.Action = b =>
{
    if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
        BallJointBaseLogic.Find(b.EntityId)?.Detach();
    else
        BallJointNetwork.SendToServer(BallJointMsg.Op.Detach, b.EntityId, 0f);
};
detachBtn.EnableAction();
```

- [ ] **Step 13.2: Build and test**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Then launch + inject. Build a ball joint, press Detach in terminal — head should float free. Press Attach (head still in range, but reattach-when-touched isn't done yet so this only works if `State.TopEntityId` is still set, which Detach clears). Expected: Attach is a no-op for now until Task 14.

- [ ] **Step 13.3: Commit**

```bash
git add BallJointSession.cs && git commit -m "feat: wire attach/detach buttons"
```

---

## Task 14: Reattach-when-touched poll

**Files:**
- Modify: `BallJointSession.cs`
- Modify: `BallJointBaseLogic.cs`

- [ ] **Step 14.1: Add a 1Hz tick in the session**

Replace `UpdateAfterSimulation` in `BallJointSession.cs`:
```csharp
private int _tickCounter;

public override void UpdateAfterSimulation()
{
    if (MyAPIGateway.Multiplayer != null && !MyAPIGateway.Multiplayer.IsServer) return;
    _tickCounter++;
    if (_tickCounter < 60) return;     // 60 ticks ≈ 1 second
    _tickCounter = 0;

    foreach (var b in BallJointBaseLogic.All)
    {
        if (b.IsAttached) continue;
        b.TryReattachNearby();
    }
}
```

- [ ] **Step 14.2: Implement `TryReattachNearby` on the base**

Add to `BallJointBaseLogic.cs`:
```csharp
public void TryReattachNearby()
{
    if (IsAttached) return;
    var blockEntity = Entity as Sandbox.ModAPI.IMyCubeBlock;
    if (blockEntity == null) return;
    var world = blockEntity.WorldMatrix;
    var socket = world.Translation + world.Up * 0.5;
    var aabb = new BoundingBoxD(socket - new Vector3D(0.5), socket + new Vector3D(0.5));

    var candidates = new System.Collections.Generic.List<IMyEntity>();
    MyAPIGateway.Entities.GetEntitiesInAABB(ref aabb, candidates);

    BallJointTopLogic best = null;
    foreach (var ent in candidates)
    {
        var grid = ent as VRage.Game.ModAPI.IMyCubeGrid;
        if (grid == null) continue;
        var blocks = new System.Collections.Generic.List<VRage.Game.ModAPI.IMySlimBlock>();
        grid.GetBlocks(blocks, b => b.FatBlock != null && b.BlockDefinition.Id.SubtypeName == "BallJointHeadLarge");
        foreach (var sb in blocks)
        {
            var fb = sb.FatBlock as Sandbox.ModAPI.IMyCubeBlock;
            if (fb == null) continue;
            var top = fb.GameLogic?.GetAs<BallJointTopLogic>();
            if (top == null) continue;
            // Prefer the top whose remembered base id matches ours.
            if (top.BaseEntityId == Entity.EntityId) { best = top; break; }
            if (best == null) best = top;     // first free top is fallback
        }
        if (best != null && best.BaseEntityId == Entity.EntityId) break;
    }

    if (best != null) Attach(best);
}
```

- [ ] **Step 14.3: Add the using for `BoundingBoxD` / `Vector3D`**

`using VRageMath;` should already be in `BallJointBaseLogic.cs` from Task 8. Add `using VRage.Game.ModAPI;` if not present.

- [ ] **Step 14.4: Build**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Expected: success.

- [ ] **Step 14.5: In-game smoke check**

Launch + inject. Build a ball joint, detach the head, push it away with a piston, release it, then move it back into the socket area. Wait up to one second — it should reattach. Verify with `mcp__plugin_se-mcp_se-mcp__grid_list` that the two grids reunite.

- [ ] **Step 14.6: Commit**

```bash
git add BallJointSession.cs BallJointBaseLogic.cs && git commit -m "feat: reattach-when-touched polling"
```

---

## Task 15: Live custom info readout

**Files:**
- Modify: `BallJointBaseLogic.cs`

- [ ] **Step 15.1: Add an `AppendingCustomInfo` callback**

In `BallJointBaseLogic.cs`, add at the end of `UpdateOnceBeforeFrame` (before `return`):
```csharp
var fb = Entity as Sandbox.ModAPI.IMyTerminalBlock;
if (fb != null) fb.AppendingCustomInfo += AppendCustomInfo;
```

And add the callback + a per-tick refresh trigger:
```csharp
private void AppendCustomInfo(Sandbox.ModAPI.IMyTerminalBlock block, System.Text.StringBuilder sb)
{
    sb.Append("Cone: ").Append((State.ConeRad * 180.0 / System.Math.PI).ToString("F0")).AppendLine("°");
    sb.Append("Twist: ").Append((State.TwistRad * 180.0 / System.Math.PI).ToString("F0")).AppendLine("°");
    sb.Append("Friction: ").Append(State.Friction.ToString("F0")).AppendLine(" N·m");
    sb.Append("Attached: ").AppendLine(IsAttached ? "yes" : "no");
    if (IsAttached && Top != null)
    {
        var swing = ComputeSwingDeg();
        var twist = ComputeTwistDeg();
        sb.Append("Swing: ").Append(swing.ToString("F1")).AppendLine("°");
        sb.Append("Twist: ").Append(twist.ToString("F1")).AppendLine("°");
    }
}

private double ComputeSwingDeg()
{
    var baseBlock = Entity as Sandbox.ModAPI.IMyCubeBlock;
    var topEntity = Top?.Entity as Sandbox.ModAPI.IMyCubeBlock;
    if (baseBlock == null || topEntity == null) return 0;
    var dot = Vector3D.Dot(baseBlock.WorldMatrix.Up, topEntity.WorldMatrix.Up);
    dot = System.Math.Min(1.0, System.Math.Max(-1.0, dot));
    return System.Math.Acos(dot) * 180.0 / System.Math.PI;
}

private double ComputeTwistDeg()
{
    var baseBlock = Entity as Sandbox.ModAPI.IMyCubeBlock;
    var topEntity = Top?.Entity as Sandbox.ModAPI.IMyCubeBlock;
    if (baseBlock == null || topEntity == null) return 0;
    var dot = Vector3D.Dot(baseBlock.WorldMatrix.Forward, topEntity.WorldMatrix.Forward);
    dot = System.Math.Min(1.0, System.Math.Max(-1.0, dot));
    return System.Math.Acos(dot) * 180.0 / System.Math.PI;
}
```

- [ ] **Step 15.2: Trigger a refresh once per second**

In `BallJointBaseLogic.UpdateBeforeSimulation` (existing — added in Task 8), at the end add:
```csharp
var fb2 = Entity as Sandbox.ModAPI.IMyTerminalBlock;
fb2?.RefreshCustomInfo();
fb2?.SetDetailedInfoDirty();
```
**But** make it 60-frame throttled to avoid spamming:
```csharp
if (_infoTick++ >= 60) { _infoTick = 0; fb2?.RefreshCustomInfo(); fb2?.SetDetailedInfoDirty(); }
```
Add `private int _infoTick;` to the class fields.

You'll also need to keep `EACH_FRAME` enabled while attached. Adjust the early-out in `UpdateBeforeSimulation`:
```csharp
if (IsAttached)
{
    // Stay subscribed for custom-info refresh; don't return early.
}
else
{
    if (State.TopEntityId == 0L) { NeedsUpdate &= ~MyEntityUpdateEnum.EACH_FRAME; return; }
    var top = BallJointTopLogic.Find(State.TopEntityId);
    if (top == null) return;
    top.SetBaseId(Entity.EntityId);
    Attach(top);
}
```

- [ ] **Step 15.3: Unsubscribe in Close**

Replace `Close`:
```csharp
public override void Close()
{
    var fb = Entity as Sandbox.ModAPI.IMyTerminalBlock;
    if (fb != null) fb.AppendingCustomInfo -= AppendCustomInfo;
    _constraint?.Dispose(Entity as Sandbox.ModAPI.IMyCubeBlock);
    _constraint = null;
    s_byEntityId.Remove(Entity.EntityId);
    base.Close();
}
```

- [ ] **Step 15.4: Build and test**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Launch + inject. Open the ball joint's terminal. Expected: detailed info area updates ~1Hz with current swing and twist angles in degrees.

- [ ] **Step 15.5: Commit**

```bash
git add BallJointBaseLogic.cs && git commit -m "feat: live swing/twist custom info readout"
```

---

## Task 16: Persistence reconnect on world load

**Files:**
- Modify: `BallJointSession.cs`

- [ ] **Step 16.1: Add a one-shot reconnect pass**

In `BallJointSession.cs`, add a `_didReconnectPass` field and run reconnect on the first frame after `LoadData`:

```csharp
private bool _didReconnectPass;

public override void UpdateAfterSimulation()
{
    if (MyAPIGateway.Multiplayer != null && !MyAPIGateway.Multiplayer.IsServer) return;

    if (!_didReconnectPass)
    {
        _didReconnectPass = true;
        foreach (var b in BallJointBaseLogic.All)
        {
            if (b.State.TopEntityId == 0L) continue;
            if (b.IsAttached) continue;
            var top = BallJointTopLogic.Find(b.State.TopEntityId);
            if (top != null) b.Attach(top);
        }
    }

    _tickCounter++;
    if (_tickCounter < 60) return;
    _tickCounter = 0;
    foreach (var b in BallJointBaseLogic.All)
    {
        if (b.IsAttached) continue;
        b.TryReattachNearby();
    }
}
```

This relies on top components having registered themselves in their `UpdateOnceBeforeFrame` (Task 5). Since session `UpdateAfterSimulation` runs after all entity `UpdateOnceBeforeFrame` calls, the registry should be populated.

- [ ] **Step 16.2: Build and test**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Launch + inject. Build a ball joint, leave it attached, save the world (F5 → Save), reload. Verify the joint is still attached, head is in the right place, and all slider values restored.

Test a second case: detach the head, save, reload. Verify it stays detached.

- [ ] **Step 16.3: Commit**

```bash
git add BallJointSession.cs && git commit -m "feat: reconnect saved attachments on world load"
```

---

## Task 17: Full in-game smoke test

**Files:** No code changes.

Walk through every test from the spec's "Testing plan" section. Each one is its own checkbox. Use the SE MCP tools to drive the game state where possible; otherwise control manually.

For each test below: if it fails, file the failure as a TODO at the top of the file in question and either fix on the spot (if obvious) or leave the test box unchecked and address before merge.

- [ ] **Step 17.1: Smoke.** Build base in creative; top spawns oriented correctly, attached, default 45° cone limit holds.

- [ ] **Step 17.2: Cone @ 30°.** Set cone slider to 30°. Push the top with another grid; verify it stops cleanly at the boundary, no penetration. Use:
  ```
  mcp__plugin_se-mcp_se-mcp__grid_block_get
  ```
  to read live angle if needed.

- [ ] **Step 17.3: Cone @ 0°.** Set cone slider to 0°. Top should be locked along the joint's up axis (no swing).

- [ ] **Step 17.4: Cone @ 89°.** Set cone slider to 89°. Top should swing through nearly a hemisphere.

- [ ] **Step 17.5: Twist @ 0°.** Apply offset thruster torque to the head; it should not rotate around the joint axis.

- [ ] **Step 17.6: Twist @ 45° and 180°.** Same setup; verify it stops at the configured limit.

- [ ] **Step 17.7: Friction extremes.** At 0 N·m, top swings freely under gravity. At 50 000 N·m, gravity alone shouldn't move it visibly.

- [ ] **Step 17.8: Save / reload while attached at non-zero swing.** Settings, orientation, attached state restore correctly.

- [ ] **Step 17.9: Save / reload while detached.** Stays detached. Saved `topId` clears appropriately.

- [ ] **Step 17.10: Detach / reattach.** Detach → drag top away → release → Reattach. Constraint re-creates correctly.

- [ ] **Step 17.11: Out-of-range Attach.** Press Attach with the head outside the socket sphere. Expected: no-op, no errors in log.

- [ ] **Step 17.12: Grind base while attached.** Constraint disposes, top stays as a free subgrid. No crashes.

- [ ] **Step 17.13: Two ball joints on one grid.** Both work independently.

- [ ] **Step 17.14: 30 ball joints on one grid.** Profile via F11; no frame-time regression beyond the linear Havok constraint cost.

- [ ] **Step 17.15: Multiplayer.** Open a second SE instance and join. Verify state changes propagate (slider on client → server → both clients see new limits).

- [ ] **Step 17.16: Commit any inline fixes**

```bash
git add -u && git commit -m "fix: smoke-test findings"
```
(Skip this step if no changes.)

---

## Task 18: Software cone/twist limit enforcement (mandatory)

**Why mandatory:** Task 2 confirmed `HkRagdollConstraintData` cannot be instantiated from a mod. Task 9 created a pure ball-and-socket constraint (3-DOF, no limits). This task adds the cone, twist, and friction enforcement in software — without it, the ball joint is a free pivot.

**Files:**
- Modify: `BallJointBaseLogic.cs`

The math is geometry, not Havok: compute swing (angle between base.Up and top.Up) and twist (rotation around the joint axis) every tick; when out of bounds, apply corrective angular impulses to the top grid.

**Note:** Task 17 (smoke test) should be deferred until Task 18 lands. Smoke checks earlier in the plan that mention "cone limit holds" can only be validated once this task is done. If you ran Task 17 already, re-run it after committing Task 18.

- [ ] **Step 18.1: Add the tick subscription**

In `BallJointBaseLogic.cs`, the existing `UpdateBeforeSimulation` already runs each frame while attached (for custom-info refresh in Task 15). Limit enforcement piggybacks on the same hook. Add the call at the top of `UpdateBeforeSimulation` (right after the server-only guard):

```csharp
if (IsAttached) EnforceLimits();
```

- [ ] **Step 18.2: Implement `EnforceLimits`**

Add this method to `BallJointBaseLogic.cs`. Constants are tuned to feel solid without exploding the solver — start at the values shown and adjust during Task 17 smoke tests if needed.

```csharp
// Tuning constants — see Task 17 smoke tests.
private const double LIMIT_SPRING_K        = 5.0e6; // N·m per radian of overshoot
private const double LIMIT_DAMPING_K       = 5.0e5; // N·m per (rad/s) of angular velocity along the constrained axis
private const double FRICTION_VELOCITY_REF = 0.5;   // rad/s — friction reaches MaxFrictionTorque at this angular speed
private const double MAX_IMPULSE_NM        = 5.0e7; // hard cap to prevent solver explosion

private void EnforceLimits()
{
    var baseBlock = Entity as Sandbox.ModAPI.IMyCubeBlock;
    var topEntity = Top?.Entity as Sandbox.ModAPI.IMyCubeBlock;
    if (baseBlock == null || topEntity == null) return;
    var basePhys = baseBlock.CubeGrid?.Physics;
    var topPhys  = topEntity.CubeGrid?.Physics;
    if (basePhys == null || topPhys == null) return;

    var bw = baseBlock.WorldMatrix;
    var tw = topEntity.WorldMatrix;

    // --- Cone (swing) limit ---
    var baseUp = (Vector3D)bw.Up;
    var topUp  = (Vector3D)tw.Up;
    var dot    = MathHelper.Clamp(Vector3D.Dot(baseUp, topUp), -1.0, 1.0);
    var swing  = System.Math.Acos(dot);                // [0, π]

    if (swing > State.ConeRad)
    {
        var excess = swing - State.ConeRad;
        // Swing axis: cross product of the two ups, pointing along the
        // hinge of correction. If the ups are antiparallel, dot ≈ -1 and
        // the cross is degenerate — pick any perpendicular axis as a
        // tiebreaker (rare; ConeRad < π in practice so this branch is
        // mostly defensive).
        var axis = Vector3D.Cross(baseUp, topUp);
        var axisLen = axis.Length();
        if (axisLen < 1e-6)
            axis = Vector3D.Cross(baseUp, bw.Forward);     // fallback
        else
            axis /= axisLen;

        // Angular velocity of top relative to base, projected onto axis.
        var relAngVel = (Vector3D)topPhys.AngularVelocity - (Vector3D)basePhys.AngularVelocity;
        var angVelAlongAxis = Vector3D.Dot(relAngVel, axis);

        // Spring pulls back toward boundary; damping kills outward motion.
        var torqueMag = -LIMIT_SPRING_K * excess - LIMIT_DAMPING_K * angVelAlongAxis;
        torqueMag = MathHelper.Clamp(torqueMag, -MAX_IMPULSE_NM, MAX_IMPULSE_NM);

        // Apply to top, equal-and-opposite to base.
        var dtTorque = axis * (torqueMag * MyEngineConstants.PHYSICS_STEP_SIZE_IN_SECONDS);
        topPhys.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE,
            null, null, dtTorque);
        basePhys.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE,
            null, null, -dtTorque);
    }

    // --- Twist limit ---
    // Twist axis is base.Up (the joint's pivot axis at rest). Compute the
    // current twist angle by projecting top.Forward into the plane
    // perpendicular to base.Up, and measuring its angle from base.Forward.
    var twistAxis = baseUp;
    var topFwdProj = (Vector3D)tw.Forward - Vector3D.Dot((Vector3D)tw.Forward, twistAxis) * twistAxis;
    var baseFwdProj = (Vector3D)bw.Forward - Vector3D.Dot((Vector3D)bw.Forward, twistAxis) * twistAxis;
    if (topFwdProj.LengthSquared() > 1e-12 && baseFwdProj.LengthSquared() > 1e-12)
    {
        topFwdProj.Normalize();
        baseFwdProj.Normalize();
        var twistDot = MathHelper.Clamp(Vector3D.Dot(baseFwdProj, topFwdProj), -1.0, 1.0);
        // Signed angle around twistAxis.
        var cross = Vector3D.Cross(baseFwdProj, topFwdProj);
        var sign = System.Math.Sign(Vector3D.Dot(cross, twistAxis));
        var twist = sign * System.Math.Acos(twistDot);     // (-π, π]

        if (System.Math.Abs(twist) > State.TwistRad)
        {
            var excess = System.Math.Abs(twist) - State.TwistRad;
            var direction = -System.Math.Sign(twist);
            var relAngVel = (Vector3D)topPhys.AngularVelocity - (Vector3D)basePhys.AngularVelocity;
            var angVelAlongTwist = Vector3D.Dot(relAngVel, twistAxis);

            var torqueMag = direction * LIMIT_SPRING_K * excess - LIMIT_DAMPING_K * angVelAlongTwist;
            torqueMag = MathHelper.Clamp(torqueMag, -MAX_IMPULSE_NM, MAX_IMPULSE_NM);

            var dtTorque = twistAxis * (torqueMag * MyEngineConstants.PHYSICS_STEP_SIZE_IN_SECONDS);
            topPhys.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE,
                null, null, dtTorque);
            basePhys.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE,
                null, null, -dtTorque);
        }
    }

    // --- Friction (passive damping along ALL relative-rotation axes) ---
    if (State.Friction > 1e-3)
    {
        var relAngVel = (Vector3D)topPhys.AngularVelocity - (Vector3D)basePhys.AngularVelocity;
        var speed = relAngVel.Length();
        if (speed > 1e-6)
        {
            // Smooth ramp: friction reaches State.Friction at FRICTION_VELOCITY_REF rad/s, saturates above.
            var mag = State.Friction * System.Math.Min(1.0, speed / FRICTION_VELOCITY_REF);
            var dtTorque = -(relAngVel / speed) * (mag * MyEngineConstants.PHYSICS_STEP_SIZE_IN_SECONDS);
            topPhys.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE,
                null, null, dtTorque);
            basePhys.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE,
                null, null, -dtTorque);
        }
    }
}
```

Required `using` statements (add if not already present in `BallJointBaseLogic.cs`):
```csharp
using Sandbox.Engine.Physics;          // MyPhysicsForceType, MyEngineConstants
using VRageMath;                       // Vector3D, MathHelper, etc.
```
(`MyEngineConstants.PHYSICS_STEP_SIZE_IN_SECONDS` is `1f/60f`; you can hardcode that if `MyEngineConstants` isn't reachable from a mod.)

- [ ] **Step 18.3: Build**

```bash
cd "C:/Users/Voxar/Work/space/Mods/Balljoint" && dotnet build -c Debug
```
Expected: success. If `MyPhysicsForceType` is unreachable, look for an `IMyEntityPhysics` interface on the mod-API side — the public mod API may expose `physics.AddForce` with a slightly different signature.

- [ ] **Step 18.4: In-game smoke check**

Launch + inject + build a ball joint. Verify:
- Cone limit: top swings within ±45° (default) and stops cleanly at the boundary.
- Twist limit: prevent rotation past ±45° (default) around the joint axis.
- Friction: at high values, manual perturbations damp out quickly.

If limits feel mushy (large overshoot) or jittery (oscillation): tune `LIMIT_SPRING_K` (higher = stiffer) and `LIMIT_DAMPING_K` (higher = more critical damping). Document any tuning changes in a commit message.

- [ ] **Step 18.5: Commit**

```bash
git add BallJointBaseLogic.cs && git commit -m "feat: software cone/twist limit enforcement + friction"
```

---

## Self-Review

Final check before handoff. Each item below has either been addressed by a task or is explicitly out of scope:

| Spec requirement | Task(s) |
|---|---|
| R1 — Large-grid base + top blocks | Task 3 |
| R2 — Vanilla model paths | Task 3 |
| R3 — Top auto-spawns on build (server) | Task 8 |
| R4 — Cone / twist / friction sliders | Tasks 6, 12 |
| R5 — Attach / Detach buttons | Tasks 6, 13 |
| R6 — Reattach-when-touched | Task 14 |
| R7 — Persistence | Tasks 4, 16 |
| R8 — Multiplayer-safe | Tasks 8, 11, 12, 13 |
| R9 — Passive (friction only) | Task 18 (software damping torque scaled by State.Friction) |
| R10 — Action support on sliders | Task 12 (`EnableActions()`) |
| Spec open Q1 — Ragdoll API surface | Task 2 (resolved: Ragdoll unusable; fallback adopted) |
| Spec open Q2 — Dummy names | Implicit in Task 9 (block-local pivot) |
| Spec open Q3 — Spawn callback timing | Task 8 (Step 8.2 — re-checks via `NeedsUpdate` next frame) |
| Spec failure modes | Tasks 9, 10, 11 |
| Cone/twist enforcement | Task 18 (mandatory — software limiter) |
| Spec testing plan | Task 17 (defer until after Task 18) |

**Task ordering note (post-Task-2 revision):** Task 17 (smoke test) should run AFTER Task 18 (software limiter), since cone/twist enforcement doesn't exist until Task 18 lands. The numerical order is preserved for traceability but the recommended execution order is 1→16, then 18, then 17.

No placeholders, no "TODO" or "TBD" in any task. All type names used in later tasks (`BallJointBaseLogic.Attach`, `.Detach`, `.SetCone/Twist/Friction`, `BallJointConstraint.Create/Dispose`, `BallJointStorage.LoadBase/SaveBase/LoadTopBaseId/SaveTopBaseId`, `BallJointMsg.Op`, etc.) match what they're defined as in earlier tasks.

One known ambiguity flagged for inline resolution during implementation:

1. **`SerializableVector3I` / `MyObjectBuilder_CubeGrid` namespace paths** — Task 8.4 tells the engineer to grep the decompiled sources if the types aren't found.
