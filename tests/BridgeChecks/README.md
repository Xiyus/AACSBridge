# Legacy mirror contract checks

Run against game 0.113.1, AutoAnthony 0.3.165 and CombatSolver 0.51.9. Configure
`Directory.Build.props` and `LocalDependencies.props` first; both stay local and are ignored by Git.
The checks do not execute a live combat or install the Mod.

From the repository root:

```powershell
dotnet run --project tests/BridgeChecks -p:LegacySourceBuild=true -p:SkipModDeploy=true -- `
  '<game>/data_sts2_windows_x86_64' `
  '<AutoAnthony DLL directory>' `
  '<CombatSolver DLL directory>' `
  '<RitsuLib>/compat/0.113.0' `
  '<RitsuLib>/shared' `
  '<RitsuLib>'
```

The trailing directories resolve runtime dependencies. Original binaries are loaded at runtime;
publicization only changes compile-time visibility.

The December 2026 package passed 487 checks using its embedded November bridge and the legacy dependencies. The suite also exercises Fool arrows, Aim, melodies, costs, card choices, native pile operations, schema 8 and pending post-play state across forks. For CombatSolver 1.0.6 use `tests/HotBridgeChecks`.

The 2026-10-30 release passed 237 checks against AutoAnthony 0.3.153 and CombatSolver 0.50.1, covering supported/rejected RuntimeSpec shapes, installed
catalog admission, compatibility drift, actual mirror/Harmony registrations, fork isolation,
continuation fingerprints, post-play movement, temporary-power routing and random transformation routing.
Generated-card damage checks call the real modifier resolver with root and branch history fixtures:
zero/one/multiple generated cards, mixed history, no count prefix, and other-player events.
Additional checks execute ordinary and triggered operation growth, schema 6 migration and fork isolation,
explicit host-card binding, ambiguous or removed sources, automatic replay, and the energy-spent modifier exception.
Actual Harmony patches on native solver methods verify growth-sensitive search fingerprints, continuation stamps,
and cache invalidation, including whole-card damage and block bonuses.
The same bridge DLL, compiled against 0.3.153, passes 197 applicable checks when loaded with the archived 0.3.148 DLL.
Recorded 0.3.139/143/current/unknown method fingerprints also check arithmetic-policy selection;
the 0.3.139/143 policy checks do not constitute reruns against those older DLLs.
These checks do not certify every whole-card combination or strict predicted/live combat equivalence.

Set `AA_BRIDGE_AUDIT_PATH` to a JSON output path to write the per-atom inventory after the checks pass.
The 0.3.165 catalog contains 544 catalog entries across six characters. `--audit-only`
skips the tests and checks structural atoms with their necessary companions separately.
Do not interpret admission counts as combat-equivalence coverage.

To update the behavior baseline after reviewing a dependency change, set `AA_BRIDGE_BASELINE_PATH`
to `docs/compatibility-behavior-baseline.json` and add `--write-compat-baseline` before the dependency
arguments. Rebuild, then rerun the normal checks. Runtime and normal tests never refresh the baseline.

Build the legacy source without deploying with `dotnet build -c Release -p:LegacySourceBuild=true -p:SkipModDeploy=true`.
