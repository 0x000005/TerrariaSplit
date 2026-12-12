"""Bounded real-DLL/SO ABI8 parity checks; no world-state hashes are exported."""
import argparse
import collections
import concurrent.futures
import ctypes
import hashlib
import json
import os
from pathlib import Path
import platform
import time


NATIVE_FIELDS = (
    "pyramid_item_mask", "pyramid_gold_minimum", "pyramid_maximum_depth",
    "crimson_maximum_distance", "jungle_minimum_y", "jungle_item_mask",
    "life_crystal_minimum", "spelunker_potion_minimum", "featherfall_potion_minimum",
    "starfury_maximum_distance", "finch_staff_maximum_distance", "world_size", "evil",
    "terraria_version", "dungeon_entrance_mask", "tree_score_minimum", "hook_gem_mask",
)


class Requirements(ctypes.Structure):
    _pack_ = 4
    _fields_ = [("struct_size", ctypes.c_uint32)] + [
        (field, ctypes.c_int32) for field in NATIVE_FIELDS]


GENERATION_IDS = {
    1458: "terraria-1.4.5.8-win32-d5f79871fb8b07aac28253a2111ff195eb5dd3e63af7836949829119314d4815",
    1461: "terraria-1.4.6.1-win32-dd2ea7e3198cfa11ed7c33654f97a0c8efb67ec36f861f817036e9d10d98f9c0",
}
PARITY_FIELDS = (
    "protocolVersion", "compatibilityId", "terrariaVersion", "generationCompatibilityId",
    "status", "seedText", "decision", "reason", "plannedEndPass", "checkpointPassIndex",
    "executionPath", "earlyRejected", "requestedThreads",
)
# The three jungle items are separate UI conditions in the shared native bitmask.
CONDITIONS = (
    ("pyramid-items", "pyramid_item_mask", 3, "1070800769"),
    ("pyramid-gold", "pyramid_gold_minimum", 1, "1070800769"),
    ("pyramid-depth", "pyramid_maximum_depth", 30, "1070800769"),
    ("crimson-distance", "crimson_maximum_distance", 1500, "0"),
    ("jungle-depth", "jungle_minimum_y", 550, "492550619"),
    ("boomstick", "jungle_item_mask", 1, "492550619"),
    ("feral-claws", "jungle_item_mask", 2, "492550619"),
    ("anklet-of-the-wind", "jungle_item_mask", 8, "492550619"),
    ("life-crystals", "life_crystal_minimum", 1, "492550619"),
    ("spelunker-potions", "spelunker_potion_minimum", 1, "492550619"),
    ("featherfall-potions", "featherfall_potion_minimum", 1, "492550619"),
    ("starfury-distance", "starfury_maximum_distance", 300, "0"),
    ("finch-staff-distance", "finch_staff_maximum_distance", 800, "0"),
    ("dungeon-entrance", "dungeon_entrance_mask", 6, "0"),
    ("spawn-tree-score", "tree_score_minimum", 100, "0"),
    ("hook-gems", "hook_gem_mask", 63, "0"),
)
TIERS = (
    ("pyramid-items", "pyramid_item_mask", (1, 2, 4, 5, 6, 7)),
    ("pyramid-gold", "pyramid_gold_minimum", (2, 3, 4)),
    ("pyramid-depth", "pyramid_maximum_depth", (20, 10, -1)),
    ("crimson-distance", "crimson_maximum_distance", (525, 945)),
    ("jungle-depth", "jungle_minimum_y", (650, 750, 850)),
    ("jungle-items-AND", "jungle_item_mask", (3, 9, 10, 11)),
    ("life-crystals", "life_crystal_minimum", (2, 3, 4, 5, 6)),
    ("spelunker-potions", "spelunker_potion_minimum", (2, 3)),
    ("featherfall-potions", "featherfall_potion_minimum", (2, 3)),
    ("starfury-distance", "starfury_maximum_distance", (100, 200)),
    ("finch-staff-distance", "finch_staff_maximum_distance", (300, 500)),
    ("dungeon-entrance", "dungeon_entrance_mask", (1, 2, 4, 3, 5)),
    ("spawn-tree-score", "tree_score_minimum", (150, 200)),
    ("hook-gems", "hook_gem_mask", (1, 2, 4, 8, 16, 32, 62, 60, 56, 48)),
)
PASS_DEPENDENCIES = {
    "pyramid_item_mask": 40, "pyramid_gold_minimum": 40, "pyramid_maximum_depth": 53,
    "crimson_maximum_distance": 29, "jungle_minimum_y": 59, "jungle_item_mask": 97,
    "life_crystal_minimum": 97, "spelunker_potion_minimum": 97,
    "featherfall_potion_minimum": 97, "starfury_maximum_distance": 69,
    "finch_staff_maximum_distance": 42, "dungeon_entrance_mask": 32,
    "tree_score_minimum": 93, "hook_gem_mask": 93,
}
REJECTION_FIELDS = {
    "PyramidRequirements": ("pyramid_item_mask", "pyramid_gold_minimum", "pyramid_maximum_depth"),
    "CrimsonDistance": ("crimson_maximum_distance",), "JungleDepth": ("jungle_minimum_y",),
    "JungleItems": ("jungle_item_mask",),
    "JungleResourceCounts": ("life_crystal_minimum", "spelunker_potion_minimum", "featherfall_potion_minimum"),
    "StarfuryDistance": ("starfury_maximum_distance",), "FinchStaffDistance": ("finch_staff_maximum_distance",),
    "DungeonEntranceType": ("dungeon_entrance_mask",), "SpawnTreeScore": ("tree_score_minimum",),
    "HookGems": ("hook_gem_mask",),
}


def make_cases():
    cases = []

    def add(name, category, version, seed="0", size=1, evil=2, mode=0, threads=1, **filters):
        requirements = dict.fromkeys(NATIVE_FIELDS, 0)
        requirements.update(world_size=size, evil=evil, terraria_version=version, **filters)
        cases.append(dict(id=f"{version}-{name}", category=category, seed=seed, mode=mode,
                          threads=threads, requirements=requirements))

    for version in GENERATION_IDS:
        for name, field, value, seed in CONDITIONS:
            add(f"single-{name}", "single-condition", version, seed=seed, **{field: value})
    for name, field, value, _ in CONDITIONS:
        add(f"alternate-{name}", "alternate-seed", 1461, seed="42", **{field: value})
    primary_seed = {field: seed for _, field, _, seed in CONDITIONS}
    for name, field, values in TIERS:
        for value in values:
            add(f"tier-{name}-{value}", "selection-and-tier", 1461,
                seed=primary_seed[field], **{field: value})
    for version in GENERATION_IDS:
        for size in (1, 2, 3):
            for evil in (1, 2):
                add(f"layout-{size}-{evil}", "size-and-evil", version, seed="42",
                    size=size, evil=evil, life_crystal_minimum=1)
        for mode in (1, 2, 3):
            add(f"mode-{mode}", "game-mode", version, mode=mode, life_crystal_minimum=1)
        add("mixed-pyramid", "combined-requirements", version, seed="1070800769",
            pyramid_item_mask=3, pyramid_gold_minimum=1, pyramid_maximum_depth=30,
            life_crystal_minimum=1)
        add("mixed-resources", "combined-requirements", version, seed="492550619",
            jungle_minimum_y=550, jungle_item_mask=11, life_crystal_minimum=1,
            spelunker_potion_minimum=1, featherfall_potion_minimum=1,
            tree_score_minimum=100, hook_gem_mask=63)
        add("mixed-spatial", "combined-requirements", version, dungeon_entrance_mask=6,
            crimson_maximum_distance=1500, starfury_maximum_distance=300,
            finch_staff_maximum_distance=800)
        for threads in (0, 2, 8):
            add(f"threads-{threads}", "thread-budget", version, threads=threads,
                life_crystal_minimum=1)
    assert len(CONDITIONS) == 16 and len(cases) == 129
    assert len({case["id"] for case in cases}) == len(cases)
    return cases


def limit_affinity(limit):
    if os.name == "nt":
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel.GetCurrentProcess.restype = ctypes.c_void_p
        kernel.GetProcessAffinityMask.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_size_t),
                                                 ctypes.POINTER(ctypes.c_size_t)]
        kernel.SetProcessAffinityMask.argtypes = [ctypes.c_void_p, ctypes.c_size_t]
        process = kernel.GetCurrentProcess()
        permitted, system = ctypes.c_size_t(), ctypes.c_size_t()
        if not kernel.GetProcessAffinityMask(process, ctypes.byref(permitted), ctypes.byref(system)):
            raise ctypes.WinError(ctypes.get_last_error())
        selected = [bit for bit in range(ctypes.sizeof(ctypes.c_size_t) * 8)
                    if permitted.value & (1 << bit)][:limit]
        if not kernel.SetProcessAffinityMask(process, sum(1 << bit for bit in selected)):
            raise ctypes.WinError(ctypes.get_last_error())
    else:
        selected = sorted(os.sched_getaffinity(0))[:limit]
        os.sched_setaffinity(0, selected)
    return selected


class NativeFilter:
    def __init__(self, path):
        self.native = ctypes.CDLL(str(path))
        self.native.TerrariaSplitWorldFilterGetAbiVersion.restype = ctypes.c_int32
        assert self.native.TerrariaSplitWorldFilterGetAbiVersion() == 8
        assert ctypes.sizeof(Requirements) == 72
        self.analyze = self.native.TerrariaSplitWorldFilterAnalyze
        self.analyze.argtypes = [ctypes.c_char_p, ctypes.c_int32, ctypes.c_int32, ctypes.c_char_p,
                                ctypes.c_int32, ctypes.POINTER(Requirements), ctypes.c_uint32,
                                ctypes.POINTER(ctypes.c_void_p), ctypes.POINTER(ctypes.c_int32)]
        self.analyze.restype = ctypes.c_int32
        self.free = self.native.TerrariaSplitWorldFilterFree
        self.free.argtypes = [ctypes.c_void_p]
        self.free.restype = None

    def call(self, case, phase):
        seed = case["seed"].encode("utf-8")
        request_id = f"parity-{phase}-{case['id']}".encode("utf-8")
        requirements = Requirements(struct_size=72, **case["requirements"])
        response, length = ctypes.c_void_p(), ctypes.c_int32()
        result = None
        started = time.perf_counter()
        try:
            code = self.analyze(seed, len(seed), case["mode"], request_id, len(request_id),
                                ctypes.byref(requirements), case["threads"],
                                ctypes.byref(response), ctypes.byref(length))
            assert code == 0 and response.value and length.value > 0, (code, length.value)
            result = json.loads(ctypes.string_at(response, length.value))
            validate_result(case, result, request_id.decode("utf-8"))
            return dict(id=case["id"], passed=True, result=result,
                        wallSeconds=round(time.perf_counter() - started, 6))
        except Exception as error:
            return dict(id=case["id"], passed=False, result=result,
                        error=f"{type(error).__name__}: {error}",
                        wallSeconds=round(time.perf_counter() - started, 6))
        finally:
            if response.value:
                self.free(response)


def validate_result(case, result, request_id):
    requirements = case["requirements"]
    version = requirements["terraria_version"]
    version_name = "1.4.5.8" if version == 1458 else "1.4.6.1"
    expected_end = max(end for field, end in PASS_DEPENDENCIES.items() if requirements[field])
    active = {field for field in PASS_DEPENDENCIES if requirements[field]}
    fast = active <= {"pyramid_item_mask", "pyramid_gold_minimum"}
    assert result["protocolVersion"] == 8 and result["requestId"] == request_id, result
    assert result["terrariaVersion"] == version_name, result
    assert result["compatibilityId"] == f"terraria-{version_name}-resource-judge-filter-v8-dungeon-tree-hook-v2-resource-union", result
    assert result["generationCompatibilityId"] == GENERATION_IDS[version], result
    assert result["status"] == "Complete" and result["seedText"] == case["seed"], result
    assert result["decision"] in ("Accepted", "Rejected"), result
    assert result["plannedEndPass"] == expected_end, result
    assert 1 <= result["checkpointPassIndex"] <= expected_end, result
    assert result["executionPath"] == ("PyramidFast" if fast else "FullPrefix"), result
    assert result["earlyRejected"] == (result["decision"] == "Rejected" and
                                       result["checkpointPassIndex"] < expected_end), result
    if result["decision"] == "Accepted":
        assert result["reason"] == "RequirementsSatisfied", result
        assert result["checkpointPassIndex"] == expected_end, result
    else:
        assert result["reason"] in REJECTION_FIELDS, result
        assert any(requirements[field] for field in REJECTION_FIELDS[result["reason"]]), result
    assert result["requestedThreads"] == case["threads"], result
    available = result["availableThreads"]
    selected = max(1, min(6, available * 3 // 4)) if case["threads"] == 0 else case["threads"]
    assert result["threads"] == min(selected, available, 6), result
    assert result["generationMs"] >= 0 and result["durationMs"] >= 0, result


def write_json(path, value):
    destination = Path(path).resolve()
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_text(json.dumps(value, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def run(args):
    started = time.perf_counter()
    library = Path(args.library).resolve(strict=True)
    initial_hash = hashlib.sha256(library.read_bytes()).hexdigest()
    affinity = limit_affinity(args.cpu_limit)
    native = NativeFilter(library)
    cases = make_cases()
    serial_started = time.perf_counter()
    serial = []
    for case in cases:
        serial.append(native.call(case, "serial"))
        if len(serial) % 16 == 0:
            print(f"{platform.system()}: {len(serial)}/{len(cases)} sequential cases", flush=True)
    serial_seconds = time.perf_counter() - serial_started
    replay_ids = {f"{version}-{name}" for version in GENERATION_IDS for name in
                  ("single-life-crystals", "single-hook-gems", "layout-1-1", "layout-1-2")}
    replay_cases = [case for case in cases if case["id"] in replay_ids]
    assert len(replay_cases) == 8 and all(case["threads"] == 1 for case in replay_cases)
    parallel_started = time.perf_counter()
    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
        parallel = list(pool.map(lambda case: native.call(case, "parallel"), replay_cases))
    parallel_seconds = time.perf_counter() - parallel_started
    serial_by_id = {item["id"]: item for item in serial}
    isolation_failures = []
    for replay in parallel:
        reference = serial_by_id[replay["id"]]
        if replay["passed"] and reference["passed"]:
            for field in PARITY_FIELDS + ("threads",):
                if replay["result"][field] != reference["result"][field]:
                    isolation_failures.append(dict(id=replay["id"], field=field,
                                                   serial=reference["result"][field],
                                                   parallel=replay["result"][field]))
    final_hash = hashlib.sha256(library.read_bytes()).hexdigest()
    failures = sum(not item["passed"] for item in serial + parallel) + len(isolation_failures)
    if initial_hash != final_hash:
        failures += 1
    report = dict(platform=platform.system(), nativeLibrary=str(library), sha256=initial_hash,
                  libraryUnchanged=initial_hash == final_hash, abiVersion=8, requirementsBytes=72,
                  logicalCpuAffinity=affinity, concurrentWorldLimit=2, concurrentWorldThreads=1,
                  cases=cases, serial=serial, parallel=parallel, isolationFailures=isolation_failures,
                  serialSeconds=round(serial_seconds, 3), parallelSeconds=round(parallel_seconds, 3),
                  totalSeconds=round(time.perf_counter() - started, 3), failures=failures,
                  evidence=dict(actualNativeCalls=True, generationIdentityChecked=True,
                                worldContentHashCompared=False, officialPerPassReferenceCompared=False))
    write_json(args.output, report)
    print(f"{platform.system()}: {len(serial)} sequential + {len(parallel)} concurrent calls; "
          f"failures={failures}; seconds={report['totalSeconds']}", flush=True)
    return failures == 0


def check_consistency(report):
    """Check selection/threshold implications without assuming measured counts."""
    cases = {case["id"]: case for case in report["cases"]}
    groups = collections.defaultdict(list)
    thread_groups = collections.defaultdict(list)
    for item in report["serial"]:
        if not item["passed"]:
            continue
        case = cases[item["id"]]
        requirements = case["requirements"]
        context = (case["seed"], case["mode"], requirements["terraria_version"],
                   requirements["world_size"], requirements["evil"])
        thread_groups[context + tuple(requirements[field] for field in PASS_DEPENDENCIES)].append((case, item))
        active = [field for field in PASS_DEPENDENCIES if requirements[field]]
        if len(active) == 1:
            field = active[0]
            groups[context + (case["threads"], field)].append((requirements[field], item))
    minimums = {"pyramid_gold_minimum", "jungle_minimum_y", "life_crystal_minimum",
                "spelunker_potion_minimum", "featherfall_potion_minimum", "tree_score_minimum"}
    masks_or = {"pyramid_item_mask", "dungeon_entrance_mask", "hook_gem_mask"}
    comparisons, failures = 0, []
    for context, entries in groups.items():
        field = context[-1]
        for left_value, left in entries:
            for right_value, right in entries:
                if left_value == right_value:
                    continue
                if field in masks_or or field == "jungle_item_mask":
                    if left_value & right_value != left_value:
                        continue
                    strict, loose = (right, left) if field == "jungle_item_mask" else (left, right)
                else:
                    # Native -1 is exact depth zero, stricter than each positive depth limit.
                    if left_value >= right_value:
                        continue
                    strict, loose = (right, left) if field in minimums else (left, right)
                comparisons += 1
                if strict["result"]["decision"] == "Accepted" and loose["result"]["decision"] != "Accepted":
                    failures.append(dict(kind="selection-or-threshold", field=field,
                                         strict=strict["id"], loose=loose["id"]))
    for entries in thread_groups.values():
        by_threads = {case["threads"]: item for case, item in entries}
        if len(by_threads) < 2:
            continue
        reference = next(iter(by_threads.values()))
        for candidate in list(by_threads.values())[1:]:
            comparisons += 1
            for field in PARITY_FIELDS[:-1]:
                if reference["result"][field] != candidate["result"][field]:
                    failures.append(dict(kind="thread-budget-determinism", field=field,
                                         reference=reference["id"], candidate=candidate["id"]))
    return dict(comparisons=comparisons, failures=failures)


def compare(args):
    windows = json.loads(Path(args.windows).read_text(encoding="utf-8"))
    linux = json.loads(Path(args.linux).read_text(encoding="utf-8"))
    assert windows["platform"] == "Windows" and linux["platform"] == "Linux"
    assert windows["cases"] == linux["cases"] == make_cases(), "Input matrix differs"
    mismatches = []
    for phase in ("serial", "parallel"):
        expected = {item["id"]: item for item in windows[phase]}
        actual = {item["id"]: item for item in linux[phase]}
        assert expected.keys() == actual.keys(), f"{phase}: result sets differ"
        for case_id, reference in expected.items():
            candidate = actual[case_id]
            if not reference["passed"] or not candidate["passed"]:
                mismatches.append(dict(phase=phase, id=case_id, validationFailed=True))
                continue
            for field in PARITY_FIELDS:
                if reference["result"][field] != candidate["result"][field]:
                    mismatches.append(dict(phase=phase, id=case_id, field=field,
                                           windows=reference["result"][field], linux=candidate["result"][field]))
    cases = windows["cases"]
    results = [item["result"] for item in linux["serial"] if item["passed"]]
    condition_coverage = {}
    for name, field, value, _ in CONDITIONS:
        matching_cases = [case for case in cases if case["requirements"][field] and
                          sum(bool(case["requirements"][entry]) for entry in PASS_DEPENDENCIES) == 1 and
                          (field != "jungle_item_mask" or case["requirements"][field] & value)]
        matching_ids = {case["id"] for case in matching_cases}
        selected = [item["result"] for item in linux["serial"] if item["passed"] and item["id"] in matching_ids]
        condition_coverage[name] = dict(cases=len(selected), decisions=dict(collections.Counter(
            item["decision"] for item in selected)), checkpoints=sorted({
                item["checkpointPassIndex"] for item in selected}),
                values=sorted({case["requirements"][field] for case in matching_cases}),
                dependencyPass=PASS_DEPENDENCIES[field],
                dependencyReached=any(item["checkpointPassIndex"] >= PASS_DEPENDENCIES[field] for item in selected))
    consistency = dict(windows=check_consistency(windows), linux=check_consistency(linux))
    consistent = all(not item["failures"] for item in consistency.values())
    one_sided = {name: sorted({"Accepted", "Rejected"} - set(coverage["decisions"]))
                 for name, coverage in condition_coverage.items() if len(coverage["decisions"]) != 2}
    report = dict(passed=not mismatches and consistent and windows["failures"] == linux["failures"] == 0,
                  pairedSequentialCases=len(windows["serial"]), pairedConcurrentReplays=len(windows["parallel"]),
                  totalNativeCalls=sum(len(item[phase]) for item in (windows, linux)
                                       for phase in ("serial", "parallel")),
                  parityFields=list(PARITY_FIELDS), conditionCount=len(CONDITIONS),
                  categoryCounts=dict(collections.Counter(case["category"] for case in cases)),
                  seeds=sorted({case["seed"] for case in cases}), versions=list(GENERATION_IDS),
                  sizes=[1, 2, 3], evils=[1, 2], gameModes=[0, 1, 2, 3],
                  conditionCoverage=condition_coverage,
                  conditionsWithBothDecisions=len(CONDITIONS) - len(one_sided),
                  unobservedConditionDecisions=one_sided,
                  consistencyChecks=consistency,
                  decisions=dict(collections.Counter(item["decision"] for item in results)),
                  reasons=dict(collections.Counter(item["reason"] for item in results)),
                  checkpoints=dict(collections.Counter(item["checkpointPassIndex"] for item in results)),
                  nativeLibraryHashes=dict(windows=windows["sha256"], linux=linux["sha256"]),
                  seconds=dict(windows=windows["totalSeconds"], linux=linux["totalSeconds"]),
                  mismatches=mismatches, windowsValidationFailures=windows["failures"],
                  linuxValidationFailures=linux["failures"],
                  evidence=dict(decisionsCompared=True, rejectionReasonsCompared=True,
                                generationCompatibilityIdentitiesCompared=True,
                                worldContentHashCompared=False, officialPerPassReferenceCompared=False),
                  untested=["Exhaustive seeds and cross-product of conditions, sizes, evil and modes",
                            "The acceptance/rejection branches listed in unobservedConditionDecisions",
                            "Full expanded tier matrix on Terraria 1.4.5.8",
                            "Managed/UI request construction and world-size threshold scaling",
                            "Effective six-worker execution with at least six available physical cores",
                            "Official Terraria per-pass/tile/entity equality and complete world files",
                            "In-game loading, gameplay and special seeds",
                            "Actual Ubuntu 22.04 or Debian 12 runtime"])
    write_json(args.output, report)
    print(json.dumps({key: report[key] for key in ("passed", "pairedSequentialCases",
          "pairedConcurrentReplays", "totalNativeCalls", "categoryCounts", "decisions", "reasons",
          "seconds", "mismatches")}, indent=2), flush=True)
    return report["passed"]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    run_parser = commands.add_parser("run")
    run_parser.add_argument("--library", required=True)
    run_parser.add_argument("--output", required=True)
    run_parser.add_argument("--cpu-limit", type=int, choices=range(1, 5), default=4)
    compare_parser = commands.add_parser("compare")
    compare_parser.add_argument("--windows", required=True)
    compare_parser.add_argument("--linux", required=True)
    compare_parser.add_argument("--output", required=True)
    args = parser.parse_args()
    success = run(args) if args.command == "run" else compare(args)
    raise SystemExit(0 if success else 1)


if __name__ == "__main__":
    main()
